using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OpenPortal.Access.Infrastructure.Persistence;

/// <summary>A logout draft committed alongside its revocation, then forwarded to the delivery outbox.</summary>
internal sealed class PendingApplicationLogout
{
    public Guid Id { get; set; }
    public string Type { get; set; } = null!;
    public string Payload { get; set; } = null!;
    public string? Description { get; set; }
    public DateTimeOffset AvailableAtUtc { get; set; }
    public Guid? LeaseId { get; set; }
}

internal sealed class PendingApplicationLogoutConfiguration : IEntityTypeConfiguration<PendingApplicationLogout>
{
    public void Configure(EntityTypeBuilder<PendingApplicationLogout> builder)
    {
        builder.ToTable("PendingApplicationLogouts");
        builder.HasIndex(logout => logout.AvailableAtUtc);
    }
}
