using Microsoft.Playwright;
using System.Text.Json;

namespace ScanChart;

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum BrowserCommand { ZoomIn, ZoomOut, North, South, East, West }

/// <summary>A normal mouse gesture to send to the controlled chart.</summary>
public sealed record BrowserCommandRequest
{
    public required BrowserCommand Command { get; init; }
}

/// <summary>A WGS84 position in decimal degrees.</summary>
public sealed record GeographicPositionResponse(double Longitude, double Latitude);

/// <summary>Geographic positions of the four canvas screen corners, including rotated views.</summary>
public sealed record MapCornersResponse(
    GeographicPositionResponse NorthWest, GeographicPositionResponse NorthEast,
    GeographicPositionResponse SouthWest, GeographicPositionResponse SouthEast);

/// <summary>An experimental coordinate read with explicit availability and observation time.</summary>
public sealed record ViewportCoordinatesResponse(
    string Status, string? Reason, MapCornersResponse? Corners, DateTimeOffset? ObservedAt = null,
    MapCanvasResponse? Canvas = null, double? Bearing = null, double? Pitch = null,
    double? Zoom = null, bool? TilesLoaded = null);

/// <summary>The chart canvas rectangle within the screenshot viewport, in CSS pixels.</summary>
public sealed record MapCanvasResponse(double X, double Y, double Width, double Height, double ViewportWidth, double ViewportHeight);

/// <summary>A PNG screenshot with embedded metadata and its coordinate availability.</summary>
public sealed record ChartSnapshot(byte[] Image, string CoordinateStatus, string? FileStem);

/// <summary>Owned-window status, visible scale and experimental canvas-corner coordinates.</summary>
public sealed record BrowserStatusResponse(bool IsOpen, string? Scale, ViewportCoordinatesResponse Coordinates);

public interface IBrowserController
{
    Task<BrowserStatusResponse> GetStatusAsync(CancellationToken ct);
    Task<BrowserStatusResponse> OpenAsync(CancellationToken ct);
    Task<BrowserStatusResponse> CommandAsync(BrowserCommand command, CancellationToken ct);
    Task<ChartSnapshot> CaptureAsync(CancellationToken ct);
    Task CloseAsync(CancellationToken ct);
}

public sealed class BrowserControlException(string message, int statusCode) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed partial class BrowserController(ILogger<BrowserController> logger) : IBrowserController, IHostedService
{
    public const string SearchPanelSelector = "[class*=\"styles__SearchWrapper-\"]:has(input[name=\"searchBarInput\"])";
    public const string SearchPanelScreenshotStyle = SearchPanelSelector + ", " + SearchPanelSelector + " * { visibility: hidden !important; }";
    public const string LoginControlSelector = "[class*=\"styles__LoginWidget-\"]";
    public const string LocateControlSelector = "[class*=\"styles__WidgetsWrapper-\"] > button";
    public const string ZoomControlSelector = "[class*=\"styles__ZoomControlWrapper-\"]";
    public const string ScaleControlSelector = ".mapboxgl-ctrl-scale";
    public const string ScreenshotStyle = SearchPanelScreenshotStyle +
        LoginControlSelector + ", " + LoginControlSelector + " *, " +
        LocateControlSelector + ", " + LocateControlSelector + " *, " +
        ZoomControlSelector + ", " + ZoomControlSelector + " *, " +
        ScaleControlSelector + ", " + ScaleControlSelector + " * { visibility: hidden !important; }";
    private static readonly string CoordinateScript = ReadCoordinateScript();
    private readonly SemaphoreSlim gate = new(1, 1);
    private IPlaywright? playwright;
    private IBrowser? browser;
    private IPage? page;
    private const string ChartUrl = "https://appchart.c-map.com/core/map";

