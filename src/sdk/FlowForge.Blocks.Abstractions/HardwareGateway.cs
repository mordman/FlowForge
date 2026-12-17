using System.Collections.Concurrent;

namespace FlowForge.Blocks;

/// <summary>Состояние принтера (HW-02): имя, статус, глубина очереди.</summary>
public sealed record SimPrinter(string Name, string Status, int QueueJobs, bool IsDefault);

/// <summary>Задание печати (HW-01): принтер, сырой/обычный режим, копии.</summary>
public sealed record PrintRequest(
    string Printer, string FileRef, bool Raw, bool Duplex, int Copies, string? Tray);

/// <summary>Результат постановки задания печати (HW-01).</summary>
public sealed record PrintJob(string JobId, string Printer, string Status, int Copies);

/// <summary>USB-устройство (HW-03): VID/PID, серийник, класс.</summary>
public sealed record SimUsbDevice(
    string VendorId, string ProductId, string? Serial, string Description, string DeviceClass);

/// <summary>Bulk-обмен USB (HW-04): запись байтов + чтение до readLength.</summary>
public sealed record UsbRequest(
    string VendorId, string ProductId, byte[] Write, int ReadLength, int TimeoutMs);

/// <summary>Результат bulk-обмена (HW-04).</summary>
public sealed record UsbTransfer(int BytesWritten, byte[] Read);

/// <summary>HID-обмен (HW-05): выходной отчёт + ожидание входного.</summary>
public sealed record HidRequest(string VendorId, string ProductId, byte[] ReportOut, int TimeoutMs);

/// <summary>Результат HID-обмена (HW-05).</summary>
public sealed record HidReport(int BytesTransferred, byte[] ReportIn);

/// <summary>COM-порт (HW-06): запись + чтение с таймаутом.</summary>
public sealed record SerialRequest(string Port, int BaudRate, string Data, int TimeoutMs);

/// <summary>Результат обмена по COM (HW-06).</summary>
public sealed record SerialData(string Port, string Data, int Bytes);

/// <summary>Сканирование (HW-07): DPI, режим, формат.</summary>
public sealed record ScanRequest(string Scanner, int Dpi, string ColorMode, string Format);

/// <summary>Результат сканирования (HW-07): страницы + байты изображения.</summary>
public sealed record ScanResult(string Scanner, int Pages, byte[] Image);

/// <summary>Чтение штрихкода (HW-08): симулятор возвращает expectedCode
/// (для dev/сертификации), иначе детерминированный EAN-13.</summary>
public sealed record BarcodeRequest(string Scanner, int TimeoutMs, string? ExpectedCode);

/// <summary>Считанный штрихкод (HW-08).</summary>
public sealed record BarcodeScan(string Code, string Symbology);

/// <summary>Снимок камеры (HW-09).</summary>
public sealed record CameraRequest(string Camera, int Width, int Height, string Format);

/// <summary>Результат снимка (HW-09): байты изображения.</summary>
public sealed record CaptureResult(string Camera, int Width, int Height, byte[] Image);

/// <summary>Смарт-карта (HW-10): action = atr | data.</summary>
public sealed record SmartCardRequest(string Reader, string Action, int TimeoutMs);

/// <summary>Результат чтения смарт-карты (HW-10): ATR + данные (hex).</summary>
public sealed record SmartCardData(string Reader, string Atr, string Data);

/// <summary>Порт доступа к аппаратуре (§8 ТЗ, M4): HW-блоки не трогают драйверы —
/// операции идут через шлюз. Реализации: SimulatedHardwareGateway (dev/тесты),
/// агентский шлюз (DeviceAgent, M4.2). Пропавший/null — блок падает явно.</summary>
public interface IHardwareGateway
{
    Task<IReadOnlyList<SimPrinter>> ListPrintersAsync(CancellationToken ct = default);
    Task<PrintJob> PrintAsync(PrintRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<SimUsbDevice>> ListUsbAsync(CancellationToken ct = default);
    Task<UsbTransfer> UsbBulkAsync(UsbRequest request, CancellationToken ct = default);
    Task<HidReport> UsbHidAsync(HidRequest request, CancellationToken ct = default);
    Task<SerialData> SerialAsync(SerialRequest request, CancellationToken ct = default);
    Task<ScanResult> ScanAsync(ScanRequest request, CancellationToken ct = default);
    Task<BarcodeScan> BarcodeReadAsync(BarcodeRequest request, CancellationToken ct = default);
    Task<CaptureResult> CameraCaptureAsync(CameraRequest request, CancellationToken ct = default);
    Task<SmartCardData> SmartCardAsync(SmartCardRequest request, CancellationToken ct = default);
}

/// <summary>Детерминированный симулятор аппаратуры (M4.1): 3 принтера, 3 USB-устройства,
/// COM-эхо, сканер/камера с воспроизводимыми байтами, сканер штрихкодов, смарт-рйдер.
/// Реальные драйверы (winspool/LibUsbDotNet/TWAIN) — за IHardwareGateway в DeviceAgent.</summary>
public sealed class SimulatedHardwareGateway : IHardwareGateway
{
    private static readonly SimPrinter[] Printers =
    [
        new("HP LaserJet 4200", "ready", 3, false),
        new("Microsoft Print to PDF", "ready", 0, true),
        new("Epson FX-890", "offline", 12, false),
    ];

