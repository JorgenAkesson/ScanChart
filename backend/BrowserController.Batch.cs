using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace ScanChart;

/// <summary>Requested scale-bar distance, in metres, for an automated test-only capture.</summary>
public sealed record BatchCaptureRequest(double ScaleMeters);

/// <summary>Progress or an explicit failure for a batch capture.</summary>
public sealed record BatchCaptureProgress(
    string State, string Message, long Saved, string? Total = null, string? Directory = null, string? Scale = null);

public sealed partial class BrowserController
{
    public async Task CaptureBatchAsync(double scaleMeters, KapConverter converter,
        Func<BatchCaptureProgress, CancellationToken, Task> report, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (!IsOpen || page is null) throw new BrowserControlException("Open the chart browser first.", 409);
            await using var guard = await BatchRequestGuard.StartAsync(page);
            using var batchCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, guard.Token);
            var batchToken = batchCancellation.Token;
            var throttle = new BatchMoveThrottle();
            try
            {
                await CaptureBatchCoreAsync(scaleMeters, converter, report, throttle, batchToken);
                batchToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && guard.StatusCode is not null)
            {
                throw new BrowserControlException($"C-MAP returned HTTP {guard.StatusCode}. Automatic capture stopped; existing files remain. Resolve the access issue before starting again.", 409);
            }
        }
        finally { gate.Release(); }
    }

    private async Task CaptureBatchCoreAsync(double scaleMeters, KapConverter converter,
        Func<BatchCaptureProgress, CancellationToken, Task> report, BatchMoveThrottle throttle, CancellationToken ct)
    {
        var initial = await WaitForSettledAsync(ct);
        var area = MercatorBounds.FromCoordinates(initial.Coordinates);
        await EnsureMapInteractiveAsync();
        await report(new("working", "Moving to the upper-left corner.", 0), ct);
        var upperLeft = new MercatorBounds(area.West, area.North, area.West, area.North);
        await MoveToCellAsync(upperLeft, initial.Coordinates.Zoom!.Value, initial.Coordinates.Canvas!, throttle, ct, centerOnCell: true);
        await report(new("working", "Selecting the nearest available scale.", 0), ct);
        var selected = await SelectScaleAsync(scaleMeters, await WaitForSettledAsync(ct), throttle, ct);
        var frame = MercatorBounds.FromCoordinates(selected.Coordinates);
        var selectedZoom = selected.Coordinates.Zoom!.Value;
        var canvas = selected.Coordinates.Canvas!;
        var grid = new CaptureGrid(area, frame);
        var total = grid.Count.ToString(CultureInfo.InvariantCulture);
        var directory = CreateBatchDirectory();
        await report(new("working", $"Selected scale: {selected.Scale}. Saving {total} images.",
            0, total, directory, selected.Scale), ct);

        for (long index = 0; index < grid.Count; index++)
        {
            var cell = grid.Cell(index);
            await report(new("working", $"Moving to area {index + 1} of {total}.", index, total, directory, selected.Scale), ct);
            await MoveToCellAsync(cell, selectedZoom, canvas, throttle, ct);
            var snapshot = await CaptureCoreAsync(ct);
            if (snapshot.CoordinateStatus != "available")
                throw new BrowserControlException("The map moved or changed while an image was captured.", 409);
            using var metadata = JsonDocument.Parse(PngMetadata.ReadScanChart(snapshot.Image));
            var captured = metadata.RootElement.GetProperty("coordinates")
                .Deserialize<ViewportCoordinatesResponse>(JsonSerializerOptions.Web)
                ?? throw new JsonException("Capture coordinates are missing.");
            if (captured.TilesLoaded != true || captured.Zoom is null ||
                Math.Abs(captured.Zoom.Value - selectedZoom) > 0.00001 ||
                captured.Canvas != canvas || !MercatorBounds.FromCoordinates(captured).Contains(cell))
                throw new BrowserControlException("A capture did not fully cover its assigned area or the map changed; remaining files were not saved.", 409);
            await using var png = new MemoryStream(snapshot.Image, writable: false);
            var kap = await converter.ConvertAsync(png, ct);
            if (!KapConverter.ReadReferenceBounds(kap.Image, captured).Contains(cell))
                throw new BrowserControlException("The generated KAP reference points do not fully cover the assigned area; remaining files were not saved.", 409);
            var path = Path.Combine(directory, $"{kap.FileStem}_{(index + 1).ToString("D3", CultureInfo.InvariantCulture)}.kap");
            var created = false;
            try
            {
                await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                created = true;
                await file.WriteAsync(kap.Image, ct);
                await file.FlushAsync(ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                if (created) File.Delete(path);
                throw;
            }
            await report(new("working", $"Saved {index + 1} of {total}.", index + 1, total, directory, selected.Scale), ct);
        }
        await report(new("completed", "The selected area was covered. Files are approximate and not for navigation.",
            grid.Count, total, directory, selected.Scale), ct);
    }

    private async Task<BrowserStatusResponse> WaitForSettledAsync(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        BrowserStatusResponse? previous = null;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsOpen) throw new BrowserControlException("The chart browser was closed during capture.", 409);
            var status = await StatusAsync();
            var c = status.Coordinates;
            if (c.Status == "available" && c.TilesLoaded is null)
                throw new BrowserControlException("The chart does not expose tile readiness; batch capture cannot verify complete images.", 409);
            if (c.Status == "available" && c.Zoom is null)
                throw new BrowserControlException("The chart does not expose its zoom level; batch capture cannot continue.", 409);
            if (c.Status == "available" && c.TilesLoaded == true && c.Zoom is double zoom && double.IsFinite(zoom) &&
                previous is not null && previous.Coordinates.Corners == c.Corners && previous.Coordinates.Canvas == c.Canvas &&
                previous.Coordinates.Zoom == c.Zoom)
                return status;
            previous = status;
            await Task.Delay(350, ct);
        }
        throw new BrowserControlException("The chart did not finish moving or loading within 30 seconds.", 504);
    }

    private async Task EnsureMapInteractiveAsync(double? targetX = null, double? targetY = null)
    {
        if (page is null) throw new BrowserControlException("Open the chart browser first.", 409);
        var canvas = page.Locator("canvas.mapboxgl-canvas[aria-label='Map']");
        var bounds = await canvas.BoundingBoxAsync();
        if (bounds is null || bounds.Width < 200 || bounds.Height < 200)
            throw new BrowserControlException("The chart canvas is not ready.", 409);
        var x = (float)(targetX ?? bounds.X + bounds.Width / 2);
        var y = (float)(targetY ?? bounds.Y + bounds.Height / 2);
        await canvas.ClickAsync(new() { Trial = true, Position = new() { X = x - bounds.X, Y = y - bounds.Y } });
        await page.Mouse.MoveAsync(x, y);
    }

    private static double ScaleInMeters(string? label)
    {
        var match = Regex.Match(label ?? "", @"^\s*(\d+(?:[.,]\d+)?)\s*(km|m)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success || !double.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var value) || value <= 0)
            throw new BrowserControlException("The chart scale is unavailable or not in metres/kilometres.", 409);
        return value * (match.Groups[2].Value.Equals("km", StringComparison.OrdinalIgnoreCase) ? 1000 : 1);
    }

    private async Task<BrowserStatusResponse> SelectScaleAsync(double target, BrowserStatusResponse initial, BatchMoveThrottle throttle, CancellationToken ct)
    {
        var current = initial;
        var currentScale = ScaleInMeters(current.Scale);
        if (currentScale == target) return current;
        var direction = target < currentScale ? -1 : 1;
        for (var step = 0; step < 80; step++)
        {
            var previous = current;
            var previousScale = currentScale;
            await EnsureMapInteractiveAsync();
            await throttle.WaitAsync(ct);
            await page!.Mouse.WheelAsync(0, direction * 120);
            throttle.MarkMoveCompleted();
            await Task.Delay(350, ct);
            current = await WaitForSettledAsync(ct);
            currentScale = ScaleInMeters(current.Scale);
            if (Math.Abs(current.Coordinates.Zoom!.Value - previous.Coordinates.Zoom!.Value) < 0.00001)
                return current;
            var crossed = direction < 0 ? currentScale <= target : currentScale >= target;
            if (!crossed) continue;
            if (Math.Abs(currentScale - target) <= Math.Abs(previousScale - target)) return current;
            for (var retry = 0; retry < 12; retry++)
            {
                await EnsureMapInteractiveAsync();
                await throttle.WaitAsync(ct);
                await page!.Mouse.WheelAsync(0, -direction * 60);
                throttle.MarkMoveCompleted();
                await Task.Delay(350, ct);
                current = await WaitForSettledAsync(ct);
                if (ScaleInMeters(current.Scale) == previousScale) return current;
            }
            throw new BrowserControlException("Could not return to the nearest displayed chart scale.", 409);
        }
        throw new BrowserControlException("Could not reach the requested chart scale within the zoom limit.", 409);
    }

    private async Task MoveToCellAsync(MercatorBounds cell, double zoom, MapCanvasResponse canvas, BatchMoveThrottle throttle, CancellationToken ct,
        bool centerOnCell = false)
    {
        var previousDistance = double.PositiveInfinity;
        var stalled = 0;
        while (true)
        {
            var status = await WaitForSettledAsync(ct);
            var c = status.Coordinates;
            if (c.Zoom is null || Math.Abs(c.Zoom.Value - zoom) > 0.00001 || c.Canvas != canvas)
                throw new BrowserControlException("The map zoom or canvas changed during batch capture.", 409);
            var view = MercatorBounds.FromCoordinates(c);
            // imgkap rounds reference coordinates to six decimals; allow for that at up to 85 degrees latitude.
            var marginX = Math.Max(view.Width * 0.005, 0.00000002);
            var marginY = Math.Max(view.Height * 0.005, 0.00000011);
            var padded = new MercatorBounds(cell.West - marginX, cell.South - marginY, cell.East + marginX, cell.North + marginY);
            if (padded.Width > view.Width || padded.Height > view.Height)
                throw new BrowserControlException("The selected zoom is too detailed to retain the required KAP reference margin.", 409);
            var deltaX = (view.CenterX - cell.CenterX) / view.Width;
            var deltaY = (cell.CenterY - view.CenterY) / view.Height;
            var centerTolerance = centerOnCell ? 0.02 : 0.005;
            if (Math.Abs(deltaX) <= centerTolerance && Math.Abs(deltaY) <= centerTolerance &&
                (centerOnCell || view.Contains(padded)))
                return;
            var distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
            stalled = distance >= previousDistance - 0.000001 ? stalled + 1 : 0;
            if (stalled >= 3)
            {
                if (!centerOnCell && view.Contains(padded))
                {
                    logger.LogDebug("Chart centering stalled, but the assigned area and KAP margin are fully covered.");
                    return;
                }
                throw new BrowserControlException($"The chart stopped responding before it reached the next area (horizontal {deltaX:F4}, vertical {deltaY:F4} screen widths/heights away).", 409);
            }
            previousDistance = distance;
            var dx = Math.Clamp(deltaX * canvas.Width, -canvas.Width * 0.8, canvas.Width * 0.8);
            var dy = Math.Clamp(deltaY * canvas.Height, -canvas.Height * 0.8, canvas.Height * 0.8);
            var candidates = (from factor in new[] { 1.0, 0.75, 0.5, 0.25 }
                let moveX = dx * factor
                let moveY = dy * factor
                let minX = Math.Max(canvas.Width * 0.1, canvas.Width * 0.1 - moveX)
                let maxX = Math.Min(canvas.Width * 0.9, canvas.Width * 0.9 - moveX)
                let minY = Math.Max(canvas.Height * 0.1, canvas.Height * 0.1 - moveY)
                let maxY = Math.Min(canvas.Height * 0.9, canvas.Height * 0.9 - moveY)
                from fractionX in new[] { 0.5, 0.1, 0.9 }
                from fractionY in new[] { 0.5, 0.1, 0.9 }
                select new {
                    X = (float)(canvas.X + minX + (maxX - minX) * fractionX),
                    Y = (float)(canvas.Y + minY + (maxY - minY) * fractionY),
                    Dx = moveX, Dy = moveY
                }).ToArray();
            var candidateIndex = await page!.EvaluateAsync<int>("""
                candidates => {
                    const canvas = document.querySelector("canvas.mapboxgl-canvas[aria-label='Map']");
                    return candidates.findIndex(point => document.elementFromPoint(point.X, point.Y) === canvas);
                }
                """, candidates);
            if (candidateIndex < 0)
                throw new BrowserControlException("No unobstructed chart drag is available. Dismiss dialogs or panels in the chart window and try again.", 409);
            var candidate = candidates[candidateIndex];
            var x = candidate.X;
            var y = candidate.Y;
            await EnsureMapInteractiveAsync(x, y);
            await throttle.WaitAsync(ct);
            await page!.Mouse.DownAsync();
            try
            {
                await page.Mouse.MoveAsync(x + (float)candidate.Dx, y + (float)candidate.Dy, new() { Steps = 12 });
                // Let the map's recent drag-velocity samples expire before release to avoid a fling.
                await Task.Delay(250, ct);
            }
            finally
            {
                await page.Mouse.UpAsync();
                throttle.MarkMoveCompleted();
            }
            await Task.Delay(350, ct);
        }
    }

    private sealed class BatchMoveThrottle
    {
        private long? lastMove;

        public async Task WaitAsync(CancellationToken ct)
        {
            if (lastMove is long previous)
            {
                var remaining = TimeSpan.FromSeconds(2) - Stopwatch.GetElapsedTime(previous);
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, ct);
            }
            ct.ThrowIfCancellationRequested();
        }

        public void MarkMoveCompleted() => lastMove = Stopwatch.GetTimestamp();
    }

    private sealed class BatchRequestGuard : IAsyncDisposable
    {
        private readonly ICDPSession session;
        private readonly CancellationTokenSource rejected = new();
        private readonly HashSet<string> requests = [];
        private readonly Dictionary<string, int> earlyStatuses = [];
        private readonly object sync = new();
        private int statusCode;
        private bool disposed;

        private BatchRequestGuard(ICDPSession session)
        {
            this.session = session;
            session.AnyEvent += OnEvent;
        }

        public CancellationToken Token => rejected.Token;
        public int? StatusCode
        {
            get
            {
                var value = Volatile.Read(ref statusCode);
                return value == 0 ? null : value;
            }
        }

        public static async Task<BatchRequestGuard> StartAsync(IPage page)
        {
            var session = await page.Context.NewCDPSessionAsync(page);
            var guard = new BatchRequestGuard(session);
            try
            {
                await session.SendAsync("Network.enable");
                return guard;
            }
            catch
            {
                await guard.DisposeAsync();
                throw;
            }
        }

        private void OnEvent(object? sender, CDPEvent e)
        {
            if (e.Params is not JsonElement data ||
                !data.TryGetProperty("requestId", out var requestIdElement) ||
                requestIdElement.GetString() is not string requestId) return;

            lock (sync)
            {
                if (disposed) return;
                var rejection = 0;
                if (e.Method == "Network.requestWillBeSent" &&
                    data.TryGetProperty("request", out var request) &&
                    request.TryGetProperty("url", out var urlElement) &&
                    Uri.TryCreate(urlElement.GetString(), UriKind.Absolute, out var url))
                {
                    requests.Remove(requestId);
                    var hasEarlyStatus = earlyStatuses.Remove(requestId, out var earlyStatus);
                    if (url.Host.Equals("c-map.com", StringComparison.OrdinalIgnoreCase) ||
                        url.Host.EndsWith(".c-map.com", StringComparison.OrdinalIgnoreCase))
                    {
                        requests.Add(requestId);
                        if (hasEarlyStatus) rejection = earlyStatus;
                    }
                }
                else if (e.Method == "Network.responseReceivedExtraInfo" &&
                    data.TryGetProperty("statusCode", out var statusElement) &&
                    statusElement.TryGetInt32(out var status))
                {
                    // CORS failures can expose the status only here, before or after requestWillBeSent.
                    if (status is 401 or 403 or 429 or 451)
                    {
                        if (requests.Contains(requestId)) rejection = status;
                        else earlyStatuses[requestId] = status;
                    }
                    requests.Remove(requestId);
                }
                else if (e.Method == "Network.responseReceived" &&
                    data.TryGetProperty("response", out var response) &&
                    response.TryGetProperty("status", out var responseStatus) &&
                    responseStatus.TryGetInt32(out var statusOnResponse) &&
                    statusOnResponse is 401 or 403 or 429 or 451 &&
                    requests.Contains(requestId))
                {
                    rejection = statusOnResponse;
                }
                if (rejection != 0 && Interlocked.CompareExchange(ref statusCode, rejection, 0) == 0)
                    rejected.Cancel();
            }
        }

        public async ValueTask DisposeAsync()
        {
            session.AnyEvent -= OnEvent;
            lock (sync) { disposed = true; }
            try { await session.DetachAsync(); }
            finally { rejected.Dispose(); }
        }
    }

    private static string CreateBatchDirectory()
    {
        if (!OperatingSystem.IsWindows())
            throw new BrowserControlException("Automatic Downloads-folder capture currently requires Windows.", 501);
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        var result = SHGetKnownFolderPath(in id, 0, IntPtr.Zero, out var pointer);
        if (result != 0) throw new BrowserControlException("Could not locate the Windows Downloads folder.", 500);
        string? downloads;
        try { downloads = Marshal.PtrToStringUni(pointer); }
        finally { Marshal.FreeCoTaskMem(pointer); }
        if (string.IsNullOrEmpty(downloads) || !Directory.Exists(downloads))
            throw new BrowserControlException("The Windows Downloads folder is unavailable.", 500);
        var directory = Path.Combine(downloads, "ScanChart", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid folderId, uint flags, IntPtr token, out IntPtr path);
}
