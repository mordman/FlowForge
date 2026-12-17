using System.Text.Json;
using System.Text.Json.Nodes;

using FlowForge.Blocks;

namespace FlowForge.Gateway;

/// <summary>IHardwareGateway поверх DeviceAgent-ов (§8, M4.2): device-affinity
/// (устройство → агент-владелец), failover (первый живой агент локации),
/// слияние перечислений всех живых агентов. Драйверы — в агентах.</summary>
public sealed class AgentHardwareGateway(AgentRegistry agents, IAgentCommandDispatcher dispatcher)
    : IHardwareGateway
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<SimPrinter>> ListPrintersAsync(CancellationToken ct = default)
    {
        var printers = new List<SimPrinter>();
        foreach (var agent in LiveAgents())
            printers.AddRange(UnwrapList<SimPrinter>(
                await SendToAsync(agent.ConnectionId, HardwareCommandKinds.ListPrinters, new JsonObject(), ct),
                "printers"));
        return printers;
    }

    public Task<PrintJob> PrintAsync(PrintRequest request, CancellationToken ct = default)
        => RoundTripAsync<PrintJob>(HardwareCommandKinds.Print, ToJson(request), request.Printer, ct);

    public async Task<IReadOnlyList<SimUsbDevice>> ListUsbAsync(CancellationToken ct = default)
    {
        var devices = new List<SimUsbDevice>();
        foreach (var agent in LiveAgents())
            devices.AddRange(UnwrapList<SimUsbDevice>(
                await SendToAsync(agent.ConnectionId, HardwareCommandKinds.UsbList, new JsonObject(), ct),
                "devices"));
        return devices;
    }

    public Task<UsbTransfer> UsbBulkAsync(UsbRequest request, CancellationToken ct = default)
        => RoundTripAsync<UsbTransfer>(HardwareCommandKinds.UsbBulk,
            ToJson(request), $"{request.VendorId}:{request.ProductId}", ct);

    public Task<HidReport> UsbHidAsync(HidRequest request, CancellationToken ct = default)
        => RoundTripAsync<HidReport>(HardwareCommandKinds.UsbHid,
            ToJson(request), $"{request.VendorId}:{request.ProductId}", ct);

    public Task<SerialData> SerialAsync(SerialRequest request, CancellationToken ct = default)
        => RoundTripAsync<SerialData>(HardwareCommandKinds.Serial,
            ToJson(request), request.Port, ct);

    public Task<ScanResult> ScanAsync(ScanRequest request, CancellationToken ct = default)
        => RoundTripAsync<ScanResult>(HardwareCommandKinds.Scan,
            ToJson(request), request.Scanner, ct);

    public Task<BarcodeScan> BarcodeReadAsync(BarcodeRequest request, CancellationToken ct = default)
        => RoundTripAsync<BarcodeScan>(HardwareCommandKinds.Barcode,
            ToJson(request), request.Scanner, ct);

    public Task<CaptureResult> CameraCaptureAsync(CameraRequest request, CancellationToken ct = default)
        => RoundTripAsync<CaptureResult>(HardwareCommandKinds.Camera,
            ToJson(request), request.Camera, ct);

    public Task<SmartCardData> SmartCardAsync(SmartCardRequest request, CancellationToken ct = default)
        => RoundTripAsync<SmartCardData>(HardwareCommandKinds.SmartCard,
            ToJson(request), request.Reader, ct);

    private IReadOnlyList<AgentRoute> LiveAgents()
    {
        var live = agents.ListLive();
        if (live.Count == 0)
            throw new InvalidOperationException(
                "HW: нет подключённых DeviceAgent-ов (режим FlowForge:HardwareMode=agent)");
        return live;
    }

    private async Task<T> RoundTripAsync<T>(
        string kind, JsonObject payload, string deviceKey, CancellationToken ct)
    {
        var route = agents.FindByDevice(deviceKey) ?? agents.FindPrimary()
            ?? throw new InvalidOperationException(
                "HW: нет подключённых DeviceAgent-ов (режим FlowForge:HardwareMode=agent)");
        var data = await SendToAsync(route.ConnectionId, kind, payload, ct);
        return data.Deserialize<T>(Json)
            ?? throw new InvalidOperationException($"HW: пустой ответ {kind} от агента");
    }

    private async Task<JsonObject> SendToAsync(
        string connectionId, string kind, JsonObject payload, CancellationToken ct)
    {
        var command = new HardwareCommand(
            $"hw-{Guid.NewGuid():N}", kind, payload, DateTimeOffset.UtcNow);
        var result = await dispatcher.SendAsync(connectionId, command, ct);
        if (!result.Ok)
            throw new InvalidOperationException($"HW: агент вернул ошибку — {result.Error}");
        return result.Data ?? new JsonObject();
    }

    private static JsonObject ToJson<T>(T value)
        => JsonNode.Parse(JsonSerializer.Serialize(value, Json))!.AsObject();

    private static IReadOnlyList<T> UnwrapList<T>(JsonObject data, string field)
        => (data[field] as JsonArray ?? new JsonArray()).Deserialize<T[]>(Json) ?? [];
}
