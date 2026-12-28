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
app.MapPost("/api/browser/snapshot", async (IBrowserController browser, CancellationToken ct) =>
    TypedResults.File(await browser.CaptureAsync(ct), "image/png", $"scanchart-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.png"))
    .WithSummary("Download a PNG of the visible chart webpage, including on-screen controls and attribution.")
    .WithDescription("Capture only chart content you are permitted to copy. This performs no analysis or extraction.")
    .ProducesProblem(StatusCodes.Status409Conflict)
    .ProducesProblem(StatusCodes.Status502BadGateway);
app.Run();
