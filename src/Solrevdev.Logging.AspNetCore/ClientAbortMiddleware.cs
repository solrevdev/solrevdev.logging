using Microsoft.AspNetCore.Http;

namespace Solrevdev.Logging.AspNetCore;

/// <summary>
/// Turns a request the client abandoned into a 499 rather than an exception, so Serilog's
/// summary line does not report a 500 that nobody received.
/// </summary>
/// <remarks>
/// <para>
/// Measured on Forefront's live log on 14 December 2026: three requests during a cold start
/// after an Aurora pause were written as Error with StatusCode 500 and an
/// <see cref="OperationCanceledException"/>. The browser had dropped them while a cookie check
/// waited on the database with <c>HttpContext.RequestAborted</c>. Serilog's request logging
/// writes StatusCode 500 whenever an exception reaches it, so changing the level function alone
/// would still log "500", only at Information.
/// </para>
/// <para>
/// This is the one place the package changes a response, and only one that nobody will read.
/// It catches the exception only when <c>RequestAborted</c> has fired. A cancellation from any
/// other token, such as a timeout, still propagates and still logs as a 500. ASP.NET Core's own
/// <c>ExceptionHandlerMiddleware</c> treats an aborted request the same way, but in these
/// applications it sits outside request logging and runs too late to help.
/// </para>
/// </remarks>
internal static class ClientAbortMiddleware
{
    /// <summary>The status nginx uses for "client closed request". No framework constant exists.</summary>
    internal const int ClientClosedRequest = 499;

    internal static async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // A started response already carries a status the client may have seen part of.
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = ClientClosedRequest;
            }
        }
    }
}
