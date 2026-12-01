using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using OpenPortal.Identity.Domain.Invitations;
using OpenPortal.Identity.Domain.Legal;
using OpenPortal.Identity.Domain.Settings;
using OpenPortal.Identity.Domain.Tokens;
using OpenPortal.Identity.Domain.Users;

namespace OpenPortal.Identity.Infrastructure.Persistence;

/// <summary>
/// Identity module's unit of work. Owns the Identity tables exclusively.
/// <para>
/// Table names are renamed from the <c>AspNet*</c> defaults so the schema reads like the domain, and so that
/// two modules can share one database without risking name collisions.
/// </para>
/// <para>
/// The model is provider-agnostic: no column types, no provider-specific annotations and no raw SQL.
/// Switching provider is a composition-root concern, not a change to this class.
/// </para>
/// </summary>
public sealed class IdentityDbContext : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>
{
    public IdentityDbContext(DbContextOptions<IdentityDbContext> options)
        : base(options)
    {
    }

    public DbSet<UserAvatar> UserAvatars => Set<UserAvatar>();

    public DbSet<SecuritySettings> SecuritySettings => Set<SecuritySettings>();

    public DbSet<RegistrationSettings> RegistrationSettings => Set<RegistrationSettings>();

    public DbSet<PrivacySettings> PrivacySettings => Set<PrivacySettings>();

    public DbSet<UserInvitation> Invitations => Set<UserInvitation>();

    public DbSet<LegalDocument> LegalDocuments => Set<LegalDocument>();

    public DbSet<LegalAcceptance> LegalAcceptances => Set<LegalAcceptance>();

    public DbSet<PersonalAccessToken> PersonalAccessTokens => Set<PersonalAccessToken>();

    public DbSet<ExternalLoginProvider> ExternalLoginProviders => Set<ExternalLoginProvider>();

    public DbSet<UserSession> UserSessions => Set<UserSession>();

    public DbSet<AccountErasureCleanup> AccountErasureCleanups => Set<AccountErasureCleanup>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        base.OnModelCreating(builder);

        builder.ApplyConfiguration(new ApplicationUserConfiguration());
        builder.ApplyConfiguration(new UserAvatarConfiguration());
        builder.ApplyConfiguration(new SecuritySettingsConfiguration());
        builder.ApplyConfiguration(new PrivacySettingsConfiguration());
        builder.ApplyConfiguration(new RegistrationSettingsConfiguration());
        builder.ApplyConfiguration(new UserInvitationConfiguration());
        builder.ApplyConfiguration(new LegalDocumentConfiguration());
        builder.ApplyConfiguration(new LegalAcceptanceConfiguration());
        builder.ApplyConfiguration(new PersonalAccessTokenConfiguration());
        builder.ApplyConfiguration(new ExternalLoginProviderConfiguration());
        builder.ApplyConfiguration(new UserSessionConfiguration());

        builder.Entity<AccountErasureCleanup>(entity =>
        {
            entity.ToTable("AccountErasureCleanups");
            entity.HasKey(cleanup => cleanup.UserId);
        });

        builder.Entity<IdentityRole<Guid>>().ToTable("Roles");
        builder.Entity<IdentityUserRole<Guid>>().ToTable("UserRoles");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("UserClaims");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("UserLogins");
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("RoleClaims");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("UserTokens");
        builder.Entity<IdentityUserPasskey<Guid>>().ToTable("UserPasskeys");

        SqliteDateTimeOffsetCompatibility.ApplyIfSqlite(builder, Database.ProviderName);
    }
}
