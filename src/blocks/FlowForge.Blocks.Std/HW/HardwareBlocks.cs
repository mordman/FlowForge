using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

// HW-группа (§4 каталога, M4.1): доступ к аппаратуре через IHardwareGateway —
// симулятор в dev/тестах, DeviceAgent-шлюз в прод (M4.2). Windows-драйверы
// (winspool/LibUsbDotNet/TWAIN/WIA) — за портом, в блоке только бизнес-логика (§5.1).

/// <summary>HW-01 PrintFile: печать PDF/RAW — принтер, лоток, дуплекс, копии.</summary>
[Block("HW.PrintFile", "1.0.0", Category = "HW", DisplayName = "PrintFile (печать)")]
public sealed class PrintFileBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "HW.PrintFile";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "printer": { "type": "string", "title": "Принтер (выражение)" },
            "fileRef": { "type": "string", "title": "Файл в IBinaryStore (выражение)" },
            "raw": { "type": "boolean", "default": false, "title": "RAW-режим (без драйвера)" },
            "duplex": { "type": "boolean", "default": false, "title": "Двусторонняя печать" },
            "copies": { "type": "integer", "default": 1, "minimum": 1, "title": "Копии" },
            "tray": { "type": "string", "title": "Лоток" }
          },
          "required": ["printer", "fileRef"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var hw = ctx.Hardware
            ?? throw new InvalidOperationException(
                "HW.PrintFile: аппаратура не настроена (IHardwareGateway не зарегистрирован)");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());

        var job = await hw.PrintAsync(new PrintRequest(
            Printer: Engine.Interpolate(ctx.Config.Get<string>("printer")
                ?? throw new InvalidOperationException("HW.PrintFile: config.printer обязателен"), ectx),
            FileRef: Engine.Interpolate(ctx.Config.Get<string>("fileRef")
                ?? throw new InvalidOperationException("HW.PrintFile: config.fileRef обязателен"), ectx),
            Raw: ctx.Config.Get<bool?>("raw" ) ?? false,
            Duplex: ctx.Config.Get<bool?>("duplex") ?? false,
            Copies: Math.Max(1, ctx.Config.Get<int?>("copies") ?? 1),
            Tray: ctx.Config.Get<string>("tray")), ct);

        var receipt = new JsonObject
        {
            ["jobId"] = job.JobId,
            ["printer"] = job.Printer,
            ["status"] = job.Status,
            ["copies"] = job.Copies,
            ["fileRef"] = ctx.Config.Get<string>("fileRef"),
        };
        if (ctx.Config.Get<string>("tray") is { } tray)
            receipt["tray"] = tray;
        if (ctx.Config.Get<bool?>("duplex") is { } duplex)
            receipt["duplex"] = duplex;
        return new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [new Item(receipt)] });
    }
}

/// <summary>HW-02 PrinterInfo: список принтеров, статус, очередь.</summary>
[Block("HW.PrinterInfo", "1.0.0", Category = "HW", DisplayName = "PrinterInfo (принтеры)")]
public sealed class PrinterInfoBlock : IBlock
{
    public string TypeId => "HW.PrinterInfo";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        { "type": "object", "properties": { } }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var hw = ctx.Hardware
            ?? throw new InvalidOperationException(
                "HW.PrinterInfo: аппаратура не настроена (IHardwareGateway не зарегистрирован)");

        var printers = await hw.ListPrintersAsync(ct);
        var items = printers.Select(p => new Item(new JsonObject
        {
            ["name"] = p.Name,
            ["status"] = p.Status,
            ["queueJobs"] = p.QueueJobs,
            ["isDefault"] = p.IsDefault,
        })).ToList();
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}

/// <summary>HW-03 UsbList: универсальное перечисление USB (VID/PID).</summary>
[Block("HW.UsbList", "1.0.0", Category = "HW", DisplayName = "UsbList (USB-устройства)")]
public sealed class UsbListBlock : IBlock
{
    public string TypeId => "HW.UsbList";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        { "type": "object", "properties": { } }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var hw = ctx.Hardware
            ?? throw new InvalidOperationException(
                "HW.UsbList: аппаратура не настроена (IHardwareGateway не зарегистрирован)");

