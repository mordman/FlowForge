// SignalR /hubs/runs (§14) — live-события запуска для MAUI-клиента.
using Microsoft.AspNetCore.SignalR.Client;

namespace FlowForge.ClientCore;

public sealed class RunsHubClient : IAsyncDisposable
{
    private HubConnection? _connection;
    private readonly string _baseUrl;
    private readonly Dictionary<string, HashSet<Action<RunEventSignalr>>> _listeners = [];

    public RunsHubClient(string baseUrl)
    {
        _baseUrl = baseUrl.TrimEnd('/');
    }

    public HubConnectionState State => _connection?.State ?? HubConnectionState.Disconnected;

    private HubConnection EnsureConnection()
    {
        if (_connection is not null) return _connection;
        _connection = new HubConnectionBuilder()
            .WithUrl($"{_baseUrl}/hubs/runs")
            .WithAutomaticReconnect(new[] { TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30) })   // §10: ретраи с ростом пауз
            .Build();
        _connection.On<RunEventSignalr>("run-event", ev =>
        {
            if (_listeners.TryGetValue(ev.RunId, out var set))
                foreach (var listener in set) listener(ev);
        });
        return _connection;
    }

    public async Task SubscribeAsync(string runId, Action<RunEventSignalr> listener, CancellationToken ct = default)
    {
        if (!_listeners.TryGetValue(runId, out var set))
        {
            set = [];
            _listeners[runId] = set;
        }
        set.Add(listener);

        var connection = EnsureConnection();
        if (connection.State == HubConnectionState.Disconnected)
            await connection.StartAsync(ct);
        await connection.SendAsync("Subscribe", runId, ct);
    }

    public void Unsubscribe(string runId, Action<RunEventSignalr> listener)
    {
        if (_listeners.TryGetValue(runId, out var set))
        {
            set.Remove(listener);
            if (set.Count == 0) _listeners.Remove(runId);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _listeners.Clear();
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }
    }
}
