#:project ..\backend\ScanChart.Api.csproj

using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Playwright;
using ScanChart;

AppContext.SetSwitch("System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault", true);
using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true });
var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1280, Height = 800 } });
await page.SetContentAsync("""
    <style>
      body { margin: 0; }
      .mapboxgl-map, canvas { width: 1280px; height: 800px; }
      .styles__SearchWrapper-test, .styles__WidgetsWrapper-test, .styles__LoginWidget-test {
        position: absolute; top: 0; left: 0;
      }
      .styles__SearchWrapper-test { width: 320px; height: 160px; background: white; }
    </style>
    <div class="mapboxgl-map"><canvas class="mapboxgl-canvas" aria-label="Map" width="1280" height="800"></canvas></div>
    <div class="styles__SearchWrapper-test"><input name="searchBarInput"></div>
    <div class="styles__WidgetsWrapper-test"><button>location</button><div class="styles__ZoomControlWrapper-test"><button>zoom</button></div></div>
    <div class="styles__LoginWidget-test"><button>LOG IN</button></div>
    <div class="mapboxgl-ctrl-scale">1km</div>
    <script>
      const container = document.querySelector('.mapboxgl-map'), canvas = container.querySelector('canvas');
      const context = canvas.getContext('2d');
      const gradient = context.createLinearGradient(0, 0, 1280, 800);
      gradient.addColorStop(0, '#001188'); gradient.addColorStop(1, '#ffee88');
      context.fillStyle = gradient; context.fillRect(0, 0, 1280, 800);
      let x = 0.2, y = 1.2, zoom = 10, drag = null, dragOrigin = null, lastDragTime = 0;
      let unitFactor = 1;
      window.dragEfficiency = 1;
      const unit = () => 0.00001 * unitFactor * Math.pow(2, 10 - zoom);
      window.useTinyArea = () => {
        x = 11.11 * Math.PI / 180;
        y = Math.log(Math.tan(Math.PI / 4 + 55.55 * Math.PI / 360));
        unitFactor = 0.005;
      };
      const toPosition = (xx, yy) => ({ lng: xx * 180 / Math.PI, lat: (2 * Math.atan(Math.exp(yy)) - Math.PI / 2) * 180 / Math.PI });
      const map = {
        getCanvas: () => canvas, getCenter: () => toPosition(x, y), isMoving: () => false,
        getBearing: () => 0, getPitch: () => 0, getZoom: () => zoom, areTilesLoaded: () => true,
        unproject: ([px, py]) => toPosition(x + (px - 640) * unit(), y - (py - 400) * unit()),
      };
      container.__reactFiber$test = { stateNode: { map }, return: null };
      window.gestureTimes = [];
      canvas.addEventListener('wheel', event => {
        event.preventDefault();
        window.gestureTimes.push(performance.now());
        window.firstZoomCenter ??= [x, y];
        zoom += event.deltaY < 0 ? 1 : -1;
        const metres = 1000 * Math.pow(2, 10 - zoom);
        document.querySelector('.mapboxgl-ctrl-scale').textContent = metres >= 1000 ? `${metres / 1000}km` : `${metres}m`;
      }, { passive: false });
      canvas.addEventListener('mousedown', e => {
        window.gestureTimes.push(performance.now()); drag = [e.clientX, e.clientY]; dragOrigin = [x, y];
      });
      window.addEventListener('mousemove', e => {
        if (!drag) return;
        x -= (e.clientX - drag[0]) * unit() * window.dragEfficiency;
        y += (e.clientY - drag[1]) * unit() * window.dragEfficiency;
        lastDragTime = performance.now();
        drag = [e.clientX, e.clientY];
      });
      window.addEventListener('mouseup', () => {
        if (window.simulateInertia && dragOrigin && performance.now() - lastDragTime < 200) {
          x += (x - dragOrigin[0]) * 1.7; y += (y - dragOrigin[1]) * 1.7;
        }
        drag = null; dragOrigin = null;
      });
    </script>
    """);
