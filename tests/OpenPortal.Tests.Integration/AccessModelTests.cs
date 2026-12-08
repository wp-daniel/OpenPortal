using System.Data.Common;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenPortal.Access.Domain.Grants;
using OpenPortal.Access.Infrastructure.Persistence;
using OpenPortal.SharedKernel.Jobs;
using OpenPortal.SharedKernel.Time;

namespace OpenPortal.Tests.Integration;

/// <summary>
/// The richer access model: groups inside groups, access with an end date, access reviews (recertification) and
/// organizations whose own administrators manage their members.
/// </summary>
public sealed class AccessModelTests : IClassFixture<OpenPortalFactory>
{
    private readonly OpenPortalFactory _factory;

    public AccessModelTests(OpenPortalFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Members_of_a_subgroup_get_what_the_parent_group_is_given()
    {
        var (admin, _) = await Scenario.AdminAsync(_factory);
        var user = await _factory.CreateUserAsync(Scenario.UniqueEmail("nested"), Scenario.Password);
        var (applicationId, clientId, _) = await Scenario.CreateApplicationAsync(admin);

        var parent = await Scenario.CreateGroupAsync(admin);
        var child = await Scenario.CreateGroupAsync(admin, user.Id);

        using (var granted = await admin.PutAsync($"/api/admin/access/applications/{applicationId}/groups/{parent}", new { }))
        {
            granted.IsSuccessStatusCode.ShouldBeTrue();
        }

        (await LaunchpadAsync(user)).ShouldNotContain(clientId);

        using (var nested = await admin.PutAsync($"/api/admin/groups/{parent}/subgroups/{child}", new { }))
        {
            var detail = await Scenario.JsonAsync(nested, HttpStatusCode.OK);
            detail.GetProperty("subgroups").EnumerateArray().Select(group => group.GetProperty("id").GetGuid()).ShouldContain(child);
        }

        (await LaunchpadAsync(user)).ShouldContain(clientId);

        using (var signedIn = await Scenario.SignedInAsync(_factory, user))
        {
            var effective = (await Scenario.GetJsonAsync(signedIn, "/api/account/applications/access")).GetProperty("applications")
                .EnumerateArray().Single(entry => entry.GetProperty("applicationId").GetGuid() == applicationId);
            effective.GetProperty("outcome").GetString().ShouldBe("granted");
            effective.GetProperty("sources").EnumerateArray().Single().GetProperty("groupPath").EnumerateArray()
                .Select(group => group.GetProperty("id").GetGuid()).ShouldBe([child, parent]);
        }

        // A cycle is refused.
        using (var cycle = await admin.PutAsync($"/api/admin/groups/{child}/subgroups/{parent}", new { }))
        {
            await Scenario.ExpectErrorAsync(cycle, HttpStatusCode.BadRequest, "access.group_nesting_cycle");
        }

        using (var removed = await admin.DeleteAsync($"/api/admin/groups/{parent}/subgroups/{child}"))
        {
            removed.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await LaunchpadAsync(user)).ShouldNotContain(clientId);
    }

    [Fact]
    public async Task Temporary_access_ends_by_itself()
    {
        var (admin, _) = await Scenario.AdminAsync(_factory);
        var user = await _factory.CreateUserAsync(Scenario.UniqueEmail("temporary"), Scenario.Password);
        var (applicationId, clientId, _) = await Scenario.CreateApplicationAsync(admin);

        using (var past = await admin.PutAsync($"/api/admin/access/applications/{applicationId}/users/{user.Id}", new { expiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1) }))
        {
            await Scenario.ExpectErrorAsync(past, HttpStatusCode.BadRequest, "access.expiry_in_past");
        }

        using (var granted = await admin.PutAsync($"/api/admin/access/applications/{applicationId}/users/{user.Id}", new { expiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(2) }))
        {
            granted.IsSuccessStatusCode.ShouldBeTrue(await granted.Content.ReadAsStringAsync());
        }

        (await LaunchpadAsync(user)).ShouldContain(clientId);

        await Task.Delay(TimeSpan.FromSeconds(2.5));

        // Expired: it grants nothing any more, even before the sweep removes it.
        (await LaunchpadAsync(user)).ShouldNotContain(clientId);
    }

