using System.Collections.Concurrent;
using System.Text.Json;
using FlowForge.Blocks;

namespace FlowForge.DeviceAgent;

/// <summary>Обработка HW-команд на агенте (§8, M4.2): дедупликация по CommandId
/// (повторная доставка после реконнекта не исполняется), оффлайн-буфер результатов
/// с досылкой при восстановлении связи.</summary>
public sealed class AgentCommandProcessor
{
    private readonly IHardwareGateway _driver;
    private readonly ConcurrentDictionary<string, byte> _processed = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<HardwareCommandResult> _buffer = new();
    private readonly SemaphoreSlim _flushGate = new(1, 1);

    public AgentCommandProcessor(IHardwareGateway driver) => _driver = driver;

    public int Buffered => _buffer.Count;

    public async Task HandleAsync(
        HardwareCommand command, Func<HardwareCommandResult, Task<bool>> trySendAsync,
        CancellationToken ct = default)
    {
        if (!_processed.TryAdd(command.CommandId, 0))
            return;   // дедуп: повторная доставка того же commandId
        var result = await HardwareCommandRunner.RunAsync(_driver, command, ct);
        if (!await trySendAsync(result))
            _buffer.Enqueue(result);   // связи нет — буфер, досылка при реконнекте
    }

    /// <summary>Досылка буфера (на реконнекте): до первой неудачи, по порядку.</summary>
    public async Task FlushAsync(Func<HardwareCommandResult, Task<bool>> trySendAsync)
    {
        await _flushGate.WaitAsync();
        try
        {
            while (_buffer.TryPeek(out var result))
            {
                if (!await trySendAsync(result))
                    break;   // связь снова оборвалась — остальное ждёт следующего реконнекта
                _buffer.TryDequeue(out _);
            }
        }
        finally
        {
            _flushGate.Release();
        }
    }
}

/// <summary>Исполнение HW-команды драйвером агента: kind → IHardwareGateway.</summary>
public static class HardwareCommandRunner
{
    private static readonly System.Text.Json.JsonSerializerOptions Json =
        new(System.Text.Json.JsonSerializerDefaults.Web);

    public static async Task<HardwareCommandResult> RunAsync(
        IHardwareGateway driver, HardwareCommand command, CancellationToken ct)
    {
        try
        {
            var data = command.Kind switch
            {
                HardwareCommandKinds.Print => ToJson(await driver.PrintAsync(
                    Payload<PrintRequest>(command), ct)),
                HardwareCommandKinds.ListPrinters => Wrap("printers", await driver.ListPrintersAsync(ct)),
                HardwareCommandKinds.UsbList => Wrap("devices", await driver.ListUsbAsync(ct)),
                HardwareCommandKinds.UsbBulk => ToJson(await driver.UsbBulkAsync(
                    Payload<UsbRequest>(command), ct)),
                HardwareCommandKinds.UsbHid => ToJson(await driver.UsbHidAsync(
                    Payload<HidRequest>(command), ct)),
                HardwareCommandKinds.Serial => ToJson(await driver.SerialAsync(
                    Payload<SerialRequest>(command), ct)),
                HardwareCommandKinds.Scan => ToJson(await driver.ScanAsync(
                    Payload<ScanRequest>(command), ct)),
                HardwareCommandKinds.Barcode => ToJson(await driver.BarcodeReadAsync(
                    Payload<BarcodeRequest>(command), ct)),
                HardwareCommandKinds.Camera => ToJson(await driver.CameraCaptureAsync(
                    Payload<CameraRequest>(command), ct)),
                HardwareCommandKinds.SmartCard => ToJson(await driver.SmartCardAsync(
                    Payload<SmartCardRequest>(command), ct)),
                _ => throw new NotSupportedException($"неизвестный вид команды: {command.Kind}"),
            };
            return new HardwareCommandResult(command.CommandId, true, data, null);
        }
        catch (Exception ex)
        {
            return new HardwareCommandResult(command.CommandId, false, null, ex.Message);
        }
    }

    private static T Payload<T>(HardwareCommand command)
        => command.Payload.Deserialize<T>(Json)
           ?? throw new InvalidOperationException($"пустой payload {command.Kind}");

    private static System.Text.Json.Nodes.JsonObject ToJson<T>(T value)
        => System.Text.Json.Nodes.JsonNode.Parse(
               System.Text.Json.JsonSerializer.Serialize(value, Json))!.AsObject();

    private static System.Text.Json.Nodes.JsonObject Wrap<T>(string field, IReadOnlyList<T> items)
    {
        var data = new System.Text.Json.Nodes.JsonObject();
        data[field] = System.Text.Json.JsonSerializer.SerializeToNode(items, Json);
        return data;
    }
}