        var devices = await hw.ListUsbAsync(ct);
        var items = devices.Select(d => new Item(new JsonObject
        {
            ["vendorId"] = d.VendorId,
            ["productId"] = d.ProductId,
            ["serial"] = d.Serial,
            ["description"] = d.Description,
            ["deviceClass"] = d.DeviceClass,
        })).ToList();
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}

/// <summary>HW-04 UsbBulk: универсальный обмен bulk/interrupt endpoints.</summary>
[Block("HW.UsbBulk", "1.0.0", Category = "HW", DisplayName = "UsbBulk (bulk-обмен)")]
public sealed class UsbBulkBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "HW.UsbBulk";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "vendorId": { "type": "string", "title": "VID (hex)" },
            "productId": { "type": "string", "title": "PID (hex)" },
            "writeHex": { "type": "string", "title": "Байты записи (hex, выражение)" },
            "readLength": { "type": "integer", "default": 0, "minimum": 0, "title": "Сколько прочитать" },
            "timeoutMs": { "type": "integer", "default": 2000, "title": "Таймаут, мс" }
          },
          "required": ["vendorId", "productId"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var hw = ctx.Hardware
            ?? throw new InvalidOperationException(
                "HW.UsbBulk: аппаратура не настроена (IHardwareGateway не зарегистрирован)");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());

        var writeHex = ctx.Config.Get<string>("writeHex") is { Length: > 0 } template
            ? Engine.Interpolate(template, ectx) : "";
        var transfer = await hw.UsbBulkAsync(new UsbRequest(
            VendorId: ctx.Config.Get<string>("vendorId")
                ?? throw new InvalidOperationException("HW.UsbBulk: config.vendorId обязателен"),
            ProductId: ctx.Config.Get<string>("productId")
                ?? throw new InvalidOperationException("HW.UsbBulk: config.productId обязателен"),
            Write: writeHex.Length == 0 ? [] : Convert.FromHexString(writeHex),
            ReadLength: Math.Max(0, ctx.Config.Get<int?>("readLength") ?? 0),
            TimeoutMs: Math.Max(1, ctx.Config.Get<int?>("timeoutMs") ?? 2000)), ct);

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject
            {
                ["bytesWritten"] = transfer.BytesWritten,
                ["readHex"] = Convert.ToHexString(transfer.Read).ToLowerInvariant(),
            }),
        ]});
    }
}

/// <summary>HW-05 UsbHid: обмен с HID-устройствами (отчёты).</summary>
[Block("HW.UsbHid", "1.0.0", Category = "HW", DisplayName = "UsbHid (HID-обмен)")]
public sealed class UsbHidBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "HW.UsbHid";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "vendorId": { "type": "string", "title": "VID (hex)" },
            "productId": { "type": "string", "title": "PID (hex)" },
            "reportHex": { "type": "string", "title": "Выходной отчёт (hex, выражение)" },
            "timeoutMs": { "type": "integer", "default": 2000, "title": "Таймаут, мс" }
          },
          "required": ["vendorId", "productId", "reportHex"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var hw = ctx.Hardware
            ?? throw new InvalidOperationException(
                "HW.UsbHid: аппаратура не настроена (IHardwareGateway не зарегистрирован)");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());

        var report = await hw.UsbHidAsync(new HidRequest(
            VendorId: ctx.Config.Get<string>("vendorId")
                ?? throw new InvalidOperationException("HW.UsbHid: config.vendorId обязателен"),
            ProductId: ctx.Config.Get<string>("productId")
                ?? throw new InvalidOperationException("HW.UsbHid: config.productId обязателен"),
            ReportOut: Convert.FromHexString(Engine.Interpolate(
                ctx.Config.Get<string>("reportHex")
                    ?? throw new InvalidOperationException("HW.UsbHid: config.reportHex обязателен"), ectx)),
            TimeoutMs: Math.Max(1, ctx.Config.Get<int?>("timeoutMs") ?? 2000)), ct);

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject
            {
                ["bytesTransferred"] = report.BytesTransferred,
                ["reportInHex"] = Convert.ToHexString(report.ReportIn).ToLowerInvariant(),
            }),
        ]});
    }
}

