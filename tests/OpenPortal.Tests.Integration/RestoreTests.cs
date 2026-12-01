using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace OpenPortal.Tests.Integration;

public sealed class RestoreTests
{
    [Fact]
    public async Task A_restored_database_and_key_rings_preserve_sessions_users_and_token_signing_keys()
    {
        var root = Directory.CreateTempSubdirectory("openportal-restore-");
        try
        {
            var source = root.CreateSubdirectory("source").FullName;
            var restore = root.CreateSubdirectory("restore").FullName;
            await using var factory = new WebApplicationFactory<Program>();
            var email = Scenario.UniqueEmail("backup-admin");
            string cookie;
            string[] signingKeys;
            await using (var original = Configure(factory, source, email))
            {
                using var admin = await Scenario.ClientAsync(original);
                using var login = await admin.SignInAsync(email, Scenario.Password);
                login.StatusCode.ShouldBe(HttpStatusCode.OK, await login.Content.ReadAsStringAsync());
                cookie = login.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("OpenPortal.Auth=", StringComparison.Ordinal))
                    .Split(';', 2)[0];
                signingKeys = await SigningKeysAsync(admin);
                signingKeys.ShouldNotBeEmpty();

                await using var liveDatabase = new SqliteConnection(ConnectionString(source));
                await using var backup = new SqliteConnection(ConnectionString(restore));
                await liveDatabase.OpenAsync();
                await backup.OpenAsync();
                liveDatabase.BackupDatabase(backup);
                CopyKeys(source, restore, "data-protection");
                CopyKeys(source, restore, "oidc");
            }

            await using var recovered = Configure(factory, restore, email, bootstrap: false);
            using var client = recovered.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
            client.DefaultRequestHeaders.Add("Cookie", cookie);
            using var api = ApiClient.For(client);
            var session = await Scenario.GetJsonAsync(api, "/api/auth/session");
            session.GetProperty("isAuthenticated").GetBoolean().ShouldBeTrue();
            session.GetProperty("user").GetProperty("email").GetString().ShouldBe(email);
            (await SigningKeysAsync(api)).ShouldBe(signingKeys, ignoreOrder: true);

            using var newSession = await Scenario.ClientAsync(recovered);
            using var loginAfterRestore = await newSession.SignInAsync(email, Scenario.Password);
            loginAfterRestore.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static WebApplicationFactory<Program> Configure(
        WebApplicationFactory<Program> factory, string directory, string email, bool bootstrap = true) =>
        factory.WithWebHostBuilder(builder => builder
            .UseEnvironment("LocalRestoreTest")
            .UseSetting("Database:Provider", "Sqlite")
            .UseSetting("Database:MigrateOnStartup", bootstrap.ToString())
            .UseSetting("ConnectionStrings:OpenPortal", ConnectionString(directory))
            .UseSetting("BootstrapAdmin:Enabled", bootstrap.ToString())
            .UseSetting("BootstrapAdmin:Email", email)
            .UseSetting("BootstrapAdmin:Password", Scenario.Password)
            .UseSetting("Identity:Cookie:RequireSecure", "false")
            .UseSetting("IdentityModule:Cookie:RequireSecure", "false")
            .UseSetting("SpaProxy:Enabled", "false")
            .UseSetting("DataProtection:KeysPath", Path.Combine(directory, "data-protection"))
            .UseSetting("Oidc:UseEphemeralKeys", "false")
            .UseSetting("Oidc:CertificatesPath", Path.Combine(directory, "oidc")));

    private static string ConnectionString(string directory) =>
        new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "portal.db"), Pooling = false }.ToString();

    private static async Task<string[]> SigningKeysAsync(ApiClient client)
    {
        var discovery = await Scenario.GetJsonAsync(client, "/.well-known/openid-configuration");
        var jwks = new Uri(discovery.GetProperty("jwks_uri").GetString()!);
        var keys = (await Scenario.GetJsonAsync(client, jwks.PathAndQuery)).GetProperty("keys");
        return keys.EnumerateArray().Select(key => key.GetProperty("kid").GetString()!).ToArray();
    }

    private static void CopyKeys(string source, string destination, string folder)
    {
        var target = Directory.CreateDirectory(Path.Combine(destination, folder));
        foreach (var file in Directory.EnumerateFiles(Path.Combine(source, folder)))
        {
            File.Copy(file, Path.Combine(target.FullName, Path.GetFileName(file)));
        }
    }
}