    private static readonly SimUsbDevice[] UsbDevices =
    [
        new("04A9", "1900", "CNDX12345", "Canon DR-C225", "scanner"),
        new("04F9", "0042", "QL800-77", "Brother QL-800", "printer"),
        new("072F", "2200", "ACR122U-1", "ACS ACR122U", "smartcard"),
    ];

    private int _jobCounter;

    public Task<IReadOnlyList<SimPrinter>> ListPrintersAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<SimPrinter>>(Printers);
    }

    public Task<PrintJob> PrintAsync(PrintRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var printer = Printers.FirstOrDefault(p => p.Name == request.Printer)
            ?? throw new KeyNotFoundException(
                $"HW.PrintFile: принтер «{request.Printer}» не найден (доступно: {string.Join(", ", Printers.Select(p => p.Name))})");
        if (printer.Status != "ready")
            throw new InvalidOperationException(
                $"HW.PrintFile: принтер «{request.Printer}» не готов: {printer.Status}, очередь {printer.QueueJobs}");
        var job = new PrintJob(
            $"job-{Interlocked.Increment(ref _jobCounter):D6}", request.Printer,
            "printed", Math.Max(1, request.Copies));
        return Task.FromResult(job);
    }

    public Task<IReadOnlyList<SimUsbDevice>> ListUsbAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<SimUsbDevice>>(UsbDevices);
    }

    public Task<UsbTransfer> UsbBulkAsync(UsbRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        RequireUsb(request.VendorId, request.ProductId);
        var read = DeterministicBytes(Math.Max(0, request.ReadLength));
        return Task.FromResult(new UsbTransfer(request.Write.Length, read));
    }

    public Task<HidReport> UsbHidAsync(HidRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        RequireUsb(request.VendorId, request.ProductId);
        return Task.FromResult(new HidReport(request.ReportOut.Length, request.ReportOut.ToArray()));
    }

    public Task<SerialData> SerialAsync(SerialRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (request.Port != "COM3")
            throw new KeyNotFoundException($"HW.SerialPort: порт «{request.Port}» не найден (доступен: COM3)");
        return Task.FromResult(new SerialData(request.Port, request.Data, request.Data.Length));
    }

    public Task<ScanResult> ScanAsync(ScanRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var usb = UsbDevices.FirstOrDefault(d => d.Description == request.Scanner)
            ?? throw new KeyNotFoundException(
                $"HW.Scan: сканер «{request.Scanner}» не найден (доступен: Canon DR-C225)");
        var size = Math.Max(1, request.Dpi) / 10 * 8;   // детерминированный объём ~ DPI
        return Task.FromResult(new ScanResult(request.Scanner, 1, DeterministicBytes(size)));
    }

    public Task<BarcodeScan> BarcodeReadAsync(BarcodeRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (request.Scanner is { Length: > 0 } && request.Scanner != "Zebra DS2278")
            throw new KeyNotFoundException(
                $"HW.BarcodeRead: сканер «{request.Scanner}» не найден (доступен: Zebra DS2278)");
        return Task.FromResult(new BarcodeScan(
            request.ExpectedCode ?? "4600123456789", "EAN-13"));
    }

    public Task<CaptureResult> CameraCaptureAsync(CameraRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (request.Camera is { Length: > 0 } && request.Camera != "Front 1080p")
            throw new KeyNotFoundException(
                $"HW.CameraCapture: камера «{request.Camera}» не найдена (доступна: Front 1080p)");
        var size = Math.Max(1, request.Width * request.Height / 1000);
        return Task.FromResult(new CaptureResult(
            request.Camera is { Length: > 0 } ? request.Camera : "Front 1080p",
            request.Width, request.Height, DeterministicBytes(size)));
    }

    public Task<SmartCardData> SmartCardAsync(SmartCardRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var reader = UsbDevices.FirstOrDefault(
            d => d.DeviceClass == "smartcard" && (request.Reader is not { Length: > 0 } || d.Description == request.Reader))
            ?? throw new KeyNotFoundException(
                $"HW.SmartCard: ридер «{request.Reader}» не найден (доступен: ACS ACR122U)");
        return Task.FromResult(new SmartCardData(
            reader.Description, "3B8F80018031804500637400",
            request.Action == "data" ? "000102030405060708090A0B0C" : ""));
    }

    private static void RequireUsb(string vendorId, string productId)
    {
        if (!UsbDevices.Any(d => d.VendorId == vendorId && d.ProductId == productId))
            throw new KeyNotFoundException(
                $"USB-устройство {vendorId}:{productId} не найдено (доступно: {string.Join(", ", UsbDevices.Select(d => $"{d.VendorId}:{d.ProductId}"))})");
    }

    private static byte[] DeterministicBytes(int length)
    {
        var bytes = new byte[length];
        for (var i = 0; i < length; i++)
            bytes[i] = (byte)(i % 251 + 1);
        return bytes;
    }
}
