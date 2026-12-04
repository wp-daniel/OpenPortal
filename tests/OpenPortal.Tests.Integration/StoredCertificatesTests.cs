using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using OpenPortal.Web.Oidc;

namespace OpenPortal.Tests.Integration;

/// <summary>The token certificates a container keeps in its volume (<c>Oidc:CertificatesPath</c>), and their rollover.</summary>
public sealed class StoredCertificatesTests(OpenPortalFactory factory) : IClassFixture<OpenPortalFactory>, IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openportal-certs-{Guid.NewGuid():N}");

    [Fact]
    public void A_certificate_is_created_once_and_then_loaded_with_its_private_key()
    {
        using var first = StoredCertificates.LoadOrCreate(_folder, "signing", X509KeyUsageFlags.DigitalSignature, "secret");
        using var again = StoredCertificates.LoadOrCreate(_folder, "signing", X509KeyUsageFlags.DigitalSignature, "secret");

        again.Thumbprint.ShouldBe(first.Thumbprint);
        again.HasPrivateKey.ShouldBeTrue();
        again.Extensions.OfType<X509KeyUsageExtension>().Single().KeyUsages.ShouldBe(X509KeyUsageFlags.DigitalSignature);
        again.NotAfter.ShouldBeGreaterThan(DateTime.UtcNow.AddDays(300));
        Directory.GetFiles(_folder).Select(Path.GetFileName).ShouldBe(["signing.pfx"]);
    }

    [Fact]
    public void Signing_and_encryption_get_different_keys()
    {
        using var signing = StoredCertificates.LoadOrCreate(_folder, "signing", X509KeyUsageFlags.DigitalSignature, null);
        using var encryption = StoredCertificates.LoadOrCreate(_folder, "encryption", X509KeyUsageFlags.KeyEncipherment, null);

        encryption.Thumbprint.ShouldNotBe(signing.Thumbprint);
    }

    [Fact]
    public void A_certificate_close_to_its_end_gets_a_successor_that_starts_a_week_later()
    {
        var current = StoredCertificates.LoadKeyRing(_folder, "signing", X509KeyUsageFlags.DigitalSignature, null, DateTimeOffset.UtcNow).Single();
        var later = new DateTimeOffset(current.NotAfter).AddDays(-30);

        var ring = StoredCertificates.LoadKeyRing(_folder, "signing", X509KeyUsageFlags.DigitalSignature, null, later);

        ring.Count.ShouldBe(2);
        var successor = ring.Single(certificate => certificate.Thumbprint != current.Thumbprint);
        successor.NotBefore.ToUniversalTime().ShouldBe(later.AddDays(7).UtcDateTime, TimeSpan.FromMinutes(1));
        successor.HasPrivateKey.ShouldBeTrue();

        // Asking again at the same moment does not create a third.
        StoredCertificates.LoadKeyRing(_folder, "signing", X509KeyUsageFlags.DigitalSignature, null, later).Count.ShouldBe(2);

        // Once the first has expired, only the successor is loaded.
        var afterExpiry = new DateTimeOffset(current.NotAfter).AddDays(1);
        StoredCertificates.LoadKeyRing(_folder, "signing", X509KeyUsageFlags.DigitalSignature, null, afterExpiry)
            .Select(certificate => certificate.Thumbprint)
            .ShouldBe([successor.Thumbprint]);
    }

    [Theory]
    [InlineData(-400)]
    [InlineData(10)]
    public void A_ring_without_a_current_certificate_recovers_without_overwriting_its_original_file(int originalStartDays)
    {
        var now = DateTimeOffset.UtcNow;
        const X509KeyUsageFlags usage = X509KeyUsageFlags.DigitalSignature;
        using var original = StoredCertificates.LoadKeyRing(_folder, "signing", usage, "secret", now.AddDays(originalStartDays)).Single();
        var path = Path.Combine(_folder, "signing.pfx");
        var originalBytes = File.ReadAllBytes(path);

        using var recovered = StoredCertificates.LoadOrCreate(_folder, "signing", usage, "secret");
        using var reloaded = StoredCertificates.LoadOrCreate(_folder, "signing", usage, "secret");

        recovered.Thumbprint.ShouldNotBe(original.Thumbprint);
        reloaded.Thumbprint.ShouldBe(recovered.Thumbprint);
        File.ReadAllBytes(path).ShouldBe(originalBytes);
        Directory.GetFiles(_folder, "*.pfx").Length.ShouldBe(2);
    }

    [Fact]
    public void A_late_restart_stages_the_successor_before_the_current_certificate_expires()
    {
        const X509KeyUsageFlags usage = X509KeyUsageFlags.DigitalSignature;
        var now = DateTimeOffset.UtcNow;
        using var current = StoredCertificates.LoadKeyRing(_folder, "signing", usage, null, now).Single();
        var expiry = new DateTimeOffset(current.NotAfter);

        var ring = StoredCertificates.LoadKeyRing(_folder, "signing", usage, null, expiry.AddDays(-2));
        using var loaded = ring.Single(certificate => certificate.Thumbprint == current.Thumbprint);
        using var successor = ring.Single(certificate => certificate.Thumbprint != current.Thumbprint);

        successor.NotBefore.ToUniversalTime().ShouldBe(expiry.AddDays(-1).UtcDateTime);
    }

    [Fact]
    public async Task Readiness_warns_about_the_certificates_loaded_by_this_instance_and_fails_when_they_expire()
    {
        var now = DateTimeOffset.UtcNow;
        using var signing = StoredCertificates.LoadKeyRing(_folder, "signing", X509KeyUsageFlags.DigitalSignature, null, now.AddDays(-350)).Single();
        using var encryption = StoredCertificates.LoadKeyRing(_folder, "encryption", X509KeyUsageFlags.KeyEncipherment, null, now).Single();
        var time = new AdjustableTimeProvider { Now = now };

        await using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Oidc:UseEphemeralKeys", "false");
            builder.UseSetting("Oidc:CertificatesPath", _folder);
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(time));
        });
        using var client = host.CreateClient();
        using var initial = await client.GetAsync("/health/ready");
        initial.StatusCode.ShouldBe(HttpStatusCode.OK);

        // The successor is already valid on day ten, but this instance still signs with the original certificate.
        time.Now = now.AddDays(10);
        using var warning = await client.GetAsync("/health/ready");
        var report = await Scenario.JsonAsync(warning, HttpStatusCode.OK);
        report.GetProperty("checks").EnumerateArray().Single(check => check.GetProperty("name").GetString() == "oidc-certificates")
            .GetProperty("status").GetString().ShouldBe("Degraded");

        time.Now = now.AddDays(20);
        using var unavailable = await client.GetAsync("/health/ready");
        unavailable.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        using var live = await client.GetAsync("/health/live");
        live.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_successor_key_is_published_before_it_signs_anything()
    {
        // A key ring whose successor starts in the future, as it is during the week before the switch.
        foreach (var name in new[] { "signing", "encryption" })
        {
            var usage = name == "signing" ? X509KeyUsageFlags.DigitalSignature : X509KeyUsageFlags.KeyEncipherment;
            var current = StoredCertificates.LoadKeyRing(_folder, name, usage, null, DateTimeOffset.UtcNow).Single();
            StoredCertificates.LoadKeyRing(_folder, name, usage, null, DateTimeOffset.UtcNow.AddDays(-7).Add(new DateTimeOffset(current.NotAfter) - DateTimeOffset.UtcNow).AddDays(-30));
        }

        await using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Oidc:UseEphemeralKeys", "false");
            builder.UseSetting("Oidc:CertificatesPath", _folder);
        });

        using var client = host.CreateClient();
        using var jwks = await client.GetAsync("/.well-known/jwks");
        var keys = (await Scenario.JsonAsync(jwks, HttpStatusCode.OK)).GetProperty("keys").EnumerateArray().ToList();

        keys.Count(key => key.GetProperty("use").GetString() == "sig").ShouldBe(2);
    }

    [Fact]
    public async Task A_refresh_token_survives_the_switch_to_the_previously_published_keys()
    {
        var now = DateTimeOffset.UtcNow;
        using var signing = StoredCertificates.LoadKeyRing(_folder, "signing", X509KeyUsageFlags.DigitalSignature, null, now.AddDays(-350)).Single();
        using var encryption = StoredCertificates.LoadKeyRing(_folder, "encryption", X509KeyUsageFlags.KeyEncipherment, null, now.AddDays(-350)).Single();

        var time = new AdjustableTimeProvider { Now = now };
        var user = await factory.CreateUserAsync(Scenario.UniqueEmail("key-switch"), Scenario.Password);
        string clientId;
        string secret;
        string refreshToken;
        string originalKid;
        string[] published;
        await using (var original = HostWithStoredKeys(time))
        {
            var (admin, _) = await Scenario.AdminAsync(factory, original);
            using var administrator = admin;
            var app = await Scenario.CreateApplicationAsync(admin);
            (clientId, secret) = (app.ClientId, app.Secret);
            using var grant = await admin.PutAsync($"/api/admin/access/applications/{app.Id}/users/{user.Id}", new { });
            grant.StatusCode.ShouldBe(HttpStatusCode.NoContent);
            var tokens = await Scenario.SignInToApplicationAsync(original, user, clientId, secret, "openid offline_access");
            refreshToken = tokens.GetProperty("refresh_token").GetString()!;
            originalKid = new JsonWebToken(tokens.GetProperty("access_token").GetString()!).Kid;
            originalKid.ShouldBe(signing.Thumbprint);

            using var http = original.CreateClient();
            using var response = await http.GetAsync("/.well-known/jwks");
            published = (await Scenario.JsonAsync(response, HttpStatusCode.OK)).GetProperty("keys").EnumerateArray()
                .Select(key => key.GetProperty("kid").GetString()!).ToArray();
            published.Length.ShouldBe(2);
        }

        time.Now = now.AddDays(8);
        await using var successor = HostWithStoredKeys(time);
        using var refreshed = await Scenario.RefreshAsync(successor, clientId, secret, refreshToken);
        var reissued = await Scenario.JsonAsync(refreshed, HttpStatusCode.OK);
        var successorKid = new JsonWebToken(reissued.GetProperty("access_token").GetString()!).Kid;
        successorKid.ShouldNotBe(originalKid);
        published.ShouldContain(successorKid);
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> HostWithStoredKeys(TimeProvider clock) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Oidc:UseEphemeralKeys", "false");
            builder.UseSetting("Oidc:CertificatesPath", _folder);
            builder.ConfigureTestServices(services => services.AddSingleton(clock));
        });

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    private sealed class AdjustableTimeProvider : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