var controller = new BrowserController(NullLogger<BrowserController>.Instance);
SetField("browser", browser);
SetField("page", page);
var environment = new TestEnvironment { ContentRootPath = Path.GetFullPath("backend") };
var converter = new KapConverter(environment, NullLogger<KapConverter>.Instance);
var directories = new HashSet<string>();
try
{
    if (args.Contains("--safeguards-only"))
    {
        var throttleType = typeof(BrowserController).GetNestedType("BatchMoveThrottle", BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Batch move throttle missing.");
        var throttle = Activator.CreateInstance(throttleType, nonPublic: true)
            ?? throw new InvalidOperationException("Could not create batch move throttle.");
        var wait = throttleType.GetMethod("WaitAsync")
            ?? throw new InvalidOperationException("Batch move throttle wait missing.");
        var mark = throttleType.GetMethod("MarkMoveCompleted")
            ?? throw new InvalidOperationException("Batch move completion missing.");
        Task Wait(CancellationToken token) => (Task)(wait.Invoke(throttle, [token])
            ?? throw new InvalidOperationException("Throttle did not return a task."));
        await Wait(CancellationToken.None);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        mark.Invoke(throttle, null);
        await Wait(CancellationToken.None);
        Check(timer.Elapsed >= TimeSpan.FromSeconds(2), "Automated moves must be at least two seconds apart.");
        mark.Invoke(throttle, null);
        using (var cancellation = new CancellationTokenSource(100))
        {
            try { await Wait(cancellation.Token); throw new InvalidOperationException("Throttle ignored cancellation."); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        }

        foreach (var extraInfoFirst in new[] { false, true })
        {
            var guardType = typeof(BrowserController).GetNestedType("BatchRequestGuard", BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Batch request guard missing.");
            var cdp = await page.Context.NewCDPSessionAsync(page);
            var guard = Activator.CreateInstance(guardType, BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null, args: [cdp], culture: null)
                ?? throw new InvalidOperationException("Could not create batch request guard.");
            try
            {
                var onEvent = guardType.GetMethod("OnEvent", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("Batch request event handler missing.");
                var token = (CancellationToken)(guardType.GetProperty("Token")!.GetValue(guard)
                    ?? throw new InvalidOperationException("Batch request guard token missing."));
                void Send(string method, string json)
                {
                    using var document = System.Text.Json.JsonDocument.Parse(json);
                    onEvent.Invoke(guard, [null, new CDPEvent { Method = method, Params = document.RootElement.Clone() }]);
                }
                Send("Network.requestWillBeSent", """{"requestId":"other","request":{"url":"https://example.org/tile"}}""");
                Send("Network.responseReceivedExtraInfo", """{"requestId":"other","statusCode":451}""");
                Check(!token.IsCancellationRequested, "Unrelated domains must not stop capture.");
                if (extraInfoFirst)
                    Send("Network.responseReceivedExtraInfo", """{"requestId":"tile","statusCode":451}""");
                Send("Network.requestWillBeSent", """{"requestId":"tile","request":{"url":"https://tiles.c-map.com/test.png"}}""");
                if (!extraInfoFirst)
                    Send("Network.responseReceivedExtraInfo", """{"requestId":"tile","statusCode":451}""");
                Check(token.IsCancellationRequested, "CORS-hidden rejection must stop capture in either event order.");
            }
            finally { await ((IAsyncDisposable)guard).DisposeAsync(); }
        }

        foreach (var statusCode in new[] { 401, 403, 429, 451 })
        {
            await page.RouteAsync("https://tiles.c-map.com/**", route =>
                route.FulfillAsync(new() { Status = statusCode, Body = "Rejected" }));
            try
            {
                await controller.CaptureBatchAsync(1000, converter, async (item, _) =>
                {
                    if (item.Message == "Moving to the upper-left corner.")
                        await page.EvaluateAsync("fetch('https://tiles.c-map.com/test.png').catch(() => {})");
                }, CancellationToken.None);
                throw new InvalidOperationException($"HTTP {statusCode} did not stop capture.");
            }
            catch (BrowserControlException ex) when (ex.Message.Contains($"HTTP {statusCode}")) { }
            finally { await page.UnrouteAllAsync(); }
        }
        Console.WriteLine("PASS: Two-second move delay, cancellation and C-MAP rejection handling.");
    }
    else if (args.Contains("--positioning-only"))
    {
        var status = await controller.GetStatusAsync(CancellationToken.None);
        var view = MercatorBounds.FromCoordinates(status.Coordinates);
        var throttleType = typeof(BrowserController).GetNestedType("BatchMoveThrottle", BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Batch move throttle missing.");
        var move = typeof(BrowserController).GetMethod("MoveToCellAsync", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Batch positioning missing.");
        async Task Position(MercatorBounds cell)
        {
            var throttle = Activator.CreateInstance(throttleType, nonPublic: true)
                ?? throw new InvalidOperationException("Could not create batch move throttle.");
            await (Task)(move.Invoke(controller, [cell, status.Coordinates.Zoom!.Value, status.Coordinates.Canvas!,
                throttle, CancellationToken.None, false])
                ?? throw new InvalidOperationException("Positioning did not return a task."));
        }
        await page.EvaluateAsync("window.dragEfficiency = 0");
        await Position(new(view.CenterX - view.Width * 0.2509, view.CenterY - view.Height * 0.2469,
            view.CenterX + view.Width * 0.2491, view.CenterY + view.Height * 0.2531));
        Check(await page.EvaluateAsync<int>("window.gestureTimes.length") == 0,
            "The reported small residual must not require another drag when coverage is verified.");
        await Position(new(view.CenterX - view.Width * 0.24, view.CenterY - view.Height * 0.24,
            view.CenterX + view.Width * 0.26, view.CenterY + view.Height * 0.26));
        try
        {
            await Position(new(view.East + view.Width, view.South, view.East + view.Width * 1.5, view.CenterY));
            throw new InvalidOperationException("Positioning accepted an uncovered area after stalled drags.");
        }
        catch (BrowserControlException ex) when (ex.Message.Contains("stopped responding")) { }
        await page.EvaluateAsync("window.dragEfficiency = 1; window.gestureTimes = []; x = 0.2; y = 1.2");
        var distant = new MercatorBounds(view.CenterX - view.Width * 0.85, view.CenterY + view.Height * 0.75,
            view.CenterX - view.Width * 0.75, view.CenterY + view.Height * 0.85);
        await Position(distant);
        Check(await page.EvaluateAsync<int>("window.gestureTimes.length") == 2,
            "An obstructed full-length diagonal must use two safe shorter drags.");
        await page.EvaluateAsync("""
            const dialog = document.createElement('div');
            dialog.style.cssText = 'position:fixed;inset:0;z-index:100;background:white';
            document.body.append(dialog);
            """);
        try
        {
            await Position(new(view.CenterX, view.CenterY, view.East, view.North));
            throw new InvalidOperationException("Positioning ignored a blocking dialog.");
        }
        catch (BrowserControlException ex) when (ex.Message.Contains("No unobstructed")) { }
        Console.WriteLine("PASS: Coverage-based stall handling, safe shorter drags and blocking-dialog errors.");
    }
    else if (args.Contains("--aligned-grid"))
    {
        await page.EvaluateAsync("window.dragEfficiency = 0.995; window.simulateInertia = true");
        var originalArea = MercatorBounds.FromCoordinates((await controller.GetStatusAsync(CancellationToken.None)).Coordinates);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var result = await Run(500);
        timer.Stop();
        Check(result[^1].State == "completed" && result[^1].Saved == 9 && result[^1].Total == "9",
            "Aligned capture must save all nine charts.");
        var frame = MercatorBounds.FromCoordinates((await controller.GetStatusAsync(CancellationToken.None)).Coordinates);
        var grid = new CaptureGrid(originalArea, frame);
        var captures = new List<MercatorBounds>();
        for (var index = 0; index < 9; index++)
        {
            var header = System.Text.Encoding.ASCII.GetString(await File.ReadAllBytesAsync(FileFor(result[^1].Directory!, index + 1)))
                .Split('\x1a')[0];
            var refs = header.Split('\n').Where(line => line.StartsWith("REF/")).ToArray();
            Check(refs.Length == 4, "Each chart must contain four KAP reference points.");
            var nw = refs[0].Trim().Split(',');
            var se = refs[2].Trim().Split(',');
            double Num(string value) => double.Parse(value, CultureInfo.InvariantCulture);
            double X(double lon) => lon * Math.PI / 180;
            double Y(double lat) => Math.Log(Math.Tan(Math.PI / 4 + lat * Math.PI / 360));
            var bounds = new MercatorBounds(X(Num(nw[4])), Y(Num(se[3])), X(Num(se[4])), Y(Num(nw[3])));
            var cell = grid.Cell(index);
            Check(bounds.Contains(cell), $"Chart {index + 1} must cover its assigned area.");
            Check(Math.Abs(bounds.CenterX - cell.CenterX) <= frame.Width * 0.0051 &&
                Math.Abs(bounds.CenterY - cell.CenterY) <= frame.Height * 0.0051,
                $"Chart {index + 1} must align with its grid center, not merely cover its cell.");
            captures.Add(bounds);
        }
        Check(Math.Abs(captures[0].West - captures[5].West) <= frame.Width * 0.0102 &&
            Math.Abs(captures[0].West - captures[6].West) <= frame.Width * 0.0102,
            "The left edge must stay aligned across all three rows, including the lower-left chart.");
        Check(captures[6].West <= originalArea.West && captures[6].South <= originalArea.South,
            "The lower-left chart must extend beyond both original area boundaries.");
        var moves = await page.EvaluateAsync<int>("window.gestureTimes.length");
        Check(moves == 11, $"Expected one initial drag, one zoom and nine capture drags, not {moves} movements.");
        var times = await page.EvaluateAsync<double[]>("window.gestureTimes");
        for (var index = 1; index < times.Length; index++)
            Check(times[index] - times[index - 1] >= 2000, "The faster capture must retain the two-second movement gap.");
        Check(timer.Elapsed < TimeSpan.FromSeconds(45),
            $"Nine-chart capture must improve on the previous fifty-second minimum; took {timer.Elapsed.TotalSeconds:F1} seconds.");
        Console.WriteLine($"PASS: Nine generated KAPs cover and align with gesture drift, using eleven movements in {timer.Elapsed.TotalSeconds:F1} seconds.");
    }
    else if (args.Contains("--one-capture"))
    {
        var result = await Run(1000);
        Check(result[^1].State == "completed" && result[^1].Saved == 4 && result[^1].Total == "4",
            "Same-scale capture must retain overlap for KAP references.");
        var times = await page.EvaluateAsync<double[]>("window.gestureTimes");
        Check(times.Length >= 2, "The capture must perform multiple map movements.");
        for (var index = 1; index < times.Length; index++)
            Check(times[index] - times[index - 1] >= 2000, "Map movements must be at least two seconds apart.");
        Console.WriteLine("PASS: Completed capture with at least two seconds between map movements.");
    }
    else if (args.Contains("--beyond-hundred"))
    {
        using var cancellation = new CancellationTokenSource();
        var progress = new List<BatchCaptureProgress>();
        try
        {
            await controller.CaptureBatchAsync(62.5, converter, (item, _) =>
            {
                progress.Add(item);
                if (item.Directory is not null) directories.Add(item.Directory);
                if (item.Saved == 101) cancellation.Cancel();
                return Task.CompletedTask;
            }, cancellation.Token);
            throw new InvalidOperationException("Cancellation did not stop capture.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        var result = progress.Last(item => item.Directory is not null);
        Check(result.Saved == 101 && result.Total == "289",
            "A capture must continue past 100 and stop when cancelled.");
        for (var index = 1; index <= 101; index++) _ = FileFor(result.Directory!, index);
        Check(Directory.GetFiles(result.Directory!, "*_102.kap").Length == 0,
            "Cancellation must stop before writing the 102nd file.");
        var zoomCenter = await page.EvaluateAsync<double[]>("window.firstZoomCenter");
        Check(Math.Abs(zoomCenter[0] - (0.2 - 640 * 0.00001)) <= 1280 * 0.00001 * 0.02 &&
            Math.Abs(zoomCenter[1] - (1.2 + 400 * 0.00001)) <= 800 * 0.00001 * 0.02,
            "Zooming must begin near the original upper-left corner.");
        Console.WriteLine("PASS: Zoom starts at the upper-left; capture continues past 100 and cancellation stops it.");
    }
    else
    {
    var same = await Run(800);
    Check(same[^1].State == "completed" && same[^1].Saved == 4 && same[^1].Total == "4", "Same-scale capture must retain overlap for KAP references.");
    Check(same[^1].Scale == "1km", "The closer previous scale must be restored and reported.");
    var originalArea = MercatorBounds.FromCoordinates((await controller.GetStatusAsync(CancellationToken.None)).Coordinates);
    var detailed = await Run(600);
    Check(detailed[^1].State == "completed" && detailed[^1].Saved == 9 && detailed[^1].Total == "9", "More detailed capture must cover all nine cells.");
    Check(detailed[^1].Scale == "500m", "The nearest available scale must be reported.");
    var frame = MercatorBounds.FromCoordinates((await controller.GetStatusAsync(CancellationToken.None)).Coordinates);
    var grid = new CaptureGrid(originalArea, frame);
    for (var index = 0; index < 9; index++)
    {
        var path = FileFor(detailed[^1].Directory!, index + 1);
        var header = System.Text.Encoding.ASCII.GetString(await File.ReadAllBytesAsync(path)).Split('\x1a')[0];
        var refs = header.Split('\n').Where(line => line.StartsWith("REF/")).ToArray();
        Check(refs.Length >= 4 && header.Contains("TEST ONLY - NOT FOR NAVIGATION"), "KAP must contain reference points and warning.");
        var nw = refs[0].Trim().Split(',');
        var se = refs[2].Trim().Split(',');
        double Num(string value) => double.Parse(value, CultureInfo.InvariantCulture);
        var match = Regex.Match(Path.GetFileName(path),
            @"^NW_(-?\d+\.\d{2})_(-?\d+\.\d{2})_SE_(-?\d+\.\d{2})_(-?\d+\.\d{2})_\d{3,}\.kap$");
        Check(match.Success && Math.Abs(Num(match.Groups[1].Value) - Num(nw[3])) <= 0.005001 &&
            Math.Abs(Num(match.Groups[2].Value) - Num(nw[4])) <= 0.005001 &&
            Math.Abs(Num(match.Groups[3].Value) - Num(se[3])) <= 0.005001 &&
            Math.Abs(Num(match.Groups[4].Value) - Num(se[4])) <= 0.005001,
            $"KAP {index + 1} filename must contain its rounded northwest and southeast coordinates.");
        double X(double lon) => lon * Math.PI / 180;
        double Y(double lat) => Math.Log(Math.Tan(Math.PI / 4 + lat * Math.PI / 360));
        var bounds = new MercatorBounds(X(Num(nw[4])), Y(Num(se[3])), X(Num(se[4])), Y(Num(nw[3])));
        Check(bounds.Contains(grid.Cell(index)), $"KAP {index + 1} must cover its assigned cell.");
    }
    using var cancellation = new CancellationTokenSource();
    var cancelled = new List<BatchCaptureProgress>();
    try
    {
        await controller.CaptureBatchAsync(250, converter, (item, _) =>
        {
            cancelled.Add(item);
            if (item.Directory is not null) directories.Add(item.Directory);
            if (item.Saved == 1) cancellation.Cancel();
            return Task.CompletedTask;
        }, cancellation.Token);
        throw new InvalidOperationException("Cancellation did not stop capture.");
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    var first = cancelled.Last(item => item.Directory is not null);
    Check(first.Saved == 1 && first.Total == "9", "Cancellation must retain the first completed file and report incomplete coverage.");
    _ = FileFor(first.Directory!, 1);
    Check(Directory.GetFiles(first.Directory!, "*_002.kap").Length == 0, "Cancellation must not save later files.");
    await page.EvaluateAsync("useTinyArea()");
    var tiny = await Run(250);
    Check(tiny[^1].State == "completed" && tiny[^1].Saved == 4, "Tiny viewport must be covered.");
    var names = Enumerable.Range(1, 4).Select(index => Path.GetFileNameWithoutExtension(FileFor(tiny[^1].Directory!, index))).ToArray();
    Check(names.Select(name => name[..name.LastIndexOf('_')]).Distinct().Count() == 1 &&
        names.Distinct().Count() == 4, "Matching rounded coordinates must still produce distinct filenames.");
    Console.WriteLine("PASS: Coverage, coordinate filenames, rounded-name collisions and cancellation.");
    }
}
finally
{
    foreach (var directory in directories)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "NW_*_SE_*_*.kap"))
            File.Delete(file);
        Directory.Delete(directory);
    }
}

void SetField(string name, object value) =>
    (typeof(BrowserController).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException($"Missing controller field {name}.")).SetValue(controller, value);

string FileFor(string directory, int index)
{
    var files = Directory.GetFiles(directory, $"*_{index:D3}.kap");
    Check(files.Length == 1, $"Expected exactly one file for capture {index}.");
    return files[0];
}

async Task<List<BatchCaptureProgress>> Run(double scale)
{
    var progress = new List<BatchCaptureProgress>();
    await controller.CaptureBatchAsync(scale, converter, (item, _) =>
    {
        progress.Add(item);
        if (item.Directory is not null) directories.Add(item.Directory);
        return Task.CompletedTask;
    }, CancellationToken.None);
    return progress;
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class TestEnvironment : IWebHostEnvironment
{
    public string ApplicationName { get; set; } = "ScanChart";
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    public string WebRootPath { get; set; } = "";
    public string EnvironmentName { get; set; } = "Testing";
    public string ContentRootPath { get; set; } = "";
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