/// <summary>HW-06 SerialPort: COM/RS-232 чтение/запись.</summary>
[Block("HW.SerialPort", "1.0.0", Category = "HW", DisplayName = "SerialPort (COM-порт)")]
public sealed class SerialPortBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "HW.SerialPort";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "port": { "type": "string", "title": "Порт (COM3)" },
            "baud": { "type": "integer", "default": 9600, "title": "Скорость" },
            "data": { "type": "string", "title": "Запись (выражение)" },
            "timeoutMs": { "type": "integer", "default": 2000, "title": "Таймаут чтения, мс" }
          },
          "required": ["port"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var hw = ctx.Hardware
            ?? throw new InvalidOperationException(
                "HW.SerialPort: аппаратура не настроена (IHardwareGateway не зарегистрирован)");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());

        var data = await hw.SerialAsync(new SerialRequest(
            Port: ctx.Config.Get<string>("port")
                ?? throw new InvalidOperationException("HW.SerialPort: config.port обязателен"),
            BaudRate: ctx.Config.Get<int?>("baud") ?? 9600,
            Data: Engine.Interpolate(ctx.Config.Get<string>("data") ?? "", ectx),
            TimeoutMs: Math.Max(1, ctx.Config.Get<int?>("timeoutMs") ?? 2000)), ct);

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject
            {
                ["port"] = data.Port,
                ["data"] = data.Data,
                ["bytes"] = data.Bytes,
            }),
        ]});
    }
}

/// <summary>HW-07 Scan: сканирование TWAIN/WIA — изображение в IBinaryStore.</summary>
[Block("HW.Scan", "1.0.0", Category = "HW", DisplayName = "Scan (сканер)")]
public sealed class ScanBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "HW.Scan";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "scanner": { "type": "string", "title": "Сканер (выражение)" },
            "dpi": { "type": "integer", "default": 300, "title": "Разрешение" },
            "colorMode": { "type": "string", "default": "color", "enum": ["color", "gray", "bw"] },
            "format": { "type": "string", "default": "png", "enum": ["png", "jpg", "tiff"] }
          },
          "required": ["scanner"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var hw = ctx.Hardware
            ?? throw new InvalidOperationException(
                "HW.Scan: аппаратура не настроена (IHardwareGateway не зарегистрирован)");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());

        var scan = await hw.ScanAsync(new ScanRequest(
            Scanner: Engine.Interpolate(ctx.Config.Get<string>("scanner")
                ?? throw new InvalidOperationException("HW.Scan: config.scanner обязателен"), ectx),
            Dpi: Math.Max(50, ctx.Config.Get<int?>("dpi") ?? 300),
            ColorMode: ctx.Config.Get<string>("colorMode") ?? "color",
            Format: ctx.Config.Get<string>("format") ?? "png"), ct);

        var format = ctx.Config.Get<string>("format") ?? "png";
        var fileRef = await ctx.Binary.PutAsync(
            new MemoryStream(scan.Image), $"image/{format}", ct);
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject
            {
                ["fileRef"] = fileRef,
                ["scanner"] = scan.Scanner,
                ["pages"] = scan.Pages,
                ["sizeBytes"] = scan.Image.Length,
            }),
        ]});
    }
}