    public async Task<BrowserStatusResponse> GetStatusAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { return await StatusAsync(); }
        finally { gate.Release(); }
    }

    public async Task<BrowserStatusResponse> OpenAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (IsOpen) return await StatusAsync();
            await CloseOwnedBrowserAsync();
            playwright = await Playwright.CreateAsync();
            browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = false });
            page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1280, Height = 800 } });
            page.SetDefaultTimeout(5000);
            await page.GotoAsync(ChartUrl, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 45000 });
            return await StatusAsync();
        }
        catch (Exception exception) when (exception is PlaywrightException or TimeoutException)
        {
            await CloseOwnedBrowserAsync();
            throw new BrowserControlException("Could not open C-MAP. Check internet access and that Google Chrome is installed.", 502);
        }
        finally { gate.Release(); }
    }

    public async Task<BrowserStatusResponse> CommandAsync(BrowserCommand command, CancellationToken ct)
    {
        if (!Enum.IsDefined(command))
            throw new BrowserControlException("Unknown command. Use ZoomIn, ZoomOut, North, South, East or West.", 400);
        await gate.WaitAsync(ct);
        try
        {
            if (!IsOpen || page is null)
                throw new BrowserControlException("Open the chart browser first.", 409);
            var map = page.Locator("canvas.mapboxgl-canvas[aria-label='Map']");
            await map.WaitForAsync(new() { State = WaitForSelectorState.Visible });
            var bounds = await map.BoundingBoxAsync();
            if (bounds is null || bounds.Width < 200 || bounds.Height < 200)
                throw new BrowserControlException("The chart is not ready or its layout changed. Check the separate browser window.", 409);
            var x = bounds.X + bounds.Width / 2;
            var y = bounds.Y + bounds.Height / 2;
            // Trial hit testing detects cookie dialogs and other overlays without clicking them.
            await map.ClickAsync(new() { Trial = true, Position = new() { X = bounds.Width / 2, Y = bounds.Height / 2 } });
            ct.ThrowIfCancellationRequested();
            await page.Mouse.MoveAsync(x, y);
            if (command is BrowserCommand.ZoomIn or BrowserCommand.ZoomOut)
                await page.Mouse.WheelAsync(0, command == BrowserCommand.ZoomIn ? -450 : 450);
            else
            {
                var distance = Math.Min(bounds.Width, bounds.Height) * 0.22f;
                var (dx, dy) = command switch
                {
                    BrowserCommand.North => (0f, distance),
                    BrowserCommand.South => (0f, -distance),
                    BrowserCommand.East => (-distance, 0f),
                    BrowserCommand.West => (distance, 0f),
                    _ => throw new BrowserControlException("Unsupported pan command.", 400)
                };
                await page.Mouse.DownAsync();
                try { await page.Mouse.MoveAsync(x + dx, y + dy, new() { Steps = 12 }); }
                finally { await page.Mouse.UpAsync(); }
            }
            await Task.Delay(800, ct);
            return await StatusAsync();
        }
        catch (Exception exception) when (exception is PlaywrightException or TimeoutException)
        {
            throw new BrowserControlException("The gesture could not be sent. Dismiss cookie dialogs or other overlays in the chart window, and check that the map has loaded. Reopen it if the window was closed.", 502);
        }
        finally { gate.Release(); }
    }

    public async Task<ChartSnapshot> CaptureAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { return await CaptureCoreAsync(ct); }
        catch (Exception exception) when (exception is PlaywrightException or TimeoutException)
        {
            logger.LogWarning(exception, "Chart screenshot capture failed.");
            throw new BrowserControlException("Could not capture the chart. Check that the chart window is open and has loaded, then try again.", 502);
        }
        finally { gate.Release(); }
    }

    private async Task<ChartSnapshot> CaptureCoreAsync(CancellationToken ct)
    {
        if (!IsOpen || page is null)
            throw new BrowserControlException("Open the chart browser before saving a PNG.", 409);
        await page.Locator("canvas.mapboxgl-canvas[aria-label='Map']")
            .WaitForAsync(new() { State = WaitForSelectorState.Visible });
        if (await page.Locator(SearchPanelSelector).CountAsync() != 1)
            throw new BrowserControlException("Could not identify the chart search panel to hide it. The site layout may have changed; no image was saved.", 409);
        if (await page.Locator(LocateControlSelector).CountAsync() != 1 ||
            await page.Locator(ZoomControlSelector).CountAsync() != 1)
            throw new BrowserControlException("Could not identify the chart location and zoom controls to hide them. The site layout may have changed; no image was saved.", 409);
        var loginCount = await page.Locator(LoginControlSelector).CountAsync();
        if (loginCount > 1 || (loginCount == 0 && await page.GetByRole(AriaRole.Button, new() { Name = "LOG IN", Exact = true }).CountAsync() > 0))
            throw new BrowserControlException("Could not identify the chart login control to hide it. The site layout may have changed; no image was saved.", 409);
        ct.ThrowIfCancellationRequested();
        var before = await StatusAsync();
        var capturedAt = DateTimeOffset.UtcNow;
        var image = await page.ScreenshotAsync(new() {
            Type = ScreenshotType.Png, Scale = ScreenshotScale.Css, FullPage = false, Timeout = 5000,
            Style = ScreenshotStyle
        });
        var after = await StatusAsync();
        var coordinates = before.Coordinates;
        if (coordinates.Status != "available" || after.Coordinates.Status != "available")
            coordinates = new("unavailable", "Coordinates could not be verified for this screenshot. " +
                (coordinates.Reason ?? after.Coordinates.Reason), null);
        else if (coordinates.Corners != after.Coordinates.Corners || coordinates.Canvas != after.Coordinates.Canvas ||
            coordinates.Bearing != after.Coordinates.Bearing || coordinates.Pitch != after.Coordinates.Pitch ||
            coordinates.Zoom != after.Coordinates.Zoom ||
            (coordinates.TilesLoaded == true && after.Coordinates.TilesLoaded != true))
            coordinates = new("unavailable", "The map moved, resized or started loading during capture. Take another screenshot after it settles.", null);
        else
            coordinates = coordinates with { ObservedAt = capturedAt };
        ct.ThrowIfCancellationRequested();
        var json = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            source = ChartUrl,
            capturedAt,
            coordinateSystem = "WGS84",
            coordinateOrder = "longitude,latitude",
            coordinateSource = "experimental private React/Mapbox unproject",
            screenshotScale = "CSS pixels",
            coordinates,
            warning = "Not for navigation. Undocumented coordinate source. Corner positions describe the chart canvas, not page controls. This PNG is not a certified georeferenced chart."
        }, JsonSerializerOptions.Web);
        return new(PngMetadata.Embed(image, json), coordinates.Status, ChartFileNames.FromCoordinates(coordinates));
    }

    public async Task CloseAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { await CloseOwnedBrowserAsync(); }
        finally { gate.Release(); }
    }

    private bool IsOpen => browser is { IsConnected: true } && page is { IsClosed: false };

    private async Task<BrowserStatusResponse> StatusAsync()
    {
        if (!IsOpen || page is null)
            return new(false, null, new("closed", "Open the chart browser to read its corners.", null));
        var scale = page.Locator(".mapboxgl-ctrl-scale");
        ViewportCoordinatesResponse coordinates;
        try
        {
            var json = await page.EvaluateAsync<string>($"JSON.stringify(({CoordinateScript})())");
            coordinates = JsonSerializer.Deserialize<ViewportCoordinatesResponse>(json, JsonSerializerOptions.Web)
                ?? throw new JsonException("The coordinate reader returned no result.");
            if (coordinates.Status == "available")
                coordinates = coordinates with { ObservedAt = DateTimeOffset.UtcNow };
        }
        catch (Exception exception) when (exception is PlaywrightException or TimeoutException or JsonException)
        {
            logger.LogWarning(exception, "Experimental corner inspection failed.");
            coordinates = new("unavailable", "The chart could not be inspected. Reopen it or check whether the site changed.", null);
        }
        return new(true, await scale.CountAsync() == 1 ? await scale.TextContentAsync() : null, coordinates);
    }

    private static string ReadCoordinateScript()
    {
        using var stream = typeof(BrowserController).Assembly.GetManifestResourceStream("ScanChart.Api.BrowserCoordinates.js")
            ?? throw new InvalidOperationException("The coordinate-reader resource is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private async Task CloseOwnedBrowserAsync()
    {
        try
        {
            if (browser is { IsConnected: true }) await browser.CloseAsync();
        }
        finally
        {
            page = null;
            browser = null;
            playwright?.Dispose();
            playwright = null;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => CloseAsync(cancellationToken);
}
