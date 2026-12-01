using System.Diagnostics;
using OpenPortal.Notifications.Application.Abstractions;
using OpenPortal.SharedKernel.Jobs;
using OpenPortal.SharedKernel.Time;

namespace OpenPortal.Web.Operations;

internal sealed class PersistedJobRegistry(IClock clock, IServiceScopeFactory scopes, ILogger<PersistedJobRegistry> logger) : IJobRegistry
{
    private readonly JobRegistry _inner = new(clock);

    public void Register(string name, TimeSpan interval, Func<CancellationToken, Task<int>> run) =>
        _inner.Register(name, interval, run);

    public IReadOnlyList<JobStatus> Snapshot() => _inner.Snapshot();

    public async Task<int> RunAsync(string name, CancellationToken cancellationToken)
    {
        var started = clock.UtcNow;
        var timer = Stopwatch.StartNew();
        int result;
        try
        {
            result = await _inner.RunAsync(name, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await RecordAsync(new JobRunDto(name, Environment.MachineName, started, timer.ElapsedMilliseconds,
                false, null, exception.GetType().Name), cancellationToken).ConfigureAwait(false);
            throw;
        }

        await RecordAsync(new JobRunDto(name, Environment.MachineName, started, timer.ElapsedMilliseconds,
            true, result, null), cancellationToken).ConfigureAwait(false);
        return result;
    }

    private async Task RecordAsync(JobRunDto run, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IJobHistory>().RecordAsync(run, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not persist the outcome of job {Job}", run.Name);
        }
    }
}
