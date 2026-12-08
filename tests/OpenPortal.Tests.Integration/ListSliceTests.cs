using System.Net;

namespace OpenPortal.Tests.Integration;

/// <summary>Long lists (groups, organizations) read a page at a time: a search, a window, the total in a header.</summary>
public sealed class ListSliceTests(OpenPortalFactory factory) : IClassFixture<OpenPortalFactory>
{
    [Fact]
    public async Task Large_page_numbers_return_empty_results_and_keep_paging_metadata()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);
        using var administrator = admin;
        var member = await factory.CreateUserAsync(Scenario.UniqueEmail("paged-member"), Scenario.Password);
        await Scenario.CreateGroupAsync(admin, member.Id);
        using var owner = await Scenario.SignedInAsync(factory, member);

        foreach (var (client, path) in new[]
        {
            (admin, "/api/admin/users"),
            (admin, "/api/admin/audit"),
            (owner, "/api/notifications"),
        })
        {
            var first = await Scenario.GetJsonAsync(client, $"{path}?page=1&pageSize=50");
            first.GetProperty("items").GetArrayLength().ShouldBeGreaterThan(0);

            var last = await Scenario.GetJsonAsync(client, $"{path}?page={int.MaxValue}&pageSize=50");
            last.GetProperty("items").GetArrayLength().ShouldBe(0, path);
            last.GetProperty("page").GetInt32().ShouldBe(int.MaxValue);
            last.GetProperty("pageSize").GetInt32().ShouldBe(50);
            last.GetProperty("totalCount").GetInt32().ShouldBe(first.GetProperty("totalCount").GetInt32());
        }
    }

    [Fact]
    public async Task Exact_searches_match_accented_group_organization_user_and_audit_labels()
    {
        using var admin = (await Scenario.AdminAsync(factory)).Client;
        var marker = Guid.NewGuid().ToString("N")[..10];
        var name = $"Société {marker}";
        using var group = await admin.PostAsync("/api/admin/groups", new { name });
        var groupId = (await Scenario.JsonAsync(group, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        using var organization = await admin.PostAsync("/api/admin/organizations", new { name, slug = $"accent-{marker}" });
        var organizationId = (await Scenario.JsonAsync(organization, HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var employee = await factory.CreateUserAsync(Scenario.UniqueEmail("company"), Scenario.Password);
        var company = $"Città {marker}";
        using var updated = await admin.PutAsync($"/api/admin/users/{employee.Id}", new { firstName = "Example", lastName = "Employee", company });
        updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());

        var term = Uri.EscapeDataString(name);
        var groups = await Scenario.GetJsonAsync(admin, $"/api/admin/groups?search={term}");
        groups.EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ShouldBe([groupId]);
        var organizations = await Scenario.GetJsonAsync(admin, $"/api/admin/organizations?search={term}");
        organizations.EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ShouldBe([organizationId]);
        var users = await Scenario.GetJsonAsync(admin, $"/api/admin/users?search={Uri.EscapeDataString(company)}");
        users.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ShouldBe([employee.Id]);
        var audit = await Scenario.GetJsonAsync(admin, $"/api/admin/audit?search={term}");
        audit.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("action").GetString()).ShouldContain("group.created");
    }

    [Theory]
    [InlineData("groups")]
    [InlineData("organizations")]
    public async Task Concatenated_pages_match_the_order_of_the_complete_list(string resource)
    {
        using var admin = (await Scenario.AdminAsync(factory)).Client;
        var marker = Guid.NewGuid().ToString("N")[..10];
        var path = $"/api/admin/{resource}";

        foreach (var prefix in new[] { "delta", "Gamma", "Alpha", "beta" })
        {
            var name = $"{prefix} {marker}";
            object request = resource == "groups" ? new { name } : new { name, slug = $"{prefix.ToLowerInvariant()}-{marker}" };
            using var created = await admin.PostAsync(path, request);
            created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        }

        var query = $"{path}?search={marker}";
        var all = await Scenario.GetJsonAsync(admin, query);
        var first = await Scenario.GetJsonAsync(admin, $"{query}&take=2");
        var second = await Scenario.GetJsonAsync(admin, $"{query}&skip=2&take=2");

        var names = all.EnumerateArray().Select(row => row.GetProperty("name").GetString()).ToArray();
        names.ShouldBe([$"Alpha {marker}", $"beta {marker}", $"delta {marker}", $"Gamma {marker}"]);
        first.EnumerateArray().Concat(second.EnumerateArray())
            .Select(row => row.GetProperty("name").GetString()).ShouldBe(names);
    }

    [Fact]
    public async Task Groups_are_searched_and_paged_on_the_server()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);
        var marker = $"slice{Guid.NewGuid():N}"[..14];

        foreach (var index in Enumerable.Range(1, 5))
        {
            using var created = await admin.PostAsync("/api/admin/groups", new { name = $"{marker} team {index}", description = (string?)null });
            created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        }

        using var page = await admin.GetAsync($"/api/admin/groups?search={marker.ToUpperInvariant()}&skip=2&take=2");
        var items = await Scenario.JsonAsync(page, HttpStatusCode.OK);

        page.Headers.GetValues("X-Total-Count").Single().ShouldBe("5");
        items.EnumerateArray().Select(group => group.GetProperty("name").GetString()).ShouldBe([$"{marker} team 3", $"{marker} team 4"]);

        // Without parameters the whole list comes back, as the pickers expect.
        using var all = await admin.GetAsync("/api/admin/groups");
        (await Scenario.JsonAsync(all, HttpStatusCode.OK)).GetArrayLength().ShouldBeGreaterThanOrEqualTo(5);
    }

    [Fact]
    public async Task Organizations_are_searched_by_name_or_short_name()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);
        var slug = $"zz{Guid.NewGuid():N}"[..12];

        using (var created = await admin.PostAsync("/api/admin/organizations", new { name = "Findable Corp", slug }))
        {
            created.StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        using var bySlug = await admin.GetAsync($"/api/admin/organizations?search={slug}&take=10");
        (await Scenario.JsonAsync(bySlug, HttpStatusCode.OK)).EnumerateArray().Single().GetProperty("slug").GetString().ShouldBe(slug);
        bySlug.Headers.GetValues("X-Total-Count").Single().ShouldBe("1");
    }
}
