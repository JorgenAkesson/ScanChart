#:project ..\backend\ScanChart.Api.csproj

using System.Globalization;
using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Playwright;
using ScanChart;

AppContext.SetSwitch("System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault", true);
using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "msedge", Headless = true });
var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1280, Height = 800 } });
await page.SetContentAsync("""
    <style>
      body { margin: 0; }
      .mapboxgl-map, canvas { width: 1280px; height: 800px; }
      .styles__SearchWrapper-test, .styles__WidgetsWrapper-test, .styles__LoginWidget-test {
        position: absolute; top: 0; left: 0;
      }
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
      let x = 0.2, y = 1.2, zoom = 10, drag = null;
      const unit = () => 0.00001 * Math.pow(2, 10 - zoom);
      const toPosition = (xx, yy) => ({ lng: xx * 180 / Math.PI, lat: (2 * Math.atan(Math.exp(yy)) - Math.PI / 2) * 180 / Math.PI });
      const map = {
        getCanvas: () => canvas, getCenter: () => toPosition(x, y), isMoving: () => false,
        getBearing: () => 0, getPitch: () => 0, getZoom: () => zoom, areTilesLoaded: () => true,
        unproject: ([px, py]) => toPosition(x + (px - 640) * unit(), y - (py - 400) * unit()),
      };
      container.__reactFiber$test = { stateNode: { map }, return: null };
      canvas.addEventListener('wheel', event => {
        event.preventDefault();
        window.firstZoomCenter ??= [x, y];
        zoom += event.deltaY < 0 ? 1 : -1;
        const metres = 1000 * Math.pow(2, 10 - zoom);
        document.querySelector('.mapboxgl-ctrl-scale').textContent = metres >= 1000 ? `${metres / 1000}km` : `${metres}m`;
      }, { passive: false });
      canvas.addEventListener('mousedown', e => { drag = [e.clientX, e.clientY]; });
      window.addEventListener('mousemove', e => {
        if (!drag) return;
        x -= (e.clientX - drag[0]) * unit(); y += (e.clientY - drag[1]) * unit();
        drag = [e.clientX, e.clientY];
      });
      window.addEventListener('mouseup', () => { drag = null; });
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
    if (args.Contains("--limit-only"))
    {
        var partial = await Run(62.5);
        var result = partial[^1];
        Check(result.State == "partial" && result.Saved == 3 && result.Total == "289",
            "A capture exceeding the limit must report exactly three saved and incomplete coverage.");
        for (var index = 1; index <= 3; index++)
            Check(File.Exists(Path.Combine(result.Directory!, $"TEST-ONLY-NOT-FOR-NAVIGATION-{index:D3}.kap")),
                $"Missing file {index}.");
        Check(!File.Exists(Path.Combine(result.Directory!, "TEST-ONLY-NOT-FOR-NAVIGATION-004.kap")),
            "The fourth file must not be written.");
        var zoomCenter = await page.EvaluateAsync<double[]>("window.firstZoomCenter");
        Check(Math.Abs(zoomCenter[0] - (0.2 - 640 * 0.00001)) <= 1280 * 0.00001 * 0.02 &&
            Math.Abs(zoomCenter[1] - (1.2 + 400 * 0.00001)) <= 800 * 0.00001 * 0.02,
            "Zooming must begin near the original upper-left corner.");
        Console.WriteLine("PASS: Zoom starts at the upper-left; a 289-cell capture saves three KAPs and reports partial coverage.");
    }
    else
    {
    var same = await Run(800);
    Check(same[^1].State == "partial" && same[^1].Saved == 3 && same[^1].Total == "4", "Same-scale capture must retain overlap and report partial coverage.");
    Check(same[^1].Scale == "1km", "The closer previous scale must be restored and reported.");
    var originalArea = MercatorBounds.FromCoordinates((await controller.GetStatusAsync(CancellationToken.None)).Coordinates);
    var detailed = await Run(600);
    Check(detailed[^1].State == "partial" && detailed[^1].Saved == 3 && detailed[^1].Total == "9", "More detailed capture must save the first three of nine cells.");
    Check(detailed[^1].Scale == "500m", "The nearest available scale must be reported.");
    var frame = MercatorBounds.FromCoordinates((await controller.GetStatusAsync(CancellationToken.None)).Coordinates);
    var grid = new CaptureGrid(originalArea, frame);
    for (var index = 0; index < 3; index++)
    {
        var path = Path.Combine(detailed[^1].Directory!, $"TEST-ONLY-NOT-FOR-NAVIGATION-{index + 1:D3}.kap");
        var header = System.Text.Encoding.ASCII.GetString(await File.ReadAllBytesAsync(path)).Split('\x1a')[0];
        var refs = header.Split('\n').Where(line => line.StartsWith("REF/")).ToArray();
        Check(refs.Length >= 4 && header.Contains("TEST ONLY - NOT FOR NAVIGATION"), "KAP must contain reference points and warning.");
        var nw = refs[0].Trim().Split(',');
        var se = refs[2].Trim().Split(',');
        double Num(string value) => double.Parse(value, CultureInfo.InvariantCulture);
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
    Check(File.Exists(Path.Combine(first.Directory!, "TEST-ONLY-NOT-FOR-NAVIGATION-001.kap")) &&
        !File.Exists(Path.Combine(first.Directory!, "TEST-ONLY-NOT-FOR-NAVIGATION-002.kap")), "Cancellation must not save later files.");
    Console.WriteLine("PASS: Synthetic chart coverage, distinct KAP files and cancellation.");
    }
}
finally
{
    foreach (var directory in directories)
    {
        for (var index = 1; index <= 3; index++)
        {
            var file = Path.Combine(directory, $"TEST-ONLY-NOT-FOR-NAVIGATION-{index:D3}.kap");
            if (File.Exists(file)) File.Delete(file);
        }
        Directory.Delete(directory);
    }
}

void SetField(string name, object value) =>
    (typeof(BrowserController).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException($"Missing controller field {name}.")).SetValue(controller, value);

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
