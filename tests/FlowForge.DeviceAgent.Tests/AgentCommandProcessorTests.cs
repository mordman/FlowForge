using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.DeviceAgent;
using Xunit;

namespace FlowForge.DeviceAgent.Tests;

/// <summary>M4.2 — агентский процессор: дедуп commandId, оффлайн-буфер, досылка.</summary>
public sealed class AgentCommandProcessorTests
{
    private sealed class CountingDriver : IHardwareGateway
    {
        public int Prints;

        public Task<IReadOnlyList<SimPrinter>> ListPrintersAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SimPrinter>>([]);

        public Task<PrintJob> PrintAsync(PrintRequest request, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Prints);
            return Task.FromResult(new PrintJob("job-1", request.Printer, "printed", request.Copies));
        }

        public Task<IReadOnlyList<SimUsbDevice>> ListUsbAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SimUsbDevice>>([]);

        public Task<UsbTransfer> UsbBulkAsync(UsbRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<HidReport> UsbHidAsync(HidRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<SerialData> SerialAsync(SerialRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<ScanResult> ScanAsync(ScanRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<BarcodeScan> BarcodeReadAsync(BarcodeRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<CaptureResult> CameraCaptureAsync(CameraRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<SmartCardData> SmartCardAsync(SmartCardRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private static HardwareCommand PrintCommand(string commandId = "cmd-1") => new(
        commandId, HardwareCommandKinds.Print,
        JsonNode.Parse(
            """{ "printer": "HP LaserJet 4200", "fileRef": "bin-1", "raw": false, "duplex": false, "copies": 2, "tray": null }""")!
            .AsObject(),
        DateTimeOffset.UtcNow);

    [Fact]
    public async Task Duplicate_command_is_executed_once()
    {
        var driver = new CountingDriver();
        var processor = new AgentCommandProcessor(driver);
        var sent = new List<HardwareCommandResult>();
        Task<bool> Send(HardwareCommandResult r) { sent.Add(r); return Task.FromResult(true); }

        await processor.HandleAsync(PrintCommand(), Send);
        await processor.HandleAsync(PrintCommand(), Send);   // повторная доставка

        Assert.Equal(1, driver.Prints);   // дедуп по commandId
        Assert.Single(sent);
        Assert.True(sent[0].Ok);
        Assert.Equal("job-1", (string?)sent[0].Data!["jobId"]!);
    }

    [Fact]
    public async Task Offline_results_are_buffered_and_flushed_on_reconnect()
    {
        var driver = new CountingDriver();
        var processor = new AgentCommandProcessor(driver);
        var online = false;
        var sent = new List<HardwareCommandResult>();
        Task<bool> Send(HardwareCommandResult r)
        {
            if (!online) return Task.FromResult(false);
            sent.Add(r);
            return Task.FromResult(true);
        }

        await processor.HandleAsync(PrintCommand("cmd-1"), Send);   // оффлайн
        await processor.HandleAsync(PrintCommand("cmd-2"), Send);
        Assert.Equal(2, processor.Buffered);
        Assert.Empty(sent);

        online = true;   // реконнект
        await processor.FlushAsync(Send);
        Assert.Equal(0, processor.Buffered);
        Assert.Equal(2, sent.Count);   // досылка в порядке
        Assert.Equal(["cmd-1", "cmd-2"], sent.Select(r => r.CommandId));

        await processor.FlushAsync(Send);   // повторный flush — уже пусто
        Assert.Equal(2, sent.Count);
    }

    [Fact]
    public async Task Flush_stops_at_first_failure_keeping_buffer()
    {
        var driver = new CountingDriver();
        var processor = new AgentCommandProcessor(driver);
        var attempts = 0;
        Task<bool> Send(HardwareCommandResult _)
        {
            attempts++;
            return Task.FromResult(attempts > 1);   // первый не уходит, второй уходит
        }

        await processor.HandleAsync(PrintCommand("cmd-1"), _ => Task.FromResult(false));
        await processor.HandleAsync(PrintCommand("cmd-2"), _ => Task.FromResult(false));
        await processor.FlushAsync(Send);

        Assert.Equal(2, processor.Buffered);   // первый провалился — оба на месте
    }

    [Fact]
    public async Task Unknown_kind_and_driver_errors_return_failed_result()
    {
        var processor = new AgentCommandProcessor(new CountingDriver());

        var unknown = await HardwareCommandRunner.RunAsync(
            new CountingDriver(),
            new HardwareCommand("cmd-x", "что-то", new JsonObject(), DateTimeOffset.UtcNow),
            CancellationToken.None);
        Assert.False(unknown.Ok);
        Assert.Contains("неизвестный вид команды", unknown.Error!);

        var serial = await HardwareCommandRunner.RunAsync(
            new CountingDriver(),
            new HardwareCommand("cmd-y", HardwareCommandKinds.Serial, new JsonObject(), DateTimeOffset.UtcNow),
            CancellationToken.None);
        Assert.False(serial.Ok);   // драйвер не поддерживает — ошибка, не крэш агента
    }
}