/// <summary>HW-08 BarcodeRead: ввод со сканера штрихкодов.</summary>
[Block("HW.BarcodeRead", "1.0.0", Category = "HW", DisplayName = "BarcodeRead (штрихкод)")]
public sealed class BarcodeReadBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "HW.BarcodeRead";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "scanner": { "type": "string", "title": "Сканер (выражение; пусто — первый)" },
            "timeoutMs": { "type": "integer", "default": 5000, "title": "Ожидание, мс" },
            "expectedCode": { "type": "string", "title": "Код для симулятора/сертификации" }
          }
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var hw = ctx.Hardware
            ?? throw new InvalidOperationException(
                "HW.BarcodeRead: аппаратура не настроена (IHardwareGateway не зарегистрирован)");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());

        var scan = await hw.BarcodeReadAsync(new BarcodeRequest(
            Scanner: Engine.Interpolate(ctx.Config.Get<string>("scanner") ?? "", ectx),
            TimeoutMs: Math.Max(1, ctx.Config.Get<int?>("timeoutMs") ?? 5000),
            ExpectedCode: ctx.Config.Get<string>("expectedCode")), ct);

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject
            {
                ["code"] = scan.Code,
                ["symbology"] = scan.Symbology,
                ["at"] = DateTimeOffset.UtcNow,
            }),
        ]});
    }
}

/// <summary>HW-09 CameraCapture: снимок с камеры — изображение в IBinaryStore.</summary>
[Block("HW.CameraCapture", "1.0.0", Category = "HW", DisplayName = "CameraCapture (камера)")]
public sealed class CameraCaptureBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "HW.CameraCapture";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "camera": { "type": "string", "title": "Камера (выражение; пусто — первая)" },
            "width": { "type": "integer", "default": 1280, "minimum": 16 },
            "height": { "type": "integer", "default": 720, "minimum": 16 },
            "format": { "type": "string", "default": "png", "enum": ["png", "jpg"] }
          }
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var hw = ctx.Hardware
            ?? throw new InvalidOperationException(
                "HW.CameraCapture: аппаратура не настроена (IHardwareGateway не зарегистрирован)");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());

        var shot = await hw.CameraCaptureAsync(new CameraRequest(
            Camera: Engine.Interpolate(ctx.Config.Get<string>("camera") ?? "", ectx),
            Width: Math.Max(16, ctx.Config.Get<int?>("width") ?? 1280),
            Height: Math.Max(16, ctx.Config.Get<int?>("height") ?? 720),
            Format: ctx.Config.Get<string>("format") ?? "png"), ct);

        var format = ctx.Config.Get<string>("format") ?? "png";
        var fileRef = await ctx.Binary.PutAsync(
            new MemoryStream(shot.Image), $"image/{format}", ct);
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject
            {
                ["fileRef"] = fileRef,
                ["camera"] = shot.Camera,
                ["width"] = shot.Width,
                ["height"] = shot.Height,
                ["sizeBytes"] = shot.Image.Length,
            }),
        ]});
    }
}

/// <summary>HW-10 SmartCard: чтение смарт-карты/ридера (ATR / данные).</summary>
[Block("HW.SmartCard", "1.0.0", Category = "HW", DisplayName = "SmartCard (смарт-карта)")]
public sealed class SmartCardBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "HW.SmartCard";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "reader": { "type": "string", "title": "Ридер (выражение; пусто — первый)" },
            "action": { "type": "string", "default": "atr", "enum": ["atr", "data"] },
            "timeoutMs": { "type": "integer", "default": 3000, "title": "Таймаут, мс" }
          }
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var hw = ctx.Hardware
            ?? throw new InvalidOperationException(
                "HW.SmartCard: аппаратура не настроена (IHardwareGateway не зарегистрирован)");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());

        var card = await hw.SmartCardAsync(new SmartCardRequest(
            Reader: Engine.Interpolate(ctx.Config.Get<string>("reader") ?? "", ectx),
            Action: ctx.Config.Get<string>("action") ?? "atr",
            TimeoutMs: Math.Max(1, ctx.Config.Get<int?>("timeoutMs") ?? 3000)), ct);

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject
            {
                ["reader"] = card.Reader,
                ["atr"] = card.Atr,
                ["data"] = card.Data,
            }),
        ]});
    }
}
