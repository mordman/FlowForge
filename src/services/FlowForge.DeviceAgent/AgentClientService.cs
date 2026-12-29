using FlowForge.Blocks;
using Microsoft.AspNetCore.SignalR.Client;

namespace FlowForge.DeviceAgent;

/// <summary>Клиент reverse-tunnel (§8, M4.2): подключается к Gateway /hubs/agent,
/// регистрирует инвентарь устройств, шлёт heartbeat, исполняет ExecuteCommand
/// через AgentCommandProcessor (дедуп + буфер), досылает буфер на реконнекте.</summary>
public sealed class AgentClientService(
    IHardwareGateway driver,
    AgentCommandProcessor processor,
    IConfiguration config,
    ILogger<AgentClientService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var url = (config["FlowForge:GatewayUrl"] ?? "http://localhost:8080").TrimEnd('/')
            + AgentHubRoute;
        var agentId = config["FlowForge:AgentId"]
            ?? $"agent-{Environment.MachineName.ToLowerInvariant()}";
        var location = config["FlowForge:Location"] ?? "default";

        // K4 (аудит 2026-12-29): хаб агента больше не анонимный в keycloak/test —
        // агент аутентифицируется JWT (FlowForge:AgentAccessToken → SignalR access_token,
        // RequireAuthorization на хабе); в любом режиме регистрацию можно закрыть
        // статическим токеном (FlowForge:AgentToken → ?agentToken=…, проверяется в Register).
        var agentToken = config["FlowForge:AgentToken"];
        var agentAccessToken = config["FlowForge:AgentAccessToken"];
        if (!string.IsNullOrWhiteSpace(agentToken))
            url += $"?agentToken={Uri.EscapeDataString(agentToken)}";

        var connection = new HubConnectionBuilder()
            .WithUrl(url, options =>
            {
                if (!string.IsNullOrWhiteSpace(agentAccessToken))
                    options.AccessTokenProvider = () => Task.FromResult<string?>(agentAccessToken);
            })
            .WithAutomaticReconnect()
            .Build();

        connection.On<HardwareCommand>("ExecuteCommand", async command =>
        {
            try
            {
                await processor.HandleAsync(command, r => TrySendAsync(connection, r));
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "команда {CommandId} не исполнена", command.CommandId);
            }
        });

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await connection.StartAsync(stoppingToken);
                await RegisterAsync(connection, agentId, location, stoppingToken);
                logger.LogInformation("DeviceAgent {AgentId} ({Location}) подключён к {Url}",
                    agentId, location, url);
                _ = HeartbeatLoopAsync(connection, stoppingToken);

                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
                await closed.Task;   // держим, пока AutomaticReconnect не сдастся
                logger.LogWarning("связь с {Url} потеряна — переподключение (буфер работает)", url);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "нет связи с {Url} — повтор через 5с (буфер работает)", url);
                try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task RegisterAsync(
        HubConnection connection, string agentId, string location, CancellationToken ct)
    {
        // инвентарь: перечисления драйвера + ключи симулятора (COM/сканер/камера/ридер);
        // реальный on-prem агент перечисляет устройства ОС за IDeviceDriver (Windows — M5+)
        var devices = new List<AgentDeviceInfo>();
        foreach (var printer in await driver.ListPrintersAsync(ct))
            devices.Add(new AgentDeviceInfo(printer.Name, "printer", printer.Name));
        foreach (var usb in await driver.ListUsbAsync(ct))
            devices.Add(new AgentDeviceInfo($"{usb.VendorId}:{usb.ProductId}", "usb", usb.Description));
        devices.Add(new("COM3", "serial", "COM-эхо"));
        devices.Add(new("Canon DR-C225", "scanner", "Canon DR-C225"));
        devices.Add(new("Zebra DS2278", "barcode", "Zebra DS2278"));
        devices.Add(new("Front 1080p", "camera", "Front 1080p"));
        devices.Add(new("ACS ACR122U", "smartcard", "ACS ACR122U"));
        await connection.InvokeAsync("Register", agentId, location, devices, ct);
    }

    private async Task HeartbeatLoopAsync(HubConnection connection, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await connection.InvokeAsync("Heartbeat", ct); }
            catch { /* счётчик сбросит reconnect */ }
            try { await Task.Delay(TimeSpan.FromSeconds(20), ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static async Task<bool> TrySendAsync(
        HubConnection connection, HardwareCommandResult result)
    {
        try
        {
            if (connection.State != HubConnectionState.Connected)
                return false;
            await connection.InvokeAsync("Result", result);
            return true;
        }
        catch
        {
            return false;   // буфер на агенте досылает
        }
    }

    private const string AgentHubRoute = "/hubs/agent";
}
