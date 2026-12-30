using System.Text.Json.Serialization;
using System.Text.Json;
using Microsoft.Playwright;
using ScanChart;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ScanChart.Middleware.BrowserExceptionHandler>();
builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton<BrowserController>();
builder.Services.AddSingleton<IBrowserController>(services => services.GetRequiredService<BrowserController>());
builder.Services.AddHostedService(services => services.GetRequiredService<BrowserController>());
builder.Services.AddSingleton<KapConverter>();
var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.Use(async (context, next) =>
{
    var host = context.Request.Host.Host;
    var origin = context.Request.Headers.Origin.ToString();
    if (host is not ("127.0.0.1" or "localhost") ||
        (origin.Length > 0 && origin is not ("http://127.0.0.1:5173" or "http://localhost:5173" or "http://127.0.0.1:5080" or "http://localhost:5080")))
    {
        await Results.Problem("Only the local ScanChart app may control this browser.", statusCode: 403).ExecuteAsync(context);
        return;
    }
    await next(context);
});
app.MapOpenApi();
app.MapGet("/api/health", () => TypedResults.Ok(new { status = "ok" }));
app.MapGet("/api/browser", async (IBrowserController browser, CancellationToken ct) =>
    TypedResults.Ok(await browser.GetStatusAsync(ct)))
    .WithSummary("Read window status, visible scale and experimental screen-corner coordinates.");
app.MapPost("/api/browser/open", async (IBrowserController browser, CancellationToken ct) =>
    TypedResults.Ok(await browser.OpenAsync(ct)))
    .WithSummary("Open C-MAP in a separate visible Google Chrome window; reuse an existing window.");
app.MapPost("/api/browser/command", async (BrowserCommandRequest request, IBrowserController browser, CancellationToken ct) =>
    TypedResults.Ok(await browser.CommandAsync(request.Command, ct)))
    .WithSummary("Send a normal wheel or drag gesture to the chart. No C-MAP API is used.");
app.MapDelete("/api/browser", async (IBrowserController browser, CancellationToken ct) =>
{
    await browser.CloseAsync(ct);
    return TypedResults.NoContent();
}).WithSummary("Close only the browser owned by ScanChart.");
app.MapPost("/api/browser/snapshot", async (IBrowserController browser, HttpContext context, CancellationToken ct) =>
{
    var snapshot = await browser.CaptureAsync(ct);
    context.Response.Headers["X-ScanChart-Coordinates"] = snapshot.CoordinateStatus;
    if (snapshot.FileStem is not null) context.Response.Headers["X-ScanChart-File-Stem"] = snapshot.FileStem;
    return TypedResults.File(snapshot.Image, "image/png", $"{snapshot.FileStem ?? "scanchart-map"}.png");
})
    .WithSummary("Download a PNG of the visible chart webpage, including on-screen controls and attribution.")
    .WithDescription("Embeds ScanChart JSON in a PNG iTXt chunk, including capture time and verified corners or an explicit unavailable reason. No chart-content analysis is performed.")
    .ProducesProblem(StatusCodes.Status409Conflict)
    .ProducesProblem(StatusCodes.Status502BadGateway);
app.MapPost("/api/browser/kap", async (HttpContext context, KapConverter converter, CancellationToken ct) =>
{
    var kap = await converter.ConvertAsync(context.Request.Body, ct);
    return TypedResults.File(kap.Image, "application/octet-stream", $"{kap.FileStem}.kap");
}).WithSummary("Convert a ScanChart PNG into an approximate, test-only KAP.")
  .WithDescription("Assumes north-up, untilted Web Mercator; not suitable for navigation.");
app.MapGet("/api/browser/batch", () => TypedResults.Ok(new { available = true }))
    .WithSummary("Check whether automatic area capture is available.");
app.MapPost("/api/browser/batch", async (BatchCaptureRequest request, HttpContext context,
    BrowserController browser, KapConverter converter, ILoggerFactory loggerFactory, CancellationToken ct) =>
{
    if (!double.IsFinite(request.ScaleMeters) || request.ScaleMeters <= 0 || request.ScaleMeters > 10_000_000)
    {
        await Results.Problem("Scale must be greater than zero and at most 10,000,000 metres.", statusCode: 400).ExecuteAsync(context);
        return;
    }
    context.Response.ContentType = "application/x-ndjson; charset=utf-8";
    context.Response.Headers.CacheControl = "no-store";
    var logger = loggerFactory.CreateLogger("BatchCapture");
    var last = new BatchCaptureProgress("working", "Preparing capture.", 0);
    async Task Report(BatchCaptureProgress progress, CancellationToken token)
    {
        last = progress;
        await context.Response.WriteAsync(JsonSerializer.Serialize(progress, JsonSerializerOptions.Web) + "\n", token);
        await context.Response.Body.FlushAsync(token);
    }
    try { await browser.CaptureBatchAsync(request.ScaleMeters, converter, Report, ct); }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    catch (BrowserControlException ex)
    {
        logger.LogWarning("Batch capture stopped: {Reason}", ex.Message);
        await Report(last with { State = "failed", Message = ex.Message }, ct);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlaywrightException or TimeoutException or JsonException)
    {
        logger.LogWarning(ex, "Batch capture failed.");
        await Report(last with { State = "failed", Message = "Batch capture failed. Already saved files remain in the output folder; check the backend log." }, ct);
    }
}).WithSummary("Capture the current viewport as approximate test-only KAP files.")
  .WithDescription("Starts at the upper-left and saves files into the Windows Downloads folder until the area is covered or the request is cancelled. Not for navigation.");
app.Run();
