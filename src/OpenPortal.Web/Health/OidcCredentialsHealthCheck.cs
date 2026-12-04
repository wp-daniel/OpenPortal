using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Server;
using OpenPortal.Web.Oidc;

namespace OpenPortal.Web.Health;

/// <summary>Checks the credentials selected by this instance when OpenIddict loaded its configuration.</summary>
internal sealed class OidcCredentialsHealthCheck(IOptionsMonitor<OpenIddictServerOptions> options, TimeProvider time) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var server = options.CurrentValue;
        var certificates = new[]
        {
            server.SigningCredentials[0].Key,
            server.EncryptionCredentials[0].Key,
        }.OfType<X509SecurityKey>().Select(key => key.Certificate).ToArray();
        var now = time.GetUtcNow().UtcDateTime;

        if (certificates.Any(certificate => certificate.NotBefore.ToUniversalTime() > now || certificate.NotAfter.ToUniversalTime() <= now))
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("An active OIDC certificate is outside its validity period."));
        }

        return Task.FromResult(certificates.Any(certificate => certificate.NotAfter.ToUniversalTime() - now <= StoredCertificates.RenewBefore)
            ? HealthCheckResult.Degraded("An active OIDC certificate expires within 60 days.")
            : HealthCheckResult.Healthy());
    }
}
