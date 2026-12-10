using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenPortal.Client;

namespace OpenPortal.Tests.Integration;

public sealed class SdkAnnouncementTests
{
    [Theory]
    [InlineData(HttpStatusCode.OK, "text/html", "<html>Maintenance</html>", "LogUnexpectedResponse")]
    [InlineData(HttpStatusCode.NoContent, null, null, "LogUnexpectedResponse")]
    [InlineData(HttpStatusCode.OK, "application/json", "null", "LogUnexpectedResponse")]
    [InlineData(HttpStatusCode.OK, "application/json", """{"clientId":"demo","status":"waiting"}""", "LogAnnounced")]
    [InlineData(HttpStatusCode.ServiceUnavailable, null, null, "LogRefused")]
    public async Task An_unexpected_announcement_response_does_not_stop_the_sdk_host(
        HttpStatusCode status, string? contentType, string? body, string expectedLog)
    {
        var parsed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenPortal:Authority"] = "https://portal.example.test",
            ["OpenPortal:BaseUrl"] = "https://application.example.test",
            ["OpenPortal:ClientId"] = "demo",
            ["OpenPortal:ProvisioningKey"] = "test-key",
        });
        builder.Services.AddOpenPortalAuthentication(builder.Configuration);
        builder.Services.AddHttpClient("OpenPortal.Announcement")
            .ConfigurePrimaryHttpMessageHandler(() => new AnnouncementResponse(status, contentType, body));
        builder.Logging.AddProvider(new AnnouncementLogger(parsed));
        using var host = builder.Build();
        await host.StartAsync();

        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = lifetime.ApplicationStopping.Register(() => stopping.TrySetResult());
        var completed = await Task.WhenAny(parsed.Task, stopping.Task).WaitAsync(TimeSpan.FromSeconds(10));

        completed.ShouldBeSameAs(parsed.Task, "the host must keep running after an unexpected response");
        (await parsed.Task).ShouldBe(expectedLog);
        lifetime.ApplicationStopping.IsCancellationRequested.ShouldBeFalse();
        await host.StopAsync();
    }

    private sealed class AnnouncementResponse(HttpStatusCode status, string? contentType, string? body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = body is null ? null : new StringContent(body, Encoding.UTF8, contentType),
            });
    }

    private sealed class AnnouncementLogger(TaskCompletionSource<string> parsed) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) =>
            categoryName == "OpenPortal.Client.OpenPortalAnnouncementService" ? this : NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Dispose() { }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Name is "LogAnnounced" or "LogUnexpectedResponse" or "LogRefused")
            {
                parsed.TrySetResult(eventId.Name);
            }
        }
    }
}
