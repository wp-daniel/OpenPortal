using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using OpenPortal.Access.Infrastructure.Persistence;
using OpenPortal.Web.Authorization;

namespace OpenPortal.Tests.Integration;

public sealed class DelegationMigrationTests(OpenPortalFactory factory) : IClassFixture<OpenPortalFactory>
{
    [Fact]
    public async Task The_delegation_upgrade_preserves_existing_user_group_permissions()
    {
        var (admin, _) = await Scenario.AdminAsync(factory);
        using var administrator = admin;
        var group = await Scenario.CreateGroupAsync(admin);
        var unrelated = await Scenario.CreateGroupAsync(admin);
        await Scenario.GrantPageAsync(admin, PortalPages.Users, group);
        await Scenario.GrantPageAsync(admin, PortalPages.Groups, unrelated);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();
            var migrations = db.Database.GetService<IMigrator>();
            await migrations.MigrateAsync("AccessRequestRenewals");
            await migrations.MigrateAsync();
        }

        var upgraded = await Scenario.GetJsonAsync(admin, $"/api/admin/groups/{group}");
        upgraded.GetProperty("pages").EnumerateArray().Select(page => page.GetString()).ShouldBe(
            [PortalPages.Users, PortalPages.UsersManage, PortalPages.UsersInvite, PortalPages.UsersSessions,
                PortalPages.UsersCredentials, PortalPages.UsersMfa, PortalPages.UsersExport, PortalPages.UsersDelete, PortalPages.UsersAccess],
            ignoreOrder: true);
        var other = await Scenario.GetJsonAsync(admin, $"/api/admin/groups/{unrelated}");
        other.GetProperty("pages").EnumerateArray().Select(page => page.GetString()).ShouldBe([PortalPages.Groups]);
    }
}
