using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Hosting;

namespace Solrevdev.Logging.AspNetCore.Tests;

/// <summary>
/// A request the client abandoned, run through Serilog's REAL request logging middleware as
/// <c>UseSolrevdevRequestLogging</c> wires it.
/// </summary>
/// <remarks>
/// Serilog writes StatusCode 500 whenever an exception reaches it, so these assert on the
/// summary line itself, not on the level function.
/// </remarks>
[Collection(SerilogLoggerCollection.Name)]
public class ClientAbortTests
{
    private sealed record Run(List<LogEvent> Events, HttpContext Context, Exception? Escaped)
    {
        public LogEvent Summary => Assert.Single(Events);
    }

    private sealed class StartedResponseFeature : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }

    private static async Task<Run> RunAsync(RequestDelegate endpoint, bool aborted, bool started = false)
    {
        var sink = new CollectingSink();
        using var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();

        var services = new ServiceCollection();
        services.AddSolrevdevRequestLogging();
        services.AddSingleton(new DiagnosticContext(logger));

        var app = new ApplicationBuilder(services.BuildServiceProvider());
        app.UseSolrevdevRequestLogging(options => options.Logger = logger);
        app.Run(endpoint);

        var context = new DefaultHttpContext();
        if (started)
        {
            context.Features.Set<IHttpResponseFeature>(new StartedResponseFeature { StatusCode = 200 });
        }

        context.Request.Scheme = "https";
        context.Request.Host = new HostString("app.example.com");
        context.Request.Method = "GET";
        context.Request.Path = "/staff";
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.42");

        using var abort = new CancellationTokenSource();
        context.RequestAborted = abort.Token;
        if (aborted)
        {
            await abort.CancelAsync();
        }

        Exception? escaped = null;
        try
        {
            await app.Build()(context);
        }
        catch (Exception exception)
        {
            escaped = exception;
        }

        return new Run(sink.Events, context, escaped);
    }

    private static int? StatusCode(LogEvent logEvent) =>
        logEvent.Properties.TryGetValue("StatusCode", out var value) ? (value as ScalarValue)?.Value as int? : null;

    private static Task ThrowsOnAbort(HttpContext context)
    {
        context.RequestAborted.ThrowIfCancellationRequested();
        throw new OperationCanceledException("not aborted");
    }

    [Fact]
    public async Task An_aborted_request_logs_499_at_Information_with_no_exception()
    {
        var run = await RunAsync(ThrowsOnAbort, aborted: true);

        Assert.Null(run.Escaped);
        Assert.Equal(499, run.Context.Response.StatusCode);
        Assert.Equal(499, StatusCode(run.Summary));
        Assert.Equal(LogEventLevel.Information, run.Summary.Level);
        Assert.Null(run.Summary.Exception);
    }

    [Fact]
    public async Task A_cancellation_without_an_abort_still_throws_and_logs_500_as_Error()
    {
        // A timeout token, say: the client is still waiting and did get a 500.
        var run = await RunAsync(ThrowsOnAbort, aborted: false);

        Assert.IsType<OperationCanceledException>(run.Escaped);
        Assert.Equal(500, StatusCode(run.Summary));
        Assert.Equal(LogEventLevel.Error, run.Summary.Level);
        Assert.IsType<OperationCanceledException>(run.Summary.Exception);
    }

    [Fact]
    public async Task Another_exception_on_an_aborted_request_still_throws()
    {
        var run = await RunAsync(_ => throw new InvalidOperationException("a real fault"), aborted: true);

        Assert.IsType<InvalidOperationException>(run.Escaped);
        Assert.Equal(LogEventLevel.Error, run.Summary.Level);
    }

    [Fact]
    public async Task An_aborted_request_whose_response_had_started_keeps_its_status()
    {
        var run = await RunAsync(ThrowsOnAbort, aborted: true, started: true);

        Assert.Null(run.Escaped);
        Assert.Equal(200, run.Context.Response.StatusCode);
        Assert.Equal(200, StatusCode(run.Summary));
        Assert.Null(run.Summary.Exception);
    }
}
