using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using OpenPortal.Access.Application.Notifications;
using OpenPortal.Notifications.Application.Abstractions;
using OpenPortal.SharedKernel.Jobs;
using OpenPortal.SharedKernel.Time;
using OpenPortal.Web.Authorization;
using OpenPortal.Web.Operations;
using OpenTelemetry.Trace;

namespace OpenPortal.Tests.Integration;

/// <summary>The system page: this instance's checks and background jobs, and running a job now.</summary>
public sealed class SystemStatusTests(OpenPortalFactory factory) : IClassFixture<OpenPortalFactory>
{
    [Fact]
    public async Task A_newly_registered_job_is_only_overdue_after_its_startup_grace_period()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var clock = new JobClock { UtcNow = DateTimeOffset.UtcNow.AddMinutes(5) };
        var registry = new JobRegistry(clock);
        var interval = TimeSpan.FromMinutes(1);
        registry.Register("test.readiness", interval, _ => Task.FromResult(0));
        var jobs = new OperationalJobs(registry, scope.ServiceProvider.GetRequiredService<IJobHistory>(), clock);

        var registered = (await jobs.ListAsync(CancellationToken.None)).Single();
        registered.LastStartedAtUtc.ShouldBeNull();
        registered.IsOverdue.ShouldBeFalse();

        clock.UtcNow += interval * 2 + TimeSpan.FromSeconds(1);
        (await jobs.ListAsync(CancellationToken.None)).Single().IsOverdue.ShouldBeTrue();

