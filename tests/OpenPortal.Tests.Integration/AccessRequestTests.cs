using System.Net;
using System.Text.Json;
using OpenPortal.Access.Application.Notifications;
using OpenPortal.Web.Authorization;

namespace OpenPortal.Tests.Integration;

/// <summary>
/// A user who cannot open an application asks for it; a reviewer approves (which grants it, with roles) or rejects
/// it, and both sides are told.
/// </summary>
public sealed class AccessRequestTests(OpenPortalFactory factory) : IClassFixture<OpenPortalFactory>
{
    [Fact]
    public async Task Only_applications_that_accept_requests_can_be_asked_for()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);
        var (applicationId, _, _) = await Scenario.CreateApplicationAsync(admin);
        var user = await factory.CreateUserAsync(Scenario.UniqueEmail("asker"), Scenario.Password);
        using var client = await Scenario.SignedInAsync(factory, user);

        (await Scenario.GetJsonAsync(client, "/api/account/access-requests/catalog"))
            .EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ShouldNotContain(applicationId);

        using var refused = await client.PostAsync("/api/account/access-requests", new { applicationId });
        await Scenario.ExpectErrorAsync(refused, HttpStatusCode.Conflict, "access.requests_not_accepted");

        using var missing = await client.PostAsync("/api/account/access-requests", new { applicationId = Guid.NewGuid() });
        await Scenario.ExpectErrorAsync(missing, HttpStatusCode.NotFound, "access.application_not_found");
    }

    [Fact]
    public async Task An_approved_request_grants_the_application_with_roles_and_tells_the_requester()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);
        var (applicationId, clientId, _) = await Scenario.CreateApplicationAsync(admin, new
        {
            allowAccessRequests = true,
            roles = new[] { new { key = "sales", displayName = "Sales" } },
        });

        var user = await factory.CreateUserAsync(Scenario.UniqueEmail("asker"), Scenario.Password);
        using var client = await Scenario.SignedInAsync(factory, user);

        var catalog = await Scenario.GetJsonAsync(client, "/api/account/access-requests/catalog");
        var entry = catalog.EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == applicationId);
        entry.GetProperty("clientId").GetString().ShouldBe(clientId);
        entry.GetProperty("latestRequest").ValueKind.ShouldBe(JsonValueKind.Null);

        using (var submitted = await client.PostAsync("/api/account/access-requests", new { applicationId, reason = "I sell things" }))
        {
            var request = await Scenario.JsonAsync(submitted, HttpStatusCode.Created);
            request.GetProperty("status").GetString().ShouldBe("pending");
            request.GetProperty("reason").GetString().ShouldBe("I sell things");
        }

        using (var twice = await client.PostAsync("/api/account/access-requests", new { applicationId }))
        {
            await Scenario.ExpectErrorAsync(twice, HttpStatusCode.Conflict, "access.request_already_pending");
        }

        // The reviewers are told; the requester is not told about their own request.
        (await Scenario.NotificationTypesAsync(admin)).ShouldContain(AccessNotificationTypes.RequestSubmitted);
        (await Scenario.NotificationTypesAsync(client)).ShouldNotContain(AccessNotificationTypes.RequestSubmitted);

        var pending = await Scenario.GetJsonAsync(admin, $"/api/admin/access-requests?status=pending&applicationId={applicationId}");
        pending.GetProperty("pendingCount").GetInt32().ShouldBeGreaterThanOrEqualTo(1);
        var item = pending.GetProperty("items").EnumerateArray().Single();
        item.GetProperty("user").GetProperty("id").GetGuid().ShouldBe(user.Id);
        item.GetProperty("hasAccess").GetBoolean().ShouldBeFalse();
        item.GetProperty("applicationRoles").EnumerateArray().Single().GetProperty("key").GetString().ShouldBe("sales");
        var requestId = item.GetProperty("id").GetGuid();

        using (var unknownRole = await admin.PostAsync($"/api/admin/access-requests/{requestId}/approve", new { roles = new[] { "root" } }))
        {
            await Scenario.ExpectErrorAsync(unknownRole, HttpStatusCode.BadRequest, "access.role_not_found");
        }

        using (var approved = await admin.PostAsync($"/api/admin/access-requests/{requestId}/approve", new { roles = new[] { "sales" }, note = "Welcome" }))
        {
            var decided = await Scenario.JsonAsync(approved, HttpStatusCode.OK);
            decided.GetProperty("status").GetString().ShouldBe("approved");
            decided.GetProperty("roles").EnumerateArray().Select(role => role.GetString()).ShouldBe(["sales"]);
            decided.GetProperty("decisionNote").GetString().ShouldBe("Welcome");
        }

        using (var again = await admin.PostAsync($"/api/admin/access-requests/{requestId}/reject", new { }))
        {
            await Scenario.ExpectErrorAsync(again, HttpStatusCode.Conflict, "access.request_not_pending");
        }

        (await Scenario.GetJsonAsync(client, "/api/account/applications"))
            .EnumerateArray().Select(app => app.GetProperty("id").GetGuid()).ShouldContain(applicationId);

        // Approval is its own notice; the plain "granted" one is not sent on top of it.
        var types = await Scenario.NotificationTypesAsync(client);
        types.ShouldContain(AccessNotificationTypes.RequestApproved);
        types.ShouldNotContain(AccessNotificationTypes.ApplicationGranted);

        var access = await Scenario.GetJsonAsync(admin, $"/api/admin/access/users/{user.Id}");
        access.GetProperty("applications").EnumerateArray().Single().GetProperty("roles")
            .EnumerateArray().Select(role => role.GetString()).ShouldBe(["sales"]);

        // Once granted, the application leaves the catalog and cannot be asked for again.
        (await Scenario.GetJsonAsync(client, "/api/account/access-requests/catalog"))
            .EnumerateArray().Select(app => app.GetProperty("id").GetGuid()).ShouldNotContain(applicationId);

        using var granted = await client.PostAsync("/api/account/access-requests", new { applicationId });
        await Scenario.ExpectErrorAsync(granted, HttpStatusCode.Conflict, "access.already_has_access");
    }

    [Fact]
    public async Task A_rejected_request_explains_why_and_can_be_asked_again_while_a_withdrawn_one_closes()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);
        var (applicationId, _, _) = await Scenario.CreateApplicationAsync(admin, new { allowAccessRequests = true });
        var user = await factory.CreateUserAsync(Scenario.UniqueEmail("asker"), Scenario.Password);
        using var client = await Scenario.SignedInAsync(factory, user);

        var first = await SubmitAsync(client, applicationId);

        using (var rejected = await admin.PostAsync($"/api/admin/access-requests/{first}/reject", new { note = "Not for your team" }))
        {
            (await Scenario.JsonAsync(rejected, HttpStatusCode.OK)).GetProperty("status").GetString().ShouldBe("rejected");
        }

        var notification = (await Scenario.GetJsonAsync(client, "/api/notifications")).GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("type").GetString() == AccessNotificationTypes.RequestRejected);
        notification.GetProperty("parameters").GetProperty("note").GetString().ShouldBe("Not for your team");

        var latest = (await Scenario.GetJsonAsync(client, "/api/account/access-requests/catalog"))
            .EnumerateArray().Single(app => app.GetProperty("id").GetGuid() == applicationId)
            .GetProperty("latestRequest");
        latest.GetProperty("status").GetString().ShouldBe("rejected");
        latest.GetProperty("decisionNote").GetString().ShouldBe("Not for your team");

        var second = await SubmitAsync(client, applicationId);

        using (var cancelled = await client.DeleteAsync($"/api/account/access-requests/{second}"))
        {
            cancelled.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using (var twice = await client.DeleteAsync($"/api/account/access-requests/{second}"))
        {
            await Scenario.ExpectErrorAsync(twice, HttpStatusCode.Conflict, "access.request_not_pending");
        }

        (await Scenario.GetJsonAsync(client, "/api/account/access-requests"))
            .EnumerateArray().Select(request => request.GetProperty("status").GetString())
            .ShouldBe(["cancelled", "rejected"]);

        // Someone else's request does not exist, as far as anybody else can tell.
        var stranger = await factory.CreateUserAsync(Scenario.UniqueEmail("stranger"), Scenario.Password);
        using var other = await Scenario.SignedInAsync(factory, stranger);
        var third = await SubmitAsync(client, applicationId);

        using var foreign = await other.DeleteAsync($"/api/account/access-requests/{third}");
        await Scenario.ExpectErrorAsync(foreign, HttpStatusCode.NotFound, "access.request_not_found");
    }

    [Fact]
    public async Task Reviewing_needs_the_access_requests_page()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);
        var (applicationId, _, _) = await Scenario.CreateApplicationAsync(admin, new { allowAccessRequests = true });
        var asker = await factory.CreateUserAsync(Scenario.UniqueEmail("asker"), Scenario.Password);
        var reviewer = await factory.CreateUserAsync(Scenario.UniqueEmail("reviewer"), Scenario.Password);

        using var askerClient = await Scenario.SignedInAsync(factory, asker);
        var requestId = await SubmitAsync(askerClient, applicationId);

        using var reviewerClient = await Scenario.SignedInAsync(factory, reviewer);

        using (var before = await reviewerClient.GetAsync("/api/admin/access-requests"))
        {
            before.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        await Scenario.GrantPageAsync(admin, PortalPages.AccessRequests, await Scenario.CreateGroupAsync(admin, reviewer.Id));

        // Holders of the page are reviewers: later requests reach them too.
        var other = await factory.CreateUserAsync(Scenario.UniqueEmail("asker2"), Scenario.Password);
        using var otherClient = await Scenario.SignedInAsync(factory, other);
        await SubmitAsync(otherClient, applicationId);
        (await Scenario.NotificationTypesAsync(reviewerClient)).ShouldContain(AccessNotificationTypes.RequestSubmitted);

        using var approved = await reviewerClient.PostAsync($"/api/admin/access-requests/{requestId}/approve", new { });
        var decided = await Scenario.JsonAsync(approved, HttpStatusCode.OK);
        decided.GetProperty("decidedBy").GetProperty("id").GetGuid().ShouldBe(reviewer.Id);
    }

    [Fact]
    public async Task Assigned_reviewers_see_and_decide_their_applications_with_an_optional_expiry()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);
        using var administrator = admin;
        var reviewer = await factory.CreateUserAsync(Scenario.UniqueEmail("scoped-reviewer"), Scenario.Password);
        var outsider = await factory.CreateUserAsync(Scenario.UniqueEmail("other-reviewer"), Scenario.Password);
        var requester = await factory.CreateUserAsync(Scenario.UniqueEmail("requester"), Scenario.Password);
        var approvers = await Scenario.CreateGroupAsync(admin);
        var child = await Scenario.CreateGroupAsync(admin, reviewer.Id);
        using (var nested = await admin.PutAsync($"/api/admin/groups/{approvers}/subgroups/{child}", new { }))
        {
            nested.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var otherGroup = await Scenario.CreateGroupAsync(admin, outsider.Id);
        await Scenario.GrantPageAsync(admin, PortalPages.AccessRequests, approvers);
        await Scenario.GrantPageAsync(admin, PortalPages.AccessRequests, otherGroup);
        await Scenario.GrantPageAsync(admin, PortalPages.Applications, otherGroup);
        var (app, _, _) = await Scenario.CreateApplicationAsync(admin, new
        {
            allowAccessRequests = true,
            accessRequestApprovers = new { groupId = approvers },
            roles = new[] { new { key = "reader", displayName = "Reader" } },
        });

        using var applicant = await Scenario.SignedInAsync(factory, requester);
        using var assigned = await Scenario.SignedInAsync(factory, reviewer);
        using var unassigned = await Scenario.SignedInAsync(factory, outsider);
        var queue = $"/api/admin/access-requests?applicationId={app}";
        var before = (await Scenario.GetJsonAsync(unassigned, queue)).GetProperty("pendingCount").GetInt32();
        var requestId = await SubmitAsync(applicant, app);

        var assignedQueue = await Scenario.GetJsonAsync(assigned, queue);
        assignedQueue.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(requestId);
        assignedQueue.GetProperty("pendingCount").GetInt32().ShouldBe(before + 1);
        var otherQueue = await Scenario.GetJsonAsync(unassigned, queue);
        otherQueue.GetProperty("items").GetArrayLength().ShouldBe(0);
        otherQueue.GetProperty("pendingCount").GetInt32().ShouldBe(before);
        (await Scenario.NotificationTypesAsync(assigned)).ShouldContain(AccessNotificationTypes.RequestSubmitted);
        (await Scenario.NotificationTypesAsync(unassigned)).ShouldNotContain(AccessNotificationTypes.RequestSubmitted);

        using (var hidden = await unassigned.PostAsync($"/api/admin/access-requests/{requestId}/approve", new { }))
        {
            await Scenario.ExpectErrorAsync(hidden, HttpStatusCode.NotFound, "access.request_not_found");
        }

        using (var moved = await unassigned.PutAsync($"/api/admin/applications/{app}", new
        {
            displayName = "Updated application",
            baseUrl = "https://crm.example.com",
            redirectUris = new[] { Scenario.RedirectUri },
            accessRequestApprovers = new { groupId = otherGroup },
        }))
        {
            await Scenario.ExpectErrorAsync(moved, HttpStatusCode.Forbidden, "access.administration_forbidden");
        }

        using (var deleted = await admin.DeleteAsync($"/api/admin/groups/{approvers}"))
        {
            await Scenario.ExpectErrorAsync(deleted, HttpStatusCode.Conflict, "access.approver_group_in_use");
        }

        using (var past = await assigned.PostAsync($"/api/admin/access-requests/{requestId}/approve", new { expiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1) }))
        {
            await Scenario.ExpectErrorAsync(past, HttpStatusCode.BadRequest, "access.expiry_in_past");
        }

        var end = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds());
        using (var approved = await assigned.PostAsync($"/api/admin/access-requests/{requestId}/approve", new
        {
            roles = new[] { "reader" },
            note = "Approved for one day",
            expiresAtUtc = end,
        }))
        {
            var decision = await Scenario.JsonAsync(approved, HttpStatusCode.OK);
            decision.GetProperty("grantedUntilUtc").GetDateTimeOffset().ShouldBe(end);
        }

        var own = (await Scenario.GetJsonAsync(applicant, "/api/account/applications/access")).GetProperty("applications")
            .EnumerateArray().Single(item => item.GetProperty("applicationId").GetGuid() == app);
        own.GetProperty("outcome").GetString().ShouldBe("granted");
        own.GetProperty("sources").EnumerateArray().Single().GetProperty("expiresAtUtc").GetDateTimeOffset().ShouldBe(end);
        own.GetProperty("roles").EnumerateArray().Single().GetString().ShouldBe("reader");
        (await Scenario.GetJsonAsync(applicant, "/api/account/access-requests")).EnumerateArray().Single()
            .GetProperty("grantedUntilUtc").GetDateTimeOffset().ShouldBe(end);
    }

    [Fact]
    public async Task Request_search_filters_all_results_before_paging_and_preserves_reviewer_scope()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);
        using var administrator = admin;
        var reviewer = await factory.CreateUserAsync(Scenario.UniqueEmail("search-reviewer"), Scenario.Password);
        var requester = await factory.CreateUserAsync(Scenario.UniqueEmail("search-applicant"), Scenario.Password);
        var group = await Scenario.CreateGroupAsync(admin, reviewer.Id);
        var otherGroup = await Scenario.CreateGroupAsync(admin);
        await Scenario.GrantPageAsync(admin, PortalPages.AccessRequests, group);
        var (visible, _, _) = await Scenario.CreateApplicationAsync(admin, new
        {
            allowAccessRequests = true,
            accessRequestApprovers = new { groupId = group },
        });
        var (hidden, _, _) = await Scenario.CreateApplicationAsync(admin, new
        {
            allowAccessRequests = true,
            accessRequestApprovers = new { groupId = otherGroup },
        });

        using var applicant = await Scenario.SignedInAsync(factory, requester);
        using var assigned = await Scenario.SignedInAsync(factory, reviewer);
        var keyword = $"Quarterly reporting {Guid.NewGuid():N}";
        var match = await SubmitAsync(applicant, visible, keyword);
        await SubmitAsync(applicant, hidden, keyword);
        var other = await factory.CreateUserAsync(Scenario.UniqueEmail("search-unrelated"), Scenario.Password);
        using var unrelated = await Scenario.SignedInAsync(factory, other);
        await SubmitAsync(unrelated, visible);

        const string queue = "/api/admin/access-requests?pageSize=1&search=";
        var byReason = await Scenario.GetJsonAsync(assigned, queue + Uri.EscapeDataString(keyword.ToUpperInvariant()));
        byReason.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(match);
        byReason.GetProperty("totalCount").GetInt32().ShouldBe(1);
        var byEmail = await Scenario.GetJsonAsync(assigned, queue + Uri.EscapeDataString(requester.Email));
        byEmail.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(match);
        byEmail.GetProperty("totalCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Concurrent_approval_and_rejection_leave_one_decision_with_a_matching_grant()
    {
        var (admin, administrator) = await Scenario.AdminAsync(factory);
        using var first = admin;
        using var second = await Scenario.SignedInAsync(factory, administrator);
        var requester = await factory.CreateUserAsync(Scenario.UniqueEmail("contended-request"), Scenario.Password);
        using var applicant = await Scenario.SignedInAsync(factory, requester);
        var (applicationId, _, _) = await Scenario.CreateApplicationAsync(admin, new { allowAccessRequests = true });
        var requestId = await SubmitAsync(applicant, applicationId);
        var responses = await Task.WhenAll(
            first.PostAsync($"/api/admin/access-requests/{requestId}/approve", new { }),
            second.PostAsync($"/api/admin/access-requests/{requestId}/reject", new { }));
        using var approval = responses[0];
        using var rejection = responses[1];
        var approved = approval.StatusCode == HttpStatusCode.OK;
        await Scenario.ExpectErrorAsync(approved ? rejection : approval, HttpStatusCode.Conflict, "access.request_not_pending");
        (approved ? approval : rejection).StatusCode.ShouldBe(HttpStatusCode.OK);

        var access = (await Scenario.GetJsonAsync(applicant, "/api/account/applications/access")).GetProperty("applications");
        access.EnumerateArray().Any(item => item.GetProperty("applicationId").GetGuid() == applicationId).ShouldBe(approved);
    }

    [Fact]
    public async Task Home_shows_available_and_requestable_apps_and_explains_organization_requirements()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);
        using var administrator = admin;
        var user = await factory.CreateUserAsync(Scenario.UniqueEmail("catalog-user"), Scenario.Password);
        using var applicant = await Scenario.SignedInAsync(factory, user);
        var (available, _, _) = await Scenario.CreateApplicationAsync(admin);
        var (blocked, _, _) = await Scenario.CreateApplicationAsync(admin, new { organizations = "required", allowAccessRequests = true });
        var (requestable, _, _) = await Scenario.CreateApplicationAsync(admin, new { allowAccessRequests = true });
        var (hidden, _, _) = await Scenario.CreateApplicationAsync(admin);

        foreach (var application in new[] { available, blocked })
        {
            using var grant = await admin.PutAsync($"/api/admin/access/applications/{application}/users/{user.Id}", new { });
            grant.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var catalog = (await Scenario.GetJsonAsync(applicant, "/api/account/applications/catalog"))
            .EnumerateArray().ToDictionary(item => item.GetProperty("id").GetGuid());
        catalog.ContainsKey(hidden).ShouldBeFalse();
        catalog[available].GetProperty("baseUrl").GetString().ShouldBe("https://crm.example.com");
        catalog[blocked].GetProperty("baseUrl").ValueKind.ShouldBe(JsonValueKind.Null);
        catalog[blocked].GetProperty("outcome").GetString().ShouldBe("organization_required");
        catalog[blocked].GetProperty("canRequest").GetBoolean().ShouldBeFalse();
        catalog[requestable].GetProperty("canRequest").GetBoolean().ShouldBeTrue();
        catalog[requestable].GetProperty("baseUrl").ValueKind.ShouldBe(JsonValueKind.Null);

        var requestId = await SubmitAsync(applicant, requestable);
        var requested = await CatalogApplicationAsync(applicant, requestable);
        requested.GetProperty("latestRequest").GetProperty("id").GetGuid().ShouldBe(requestId);
        requested.GetProperty("latestRequest").GetProperty("status").GetString().ShouldBe("pending");
    }

    [Fact]
    public async Task A_temporary_personal_grant_can_be_renewed_once_with_a_later_date_and_the_same_roles()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);
        using var administrator = admin;
        var user = await factory.CreateUserAsync(Scenario.UniqueEmail("renewal-user"), Scenario.Password);
        using var applicant = await Scenario.SignedInAsync(factory, user);
        using var otherTab = await Scenario.SignedInAsync(factory, user);
        var (applicationId, _, _) = await Scenario.CreateApplicationAsync(admin, new
        {
            allowAccessRequests = true,
            roles = new[] { new { key = "reader", displayName = "Reader" }, new { key = "manager", displayName = "Manager" } },
        });
        var originalEnd = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds());
        using (var grant = await admin.PutAsync($"/api/admin/access/applications/{applicationId}/users/{user.Id}", new
        {
            roles = new[] { "reader" },
            expiresAtUtc = originalEnd,
        }))
        {
            grant.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var application = await CatalogApplicationAsync(applicant, applicationId);
        application.GetProperty("renewableUntilUtc").GetDateTimeOffset().ShouldBe(originalEnd);
        application.GetProperty("canRequest").GetBoolean().ShouldBeFalse();

        var renewal = new { applicationId, renewal = true };
        var submissions = await Task.WhenAll(
            applicant.PostAsync("/api/account/access-requests", renewal),
            otherTab.PostAsync("/api/account/access-requests", renewal));
        using var accepted = submissions.Single(response => response.StatusCode == HttpStatusCode.Created);
        using var duplicate = submissions.Single(response => response != accepted);
        await Scenario.ExpectErrorAsync(duplicate, HttpStatusCode.Conflict, "access.request_already_pending");
        var submitted = await Scenario.JsonAsync(accepted, HttpStatusCode.Created);
        var requestId = submitted.GetProperty("id").GetGuid();
        submitted.GetProperty("renewalOfExpiresAtUtc").GetDateTimeOffset().ShouldBe(originalEnd);
        var waiting = await CatalogApplicationAsync(applicant, applicationId);
        waiting.GetProperty("latestRequest").GetProperty("id").GetGuid().ShouldBe(requestId);
        waiting.GetProperty("baseUrl").GetString().ShouldBe("https://crm.example.com");

        var approvalUrl = $"/api/admin/access-requests/{requestId}/approve";
        using (var shortRenewal = await admin.PostAsync(approvalUrl, new { expiresAtUtc = originalEnd }))
        {
            await Scenario.ExpectErrorAsync(shortRenewal, HttpStatusCode.BadRequest, "access.renewal_expiry_invalid");
        }

        var newEnd = originalEnd.AddDays(3);
        using var approved = await admin.PostAsync(approvalUrl, new { expiresAtUtc = newEnd, roles = new[] { "manager" } });
        var decision = await Scenario.JsonAsync(approved, HttpStatusCode.OK);
        decision.GetProperty("grantedUntilUtc").GetDateTimeOffset().ShouldBe(newEnd);
        decision.GetProperty("roles").EnumerateArray().Single().GetString().ShouldBe("reader");

        var renewed = await CatalogApplicationAsync(applicant, applicationId);
        renewed.GetProperty("expiresAtUtc").GetDateTimeOffset().ShouldBe(newEnd);
        renewed.GetProperty("latestRequest").GetProperty("status").GetString().ShouldBe("approved");
    }

    [Fact]
    public async Task A_renewal_neither_extends_a_group_grant_nor_restores_a_revoked_personal_grant()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);
        using var administrator = admin;
        var user = await factory.CreateUserAsync(Scenario.UniqueEmail("renewal-revoked"), Scenario.Password);
        using var applicant = await Scenario.SignedInAsync(factory, user);
        var (applicationId, _, _) = await Scenario.CreateApplicationAsync(admin, new { allowAccessRequests = true });
        var group = await Scenario.CreateGroupAsync(admin, user.Id);
        var originalEnd = DateTimeOffset.UtcNow.AddDays(1);
        using (var groupGrant = await admin.PutAsync($"/api/admin/access/applications/{applicationId}/groups/{group}", new { expiresAtUtc = originalEnd }))
        {
            groupGrant.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var groupOnly = await CatalogApplicationAsync(applicant, applicationId);
        groupOnly.GetProperty("renewableUntilUtc").ValueKind.ShouldBe(JsonValueKind.Null);
        var renewal = new { applicationId, renewal = true };
        using (var refused = await applicant.PostAsync("/api/account/access-requests", renewal))
        {
            await Scenario.ExpectErrorAsync(refused, HttpStatusCode.Conflict, "access.renewal_unavailable");
        }

        var grantUrl = $"/api/admin/access/applications/{applicationId}/users/{user.Id}";
        using (var personal = await admin.PutAsync(grantUrl, new { expiresAtUtc = originalEnd }))
        {
            personal.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using var submitted = await applicant.PostAsync("/api/account/access-requests", renewal);
        var requestId = (await Scenario.JsonAsync(submitted, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        using (var revoked = await admin.DeleteAsync(grantUrl))
        {
            revoked.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using var approval = await admin.PostAsync($"/api/admin/access-requests/{requestId}/approve", new { expiresAtUtc = originalEnd.AddDays(1) });
        await Scenario.ExpectErrorAsync(approval, HttpStatusCode.Conflict, "access.renewal_unavailable");
        var after = await CatalogApplicationAsync(applicant, applicationId);
        after.GetProperty("renewableUntilUtc").ValueKind.ShouldBe(JsonValueKind.Null);
        after.GetProperty("latestRequest").GetProperty("status").GetString().ShouldBe("pending");
    }

    private static async Task<JsonElement> CatalogApplicationAsync(ApiClient client, Guid applicationId) =>
        (await Scenario.GetJsonAsync(client, "/api/account/applications/catalog"))
        .EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == applicationId);

    private static async Task<Guid> SubmitAsync(ApiClient client, Guid applicationId, string? reason = null)
    {
        using var submitted = await client.PostAsync("/api/account/access-requests", new { applicationId, reason });

        return (await Scenario.JsonAsync(submitted, HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }
}