    [Fact]
    public async Task Dates_with_offsets_are_saved_as_utc_for_access_expiries_and_review_deadlines()
    {
        var (admin, _) = await Scenario.AdminAsync(_factory);
        var user = await _factory.CreateUserAsync(Scenario.UniqueEmail("offset-expiry"), Scenario.Password);
        var groupId = await Scenario.CreateGroupAsync(admin);
        var (applicationId, _, _) = await Scenario.CreateApplicationAsync(admin);
        var expiry = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1), TimeSpan.Zero);
        var expiresAtUtc = expiry.ToOffset(TimeSpan.FromMinutes(330));
        var dueAtUtc = expiry.AddDays(1).ToOffset(TimeSpan.FromMinutes(-210));

        using var member = await admin.PutAsync($"/api/admin/groups/{groupId}/members/{user.Id}", new { expiresAtUtc });
        member.StatusCode.ShouldBe(HttpStatusCode.OK, await member.Content.ReadAsStringAsync());

        foreach (var target in new[] { $"users/{user.Id}", $"groups/{groupId}" })
        {
            using var grant = await admin.PutAsync($"/api/admin/access/applications/{applicationId}/{target}", new { expiresAtUtc });
            grant.StatusCode.ShouldBe(HttpStatusCode.NoContent, await grant.Content.ReadAsStringAsync());
        }

        using var started = await admin.PostAsync("/api/admin/access-reviews", new { applicationId, name = "Offset review", dueAtUtc });
        var review = await Scenario.JsonAsync(started, HttpStatusCode.OK);
        var deadline = review.GetProperty("review").GetProperty("dueAtUtc").GetDateTimeOffset();
        deadline.EqualsExact(dueAtUtc.ToUniversalTime()).ShouldBeTrue();

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();
        var membership = await db.GroupMembers.SingleAsync(entry => entry.UserId == user.Id && entry.GroupId == groupId);
        var userGrant = await db.UserGrants.SingleAsync(entry => entry.UserId == user.Id && entry.ApplicationId == applicationId);
        var groupGrant = await db.GroupGrants.SingleAsync(entry => entry.GroupId == groupId && entry.ApplicationId == applicationId);
        foreach (var saved in new[] { membership.ExpiresAtUtc, userGrant.ExpiresAtUtc, groupGrant.ExpiresAtUtc })
        {
            saved.ShouldNotBeNull();
            saved.Value.EqualsExact(expiry).ShouldBeTrue();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_expiry_sweep_preserves_a_group_access_renewal_made_after_selection(bool groupGrant)
    {
        await using var isolated = new OpenPortalFactory();
        var (admin, _) = await Scenario.AdminAsync(isolated);
        using var administrator = admin;
        var user = await isolated.CreateUserAsync(Scenario.UniqueEmail("renewed-expiry"), Scenario.Password);
        var group = await Scenario.CreateGroupAsync(admin);
        var (application, _, _) = await Scenario.CreateApplicationAsync(admin);
        var path = groupGrant ? $"/api/admin/access/applications/{application}/groups/{group}" : $"/api/admin/groups/{group}/members/{user.Id}";
        var expiry = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1), TimeSpan.Zero);
        var extended = expiry.AddDays(2);
        using (var created = await admin.PutAsync(path, new { expiresAtUtc = expiry }))
        {
            created.IsSuccessStatusCode.ShouldBeTrue(await created.Content.ReadAsStringAsync());
        }

        var pause = new PauseExpirySweep(groupGrant ? "Applications" : "Groups");
        await using var worker = isolated.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IClock>(new ExpiryClock(expiry.AddDays(1))));
            services.ConfigureDbContext<AccessDbContext>(options => options.AddInterceptors(pause));
        }));

        var jobs = worker.Services.GetRequiredService<IJobRegistry>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        pause.Arm();
        var sweep = jobs.RunAsync("access.expiry", timeout.Token);
        try
        {
            await pause.Selected.Task.WaitAsync(timeout.Token);
            using var renewed = await admin.PutAsync(path, new { expiresAtUtc = extended });
            renewed.IsSuccessStatusCode.ShouldBeTrue(await renewed.Content.ReadAsStringAsync());
        }
        finally
        {
            pause.Resume.TrySetResult();
            await sweep;
        }

        (await sweep).ShouldBe(0);
        await using var scope = isolated.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();
        var savedExpiry = groupGrant
            ? (await db.GroupGrants.SingleAsync(grant => grant.GroupId == group && grant.ApplicationId == application)).ExpiresAtUtc
            : (await db.GroupMembers.SingleAsync(member => member.GroupId == group && member.UserId == user.Id)).ExpiresAtUtc;
        savedExpiry.ShouldBe(extended);
    }

    private sealed class ExpiryClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }

    private sealed class PauseExpirySweep(string relatedTable) : DbCommandInterceptor
    {
        private int _armed;

        public TaskCompletionSource Selected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Arm() => Volatile.Write(ref _armed, 1);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains($"FROM \"{relatedTable}\" AS", StringComparison.Ordinal) && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                Selected.SetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }

    [Fact]
    public async Task A_completed_review_removes_what_reviewers_revoked()
    {
        var (admin, _) = await Scenario.AdminAsync(_factory);
        var kept = await _factory.CreateUserAsync(Scenario.UniqueEmail("kept"), Scenario.Password);
        var dropped = await _factory.CreateUserAsync(Scenario.UniqueEmail("dropped"), Scenario.Password);
        var (applicationId, clientId, _) = await Scenario.CreateApplicationAsync(admin);

        foreach (var user in new[] { kept, dropped })
        {
            using var granted = await admin.PutAsync($"/api/admin/access/applications/{applicationId}/users/{user.Id}", new { });
            granted.IsSuccessStatusCode.ShouldBeTrue();
        }

        JsonElement review;
        using (var started = await admin.PostAsync("/api/admin/access-reviews", new { applicationId, name = "Q4 review" }))
        {
            review = await Scenario.JsonAsync(started, HttpStatusCode.OK);
        }

        var reviewId = review.GetProperty("review").GetProperty("id").GetGuid();
        var items = review.GetProperty("items").EnumerateArray().ToList();
        items.Count.ShouldBe(2);

        foreach (var item in items)
        {
            var decision = item.GetProperty("subjectId").GetGuid() == dropped.Id ? "revoke" : "keep";
            using var decided = await admin.PutAsync($"/api/admin/access-reviews/{reviewId}/items/{item.GetProperty("id").GetGuid()}", new { decision });
            decided.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using (var completed = await admin.PostAsync($"/api/admin/access-reviews/{reviewId}/complete"))
        {
            (await Scenario.JsonAsync(completed, HttpStatusCode.OK)).GetProperty("review").GetProperty("status").GetString().ShouldBe("completed");
        }

        (await LaunchpadAsync(kept)).ShouldContain(clientId);
        (await LaunchpadAsync(dropped)).ShouldNotContain(clientId);

        using var again = await admin.PostAsync($"/api/admin/access-reviews/{reviewId}/complete");
        await Scenario.ExpectErrorAsync(again, HttpStatusCode.Conflict, "access.review_not_open");
    }

    [Fact]
    public async Task A_failed_revocation_keeps_the_review_open_and_the_grant_intact()
    {
        var (admin, administrator) = await Scenario.AdminAsync(_factory);
        using var normal = admin;
        var user = await _factory.CreateUserAsync(Scenario.UniqueEmail("review-rollback"), Scenario.Password);
        var (applicationId, clientId, _) = await Scenario.CreateApplicationAsync(admin);
        using (var grant = await admin.PutAsync($"/api/admin/access/applications/{applicationId}/users/{user.Id}", new { }))
        {
            grant.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using var started = await admin.PostAsync("/api/admin/access-reviews", new { applicationId, revokeUndecided = true });
        var reviewId = (await Scenario.JsonAsync(started, HttpStatusCode.OK)).GetProperty("review").GetProperty("id").GetGuid();
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<AccessDbContext>(options => options.AddInterceptors(new RejectGrantDeletion(applicationId)))));
        using (var faulty = await Scenario.SignedInAsync(host, administrator))
        using (var failed = await faulty.PostAsync($"/api/admin/access-reviews/{reviewId}/complete"))
        {
            await Scenario.ExpectErrorAsync(failed, HttpStatusCode.Conflict, "access.review_concurrent_change");
        }

        var review = await Scenario.GetJsonAsync(admin, $"/api/admin/access-reviews/{reviewId}");
        review.GetProperty("review").GetProperty("status").GetString().ShouldBe("open");
        (await LaunchpadAsync(user)).ShouldContain(clientId);

        using var completed = await admin.PostAsync($"/api/admin/access-reviews/{reviewId}/complete");
        completed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await LaunchpadAsync(user)).ShouldNotContain(clientId);
    }

    private sealed class RejectGrantDeletion(Guid applicationId) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<ApplicationUserGrant>()
                .Any(entry => entry.State == EntityState.Deleted && entry.Entity.ApplicationId == applicationId))
            {
                throw new DbUpdateConcurrencyException("Simulated grant removal conflict.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task An_organization_administrator_manages_its_members_but_not_other_organizations()
    {
        var (admin, _) = await Scenario.AdminAsync(_factory);
        var owner = await _factory.CreateUserAsync(Scenario.UniqueEmail("owner"), Scenario.Password);
        var newcomer = await _factory.CreateUserAsync(Scenario.UniqueEmail("newcomer"), Scenario.Password);

        var mine = await CreateOrganizationAsync(admin);
        var other = await CreateOrganizationAsync(admin);

        using (var made = await admin.PutAsync($"/api/admin/organizations/{mine}/members/{owner.Id}", new { role = "admin" }))
        {
            made.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using var client = await Scenario.SignedInAsync(_factory, owner);

        using (var added = await client.PostAsync($"/api/account/organizations/{mine}/members", new { email = newcomer.Email, role = "member" }))
        {
            var detail = await Scenario.JsonAsync(added, HttpStatusCode.OK);
            detail.GetRawText().ShouldContain(newcomer.Id.ToString());
        }

        // The only administrator cannot step down or leave.
        using (var demoted = await client.PutAsync($"/api/account/organizations/{mine}/members/{owner.Id}", new { role = "member" }))
        {
            await Scenario.ExpectErrorAsync(demoted, HttpStatusCode.Conflict, "access.organization_last_admin");
        }

        using (var foreign = await client.GetAsync($"/api/account/organizations/{other}"))
        {
            await Scenario.ExpectErrorAsync(foreign, HttpStatusCode.Forbidden, "access.organization_manage_forbidden");
        }

        // A plain member does not manage it either.
        using var member = await Scenario.SignedInAsync(_factory, newcomer);
        using var refused = await member.GetAsync($"/api/account/organizations/{mine}");
        await Scenario.ExpectErrorAsync(refused, HttpStatusCode.Forbidden, "access.organization_manage_forbidden");
    }

    private async Task<Guid> CreateOrganizationAsync(ApiClient admin)
    {
        var slug = $"org-{Guid.NewGuid():N}"[..16];
        using var created = await admin.PostAsync("/api/admin/organizations", new { name = slug, slug });
        var text = await created.Content.ReadAsStringAsync();
        created.IsSuccessStatusCode.ShouldBeTrue(text);

        return JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
    }

    private async Task<IReadOnlyList<string?>> LaunchpadAsync(TestUser user)
    {
        using var client = await Scenario.SignedInAsync(_factory, user);
        var launchpad = await Scenario.GetJsonAsync(client, "/api/account/applications");

        return launchpad.EnumerateArray().Select(item => item.GetProperty("clientId").GetString()).ToList();
    }
}
