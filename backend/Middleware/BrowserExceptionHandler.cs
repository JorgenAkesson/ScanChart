using Microsoft.AspNetCore.Diagnostics;

namespace ScanChart.Middleware;

public sealed class BrowserExceptionHandler(ILogger<BrowserExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        if (exception is not BrowserControlException failure) return false;
        logger.LogWarning("Browser controller request failed with status {Status}: {Reason}", failure.StatusCode, failure.Message);
        await Results.Problem(failure.Message, statusCode: failure.StatusCode).ExecuteAsync(context);
        return true;
    }
}
