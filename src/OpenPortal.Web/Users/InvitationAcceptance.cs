using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OpenPortal.Access.Application.Abstractions;
using OpenPortal.Access.Infrastructure.Persistence;
using OpenPortal.Identity.Application.Abstractions;
using OpenPortal.Identity.Application.Contracts;
using OpenPortal.Identity.Infrastructure.Persistence;
using OpenPortal.SharedKernel.Results;

namespace OpenPortal.Web.Users;

internal sealed class InvitationAcceptance(
    IdentityDbContext identity,
    AccessDbContext access,
    IAccessProvisioningService provisioning) : IInvitationAcceptance
{
    public async Task<Result<Func<CancellationToken, Task>>> PersistAsync(
        AcceptedInvitationDto acceptance,
        Func<CancellationToken, Task<Result>> saveAccount,
        CancellationToken cancellationToken)
    {
        await using var transaction = await identity.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var saved = await saveAccount(cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return Result<Func<CancellationToken, Task>>.Failure(saved.Error);
        }

        Func<CancellationToken, Task> publish = static _ => Task.CompletedTask;
        if (acceptance.GroupIds.Count > 0 || acceptance.OrganizationIds.Count > 0)
        {
            // Both modules use the same portal database, but each normally owns its own connection.
            access.Database.SetDbConnection(identity.Database.GetDbConnection());
            await using var shared = await access.Database
                .UseTransactionAsync(transaction.GetDbTransaction(), cancellationToken).ConfigureAwait(false);
            publish = await provisioning.ApplyMembershipsAsync(
                acceptance.UserId, acceptance.Email, acceptance.GroupIds, acceptance.OrganizationIds, cancellationToken)
                .ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return Result<Func<CancellationToken, Task>>.Success(publish);
    }
}