        await registry.RunAsync("test.readiness", CancellationToken.None);
        (await jobs.ListAsync(CancellationToken.None)).Single().IsOverdue.ShouldBeFalse();
    }

    [Fact]
    public async Task Administrators_see_the_checks_and_the_background_jobs()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);

        var status = await Scenario.GetJsonAsync(admin, "/api/admin/system");
        using var anonymous = await Scenario.ClientAsync(factory);
        var session = await Scenario.GetJsonAsync(anonymous, "/api/auth/session");
        var buildVersion = session.GetProperty("buildVersion").GetString();
        buildVersion.ShouldNotBeNullOrWhiteSpace();
        buildVersion.Split('+')[0].ShouldBe(status.GetProperty("version").GetString());


        status.GetProperty("databaseProvider").GetString().ShouldNotBeNullOrEmpty();
        status.GetProperty("checks").EnumerateArray().Select(check => check.GetProperty("name").GetString()).ShouldContain("database-identity");
        status.GetProperty("jobs").EnumerateArray().Select(job => job.GetProperty("name").GetString())
            .ShouldBe(
                ["access.expiry", "access.reviews", "audit.retention", "identity.session_retention", "notifications.digest", "notifications.retention", "privacy.account_deletion"],
                ignoreOrder: true);
        status.GetProperty("outbox").GetProperty("failed").GetInt32().ShouldBeGreaterThanOrEqualTo(0);

        var user = await factory.CreateUserAsync(Scenario.UniqueEmail("not-admin"), Scenario.Password);
        using var client = await Scenario.SignedInAsync(factory, user);
        (await client.GetAsync("/api/admin/system")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("", "http://127.0.0.1:1", true)]
    [InlineData("http://127.0.0.1:1", "", true)]
    [InlineData("not-an-endpoint", "http://127.0.0.1:1", false)]
    [InlineData("", "", false)]
    public async Task System_status_reports_whether_the_otlp_configuration_started_telemetry(
        string endpoint, string fallback, bool enabled)
    {
        await using var host = factory.WithWebHostBuilder(builder => builder
            .UseSetting("Observability:OtlpEndpoint", endpoint)
            .UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", fallback)
            .UseSetting("Observability:Protocol", "http")
            .UseSetting("Observability:ExportLogs", "false"));
        using var admin = (await Scenario.AdminAsync(factory, host)).Client;

        (host.Services.GetService<TracerProvider>() is not null).ShouldBe(enabled);
        var status = await Scenario.GetJsonAsync(admin, "/api/admin/system");
        status.GetProperty("features").GetProperty("telemetry").GetBoolean().ShouldBe(enabled);
    }

    [Fact]
    public async Task An_on_demand_job_run_remains_visible_in_a_new_host()
    {
        var (admin, user) = await Scenario.AdminAsync(factory);
        using var administrator = admin;

        using (var run = await admin.PostAsync("/api/admin/system/jobs/audit.retention/run"))
        {
            var result = await Scenario.JsonAsync(run, HttpStatusCode.OK);
            result.GetProperty("succeeded").GetBoolean().ShouldBeTrue();
        }

        await using var restarted = factory.WithWebHostBuilder(_ => { });
        using var nextAdmin = await Scenario.SignedInAsync(restarted, user);
        var job = (await Scenario.GetJsonAsync(nextAdmin, "/api/admin/system")).GetProperty("jobs").EnumerateArray()
            .Single(entry => entry.GetProperty("name").GetString() == "audit.retention");
        job.GetProperty("runs").GetInt32().ShouldBeGreaterThanOrEqualTo(1);
        job.GetProperty("lastSucceeded").GetBoolean().ShouldBeTrue();

        using var unknown = await admin.PostAsync("/api/admin/system/jobs/no.such.job/run");
        await Scenario.ExpectErrorAsync(unknown, HttpStatusCode.NotFound, "system.job_not_found");
    }

    [Fact]
    public async Task Scheduled_reviews_and_expiry_reminders_run_once_and_record_their_history()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);
        using var administrator = admin;
        var owner = await factory.CreateUserAsync(Scenario.UniqueEmail("review-owner"), Scenario.Password);
        var grantee = await factory.CreateUserAsync(Scenario.UniqueEmail("expiry-recipient"), Scenario.Password);
        var owners = await Scenario.CreateGroupAsync(admin, owner.Id);
        await Scenario.GrantPageAsync(admin, PortalPages.AccessReviews, owners);
        var (application, _, _) = await Scenario.CreateApplicationAsync(admin);
        using var grant = await admin.PutAsync($"/api/admin/access/applications/{application}/users/{grantee.Id}",
            new { expiresAtUtc = DateTimeOffset.UtcNow.AddDays(3) });
        grant.StatusCode.ShouldBe(HttpStatusCode.NoContent, await grant.Content.ReadAsStringAsync());

        using var schedule = await admin.PutAsync($"/api/admin/access-reviews/schedules/{application}",
            new { ownerGroupId = owners, intervalDays = 30, dueDays = 1, nextRunAtUtc = DateTimeOffset.UtcNow.AddHours(-1) });
        schedule.StatusCode.ShouldBe(HttpStatusCode.OK, await schedule.Content.ReadAsStringAsync());

        foreach (var name in new[] { "access.reviews", "access.expiry", "access.reviews", "access.expiry" })
        {
            using var run = await admin.PostAsync($"/api/admin/system/jobs/{name}/run");
            (await Scenario.JsonAsync(run, HttpStatusCode.OK)).GetProperty("succeeded").GetBoolean().ShouldBeTrue();
        }

        var reviews = await Scenario.GetJsonAsync(admin, "/api/admin/access-reviews");
        var review = reviews.EnumerateArray().Single(row => row.GetProperty("applicationId").GetGuid() == application);
        review.GetProperty("isOverdue").GetBoolean().ShouldBeFalse();
        var schedules = await Scenario.GetJsonAsync(admin, "/api/admin/access-reviews/schedules");
        schedules.EnumerateArray().Single(row => row.GetProperty("applicationId").GetGuid() == application)
            .GetProperty("nextRunAtUtc").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddDays(29));

        using var reviewer = await Scenario.SignedInAsync(factory, owner);
        var reviewNotices = await Scenario.NotificationTypesAsync(reviewer);
        reviewNotices.Count(type => type == AccessNotificationTypes.ReviewStarted).ShouldBe(1);
        reviewNotices.Count(type => type == AccessNotificationTypes.ReviewDue).ShouldBe(1);
        using var recipient = await Scenario.SignedInAsync(factory, grantee);
        (await Scenario.NotificationTypesAsync(recipient)).Count(type => type == AccessNotificationTypes.GrantExpiring).ShouldBe(1);

        var status = await Scenario.GetJsonAsync(admin, "/api/admin/system");
        var runs = status.GetProperty("recentJobRuns").EnumerateArray().Where(run =>
            run.GetProperty("name").GetString() == "access.reviews" && run.GetProperty("succeeded").GetBoolean());
        runs.Count().ShouldBeGreaterThanOrEqualTo(2);
    }

    private sealed class JobClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; }
    }
}
