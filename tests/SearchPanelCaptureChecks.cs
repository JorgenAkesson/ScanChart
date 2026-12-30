#:project ..\backend\ScanChart.Api.csproj

using Microsoft.Playwright;
using ScanChart;

AppContext.SetSwitch("System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault", true);
using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true });
var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 320, Height = 240 } });
await page.SetContentAsync("""
    <style>
      body { margin: 0; background: rgb(0, 0, 255); }
      .styles__SearchWrapper-sc-test { position: absolute; left: 20px; top: 20px; width: 120px; height: 80px; background: rgb(255, 0, 0); }
      input { margin-top: 30px; }
      .styles__LoginWidget-sc-test { position: absolute; left: 240px; top: 20px; }
      .styles__LoginWidget-sc-test button { width: 60px; height: 30px; background: rgb(255, 0, 255); border: 0; }
      .styles__WidgetsWrapper-test { position: absolute; left: 260px; top: 110px; }
      .styles__WidgetsWrapper-test > button { width: 30px; height: 30px; background: rgb(255, 255, 0); border: 0; }
      .styles__ZoomControlWrapper-sc-test button { width: 30px; height: 30px; background: rgb(0, 255, 255); border: 0; display: block; }
      .mapboxgl-ctrl-scale { position: absolute; left: 160px; top: 180px; width: 60px; height: 15px; background: rgb(255, 128, 0); }
      #attribution { position: absolute; left: 280px; top: 210px; width: 20px; height: 15px; background: rgb(0, 128, 0); }
      #warning { position: absolute; left: 240px; top: 210px; width: 20px; height: 15px; background: rgb(128, 0, 0); }
    </style>
    <div class="styles__SearchWrapper-sc-test">
      <div><form><input name="searchBarInput" placeholder="Where to?"></form></div>
      <div>SEARCH BY COORDINATES</div>
    </div>
    <div class="styles__LoginWidget-sc-test"><button aria-label="Log in"></button></div>
    <div class="styles__WidgetsWrapper-test">
      <button aria-label="Location"></button>
      <div class="styles__ZoomControlWrapper-sc-test">
        <button aria-label="Zoom in"></button><button aria-label="Zoom out"></button>
      </div>
    </div>
    <div class="mapboxgl-ctrl-scale">1km</div>
    <div id="attribution" aria-label="attribution"></div>
    <div id="warning" aria-label="not for navigation"></div>
    """);
if (await page.Locator(BrowserController.SearchPanelSelector).CountAsync() != 1)
    throw new InvalidOperationException("The search panel was not uniquely identified.");
foreach (var selector in new[] { BrowserController.LoginControlSelector, BrowserController.LocateControlSelector, BrowserController.ZoomControlSelector, BrowserController.ScaleControlSelector })
    if (await page.Locator(selector).CountAsync() != 1)
        throw new InvalidOperationException($"A chart control was not uniquely identified: {selector}.");
var before = await page.ScreenshotAsync();
var captured = await page.ScreenshotAsync(new() { Style = BrowserController.ScreenshotStyle });
var after = await page.ScreenshotAsync();
await CheckPixel(before, 25, 25, [255, 0, 0], "search panel before capture");
await CheckPixel(captured, 25, 25, [0, 0, 255], "chart behind hidden search panel");
await CheckPixel(after, 25, 25, [255, 0, 0], "search panel restored after capture");
foreach (var (x, y, color, name) in new (int, int, int[], string)[] {
    (245, 25, [255, 0, 255], "login"), (265, 115, [255, 255, 0], "location"),
    (265, 145, [0, 255, 255], "zoom"), (215, 190, [255, 128, 0], "scale") })
{
    await CheckPixel(before, x, y, color, $"{name} before capture");
    await CheckPixel(captured, x, y, [0, 0, 255], $"chart behind hidden {name}");
    await CheckPixel(after, x, y, color, $"{name} restored after capture");
}
await CheckPixel(captured, 285, 215, [0, 128, 0], "attribution preserved");
await CheckPixel(captured, 245, 215, [128, 0, 0], "navigation warning preserved");
if (!await page.Locator("input[name='searchBarInput']").IsVisibleAsync())
    throw new InvalidOperationException("The search input must remain visible after capture.");
Console.WriteLine("PASS: Controls and scale hidden only during capture; chart, warning and attribution preserved.");

async Task CheckPixel(byte[] image, int x, int y, int[] expected, string description)
{
    var actual = await page.EvaluateAsync<int[]>("""
        async ({ data, x, y }) => {
          const image = new Image();
          image.src = `data:image/png;base64,${data}`;
          await image.decode();
          const canvas = document.createElement('canvas');
          canvas.width = image.width; canvas.height = image.height;
          const context = canvas.getContext('2d');
          context.drawImage(image, 0, 0);
          return Array.from(context.getImageData(x, y, 1, 1).data).slice(0, 3);
        }
        """, new { data = Convert.ToBase64String(image), x, y });
    if (!actual.SequenceEqual(expected))
        throw new InvalidOperationException($"Unexpected pixel for {description}: {string.Join(",", actual)}.");
}
