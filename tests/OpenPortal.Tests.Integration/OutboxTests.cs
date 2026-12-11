using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenPortal.Notifications.Domain;
using OpenPortal.Notifications.Infrastructure.Configuration;
using OpenPortal.Notifications.Infrastructure.Persistence;
using OpenPortal.SharedKernel.Messaging;
using OpenPortal.SharedKernel.Time;

namespace OpenPortal.Tests.Integration;

public sealed class OutboxTests(OpenPortalFactory factory) : IClassFixture<OpenPortalFactory>
{
    [Theory]
    [InlineData("0", 1)]
    [InlineData("-5", 1)]
    [InlineData("25", 25)]
    public async Task Outbox_batch_size_is_always_positive(string configured, int expected)
    {
        await using var host = factory.WithWebHostBuilder(builder => builder.UseSetting("Outbox:BatchSize", configured));

        var options = host.Services.GetRequiredService<IOptions<OutboxOptions>>().Value;
        options.BatchSize.ShouldBe(expected);
    }

    [Fact]
    public async Task Outbox_search_matches_older_messages_before_paging()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);
        using var client = admin;
        var now = DateTimeOffset.UtcNow;
        var oldest = OutboxMessage.Create(Guid.NewGuid(), "test-email", "{}", "first%recipient@example.test", now).Value;
        oldest.MarkAttemptFailed("SMTP rejected recipient", now, maxAttempts: 1, permanent: true);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
            db.OutboxMessages.Add(oldest);
            for (var index = 1; index <= 50; index++)
            {
                var created = now.AddSeconds(index);
                var message = OutboxMessage.Create(Guid.NewGuid(), "test-email", "{}", $"first{index}recipient@example.test", created).Value;
                message.MarkDelivered(created);
                db.OutboxMessages.Add(message);
            }

            await db.SaveChangesAsync();
        }

        var secondPage = await Scenario.GetJsonAsync(client, "/api/admin/outbox?type=test-email&page=2");
        secondPage.GetProperty("items").GetArrayLength().ShouldBe(1);
        secondPage.GetProperty("items")[0].GetProperty("id").GetGuid().ShouldBe(oldest.Id);

        var byRecipient = await Scenario.GetJsonAsync(client, "/api/admin/outbox?search=%20FIRST%25RECIPIENT%20");
        byRecipient.GetProperty("total").GetInt32().ShouldBe(1);
        byRecipient.GetProperty("items")[0].GetProperty("id").GetGuid().ShouldBe(oldest.Id);

        var byError = await Scenario.GetJsonAsync(client, "/api/admin/outbox?status=failed&search=REJECTED");
        byError.GetProperty("total").GetInt32().ShouldBe(1);
        var delivered = await Scenario.GetJsonAsync(client, "/api/admin/outbox?status=delivered&search=TEST-EMAIL");
        delivered.GetProperty("total").GetInt32().ShouldBe(50);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_replaced_attempt_cannot_change_the_new_attempts_state(bool newerAttemptHasFinished)
    {
        var clock = new TestClock();
        var handler = new PausedDelivery();
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IClock>(clock));
            services.AddSingleton<IOutboxHandler>(handler);
        }));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var cancellation = timeout.Token;
        var messageId = Guid.NewGuid();
        var outbox = host.Services.GetRequiredService<IOutbox>();
        var processorType = typeof(NotificationsDbContext).Assembly.GetType("OpenPortal.Notifications.Infrastructure.Services.OutboxProcessor")!;
        var processor = host.Services.GetRequiredService(processorType);
        var first = outbox.EnqueueAsync(new OutboxMessageDraft(handler.Type, "test") { MessageId = messageId }, cancellation);
        Task<bool>? second = null;

        try
        {
            await handler.FirstStarted.Task.WaitAsync(cancellation);
            clock.Advance(TimeSpan.FromMinutes(3));
            second = (Task<bool>)processorType.GetMethod("ProcessAsync")!.Invoke(processor, [messageId, cancellation])!;
            await handler.SecondStarted.Task.WaitAsync(cancellation);

            if (newerAttemptHasFinished)
            {
                handler.FinishSecond.SetResult();
                (await second).ShouldBeTrue();
            }

            var before = await ReadAsync();
            handler.FinishFirst.SetResult();
            await first;
            var after = await ReadAsync();

            after.Status.ShouldBe(newerAttemptHasFinished ? OutboxMessageStatus.Delivered : OutboxMessageStatus.Pending);
            after.Attempts.ShouldBe(before.Attempts);
            after.LockedBy.ShouldBe(before.LockedBy);
            after.LockedUntilUtc.ShouldBe(before.LockedUntilUtc);
            after.LastError.ShouldBeNull();

            handler.FinishSecond.TrySetResult();
            (await second).ShouldBeTrue();
            var delivered = await ReadAsync();
            delivered.Status.ShouldBe(OutboxMessageStatus.Delivered);
            delivered.Attempts.ShouldBe(1);
            delivered.LockedBy.ShouldBeNull();
            delivered.LockedUntilUtc.ShouldBeNull();
        }
        finally
        {
            handler.FinishFirst.TrySetResult();
            handler.FinishSecond.TrySetResult();
            await first;
            if (second is not null)
            {
                await second;
            }
        }

        async Task<OutboxMessage> ReadAsync()
        {
            await using var scope = host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
            return await db.OutboxMessages.AsNoTracking().SingleAsync(message => message.Id == messageId, cancellation);
        }
    }

    private sealed class TestClock : IClock
    {
        private long _offsetTicks;

        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref _offsetTicks));

        public void Advance(TimeSpan offset) => Interlocked.Add(ref _offsetTicks, offset.Ticks);
    }

    private sealed class PausedDelivery : IOutboxHandler
    {
        private int _attempts;

        public string Type => "test-outbox-delivery";
        public TaskCompletionSource FirstStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FinishFirst { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FinishSecond { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task HandleAsync(string payload, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _attempts) == 1)
            {
                FirstStarted.SetResult();
                await FinishFirst.Task.WaitAsync(cancellationToken);
                throw new OutboxPermanentFailureException("The original attempt failed.");
            }

            SecondStarted.SetResult();
            await FinishSecond.Task.WaitAsync(cancellationToken);
        }
    }
}
