using FlowForge.Blocks;

namespace FlowForge.Gateway;

/// <summary>Подключённый DeviceAgent: связь, локация, заявленные устройства.</summary>
public sealed record AgentRoute(
    string AgentId, string ConnectionId, string Location,
    IReadOnlyList<AgentDeviceInfo> Devices, DateTimeOffset LastSeen);

/// <summary>Реестр DeviceAgent-ов (§8, M4.2): device-affinity (устройство → агент),
/// failover (несколько агентов на локацию; fallback — первый живой), heartbeat-TTL.
/// Reconnect того же agentId заменяет старую связь.</summary>
public sealed class AgentRegistry
{
    private readonly TimeSpan _ttl;
    private readonly object _lock = new();
    private readonly Dictionary<string, AgentRoute> _byConnection = new(StringComparer.Ordinal);

    public AgentRegistry(TimeSpan? ttl = null) => _ttl = ttl ?? TimeSpan.FromSeconds(60);

    public bool Register(
        string connectionId, string agentId, string location,
        IReadOnlyList<AgentDeviceInfo> devices)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionId);
        ArgumentException.ThrowIfNullOrEmpty(agentId);
        lock (_lock)
        {
            // reconnect того же agentId: старые связи убираем
            foreach (var stale in _byConnection
                .Where(kv => kv.Value.AgentId == agentId && kv.Key != connectionId)
                .Select(kv => kv.Key).ToList())
                _byConnection.Remove(stale);
            return _byConnection.TryAdd(connectionId,
                new AgentRoute(agentId, connectionId, location, devices, DateTimeOffset.UtcNow));
        }
    }

    public void Unregister(string connectionId)
    {
        lock (_lock) _ = _byConnection.Remove(connectionId);
    }

    public void Heartbeat(string connectionId)
    {
        lock (_lock)
        {
            if (_byConnection.TryGetValue(connectionId, out var route))
                _byConnection[connectionId] = route with { LastSeen = DateTimeOffset.UtcNow };
        }
    }

    /// <summary>K4 (аудит 2026-12-29): есть ли живая регистрация связи — Result команд
    /// принимается только от зарегистрированных агентов.</summary>
    public bool IsRegistered(string connectionId)
    {
        lock (_lock) return _byConnection.ContainsKey(connectionId);
    }

    /// <summary>Живые агенты (heartbeat в пределах TTL).</summary>
    public IReadOnlyList<AgentRoute> ListLive()
    {
        var now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            return [.. _byConnection.Values
                .Where(a => now - a.LastSeen < _ttl)
                .OrderBy(a => a.LastSeen)];
        }
    }

    /// <summary>Аффинити: агент, владеющий устройством (первый живой по времени).</summary>
    public AgentRoute? FindByDevice(string deviceKey)
        => ListLive().FirstOrDefault(a => a.Devices.Any(d => d.DeviceKey == deviceKey));

    /// <summary>Failover-маршрут: первый живой агент (несколько на локацию).</summary>
    public AgentRoute? FindPrimary() => ListLive().FirstOrDefault();
}
