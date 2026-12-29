using Exceptionless.Core.Utility;

namespace Exceptionless.Tests.Hubs;

/// <summary>
/// Holds back registrations until <see cref="CanAdd" /> completes.
/// </summary>
internal sealed class DelayedConnectionMapping(IConnectionMapping inner) : IConnectionMapping
{
    private readonly TaskCompletionSource _addStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task AddStarted => _addStarted.Task;
    public Task CanAdd { get; set; } = Task.CompletedTask;

    public async Task AddAsync(string key, string connectionId)
    {
        _addStarted.TrySetResult();
        await CanAdd;
        await inner.AddAsync(key, connectionId);
    }

    public Task<ICollection<string>> GetConnectionsAsync(string key) => inner.GetConnectionsAsync(key);
    public Task<int> GetConnectionCountAsync(string key) => inner.GetConnectionCountAsync(key);
    public Task RemoveAsync(string key, string connectionId) => inner.RemoveAsync(key, connectionId);
}
