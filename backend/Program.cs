using System.Text.Json.Serialization;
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
    .WithSummary("Open C-MAP in a separate visible Microsoft Edge window; reuse an existing window.");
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
    return TypedResults.File(snapshot.Image, "image/png", $"scanchart-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.png");
})
    .WithSummary("Download a PNG of the visible chart webpage, including on-screen controls and attribution.")
    .WithDescription("Embeds ScanChart JSON in a PNG iTXt chunk, including capture time and verified corners or an explicit unavailable reason. No chart-content analysis is performed.")
    .ProducesProblem(StatusCodes.Status409Conflict)
    .ProducesProblem(StatusCodes.Status502BadGateway);
app.MapPost("/api/browser/kap", async (HttpContext context, KapConverter converter, CancellationToken ct) =>
{
    var kap = await converter.ConvertAsync(context.Request.Body, ct);
    return TypedResults.File(kap, "application/octet-stream", "scanchart-map-TEST-ONLY-NOT-FOR-NAVIGATION.kap");
}).WithSummary("Convert a ScanChart PNG into an approximate, test-only KAP.")
  .WithDescription("Assumes north-up, untilted Web Mercator; not suitable for navigation.");
app.Run();
