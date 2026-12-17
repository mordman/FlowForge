using System.Text.Json.Nodes;

namespace FlowForge.Blocks;

/// <summary>Команда HW-операции агенту (§8, reverse-tunnel): kind — операция,
/// payload — параметры запроса. Idempotency по CommandId (дедуп на агенте).</summary>
public sealed record HardwareCommand(
    string CommandId, string Kind, JsonObject Payload, DateTimeOffset CreatedAt);

/// <summary>Результат HW-команды: Data — JSON-ответ операции, Error — текст ошибки.</summary>
public sealed record HardwareCommandResult(
    string CommandId, bool Ok, JsonObject? Data, string? Error);

/// <summary>Устройство, заявленное агентом при регистрации: DeviceKey — ключ
/// маршрутизации (имя принтера, VID:PID, порт, имя сканера/камеры/ридера).</summary>
public sealed record AgentDeviceInfo(string DeviceKey, string Kind, string Description);

/// <summary>Виды HW-команд (протокол Gateway ↔ DeviceAgent).</summary>
public static class HardwareCommandKinds
{
    public const string Print = "print";
    public const string ListPrinters = "listPrinters";
    public const string UsbList = "usbList";
    public const string UsbBulk = "usbBulk";
    public const string UsbHid = "usbHid";
    public const string Serial = "serial";
    public const string Scan = "scan";
    public const string Barcode = "barcode";
    public const string Camera = "camera";
    public const string SmartCard = "smartcard";
}
