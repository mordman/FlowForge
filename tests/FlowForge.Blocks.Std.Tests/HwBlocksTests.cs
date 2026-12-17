using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Blocks.Std.Tests;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M4.1 — HW-группа 10/10 L2 против SimulatedHardwareGateway (§4 каталога).</summary>
public sealed class HwBlocksTests
{
    private sealed class CapturingBinaryStore : IBinaryStore
    {
        public readonly List<(string Ref, int Size)> Saved = [];

        public Task<string> PutAsync(Stream stream, string? contentType, CancellationToken ct)
        {
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var reference = $"bin-{Guid.NewGuid():N}"[..16];
            Saved.Add((reference, (int)ms.Length));
            return Task.FromResult(reference);
        }

        public Task<Stream> GetAsync(string reference, CancellationToken ct)
            => throw new NotSupportedException();

        public Task DeleteAsync(string reference, CancellationToken ct) => Task.CompletedTask;
    }

    private static BlockContext Ctx(JsonObject? config = null, IBinaryStore? binary = null)
        => TestBlocks.Ctx(config, binary: binary, hardware: new SimulatedHardwareGateway());

    [Fact]
    public async Task PrintFile_prints_copies_via_simulator()
    {
        var result = await new PrintFileBlock().ExecuteAsync(Ctx(new JsonObject
        {
            ["printer"] = "HP LaserJet 4200",
            ["fileRef"] = "bin-doc-1",
            ["copies"] = 2,
            ["duplex"] = true,
            ["tray"] = "tray-2",
        }), CancellationToken.None);

        var job = result.Ports["main"].Single().Json;
        Assert.StartsWith("job-", (string?)job["jobId"]!);
        Assert.Equal("HP LaserJet 4200", (string?)job["printer"]!);
        Assert.Equal("printed", (string?)job["status"]!);
        Assert.Equal(2, (int)job["copies"]!);
        Assert.Equal("tray-2", (string?)job["tray"]!);
    }

    [Fact]
    public async Task PrintFile_unknown_or_offline_printer_fails_clearly()
    {
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            new PrintFileBlock().ExecuteAsync(Ctx(new JsonObject
            { ["printer"] = "Nope", ["fileRef"] = "bin-1" }), CancellationToken.None));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new PrintFileBlock().ExecuteAsync(Ctx(new JsonObject
            { ["printer"] = "Epson FX-890", ["fileRef"] = "bin-1" }), CancellationToken.None));
    }

    [Fact]
    public async Task PrinterInfo_lists_simulated_printers()
    {
        var result = await new PrinterInfoBlock().ExecuteAsync(Ctx(), CancellationToken.None);

        var printers = result.Ports["main"];
        Assert.Equal(3, printers.Count);
        var hp = printers.Single(p => (string?)p.Json["name"]! == "HP LaserJet 4200").Json;
        Assert.Equal("ready", (string?)hp["status"]!);
        Assert.Equal(3, (int)hp["queueJobs"]!);
        Assert.Contains(printers, p => (bool)p.Json["isDefault"]!);
    }

    [Fact]
    public async Task UsbList_enumerates_vid_pid()
    {
        var result = await new UsbListBlock().ExecuteAsync(Ctx(), CancellationToken.None);

        var devices = result.Ports["main"];
        Assert.Equal(3, devices.Count);
        Assert.Contains(devices, d =>
            (string?)d.Json["vendorId"]! == "04A9" && (string?)d.Json["productId"]! == "1900");
        Assert.Contains(devices, d => (string?)d.Json["deviceClass"]! == "smartcard");
    }

    [Fact]
    public async Task UsbBulk_writes_and_reads()
    {
        var result = await new UsbBulkBlock().ExecuteAsync(Ctx(new JsonObject
        {
            ["vendorId"] = "04A9", ["productId"] = "1900",
            ["writeHex"] = "0102A3", ["readLength"] = 4,
        }), CancellationToken.None);

        var transfer = result.Ports["main"].Single().Json;
        Assert.Equal(3, (int)transfer["bytesWritten"]!);
        Assert.Equal(8, ((string?)transfer["readHex"]!).Length);   // 4 байта hex
    }

    [Fact]
    public async Task UsbBulk_unknown_device_rejected()
        => await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            new UsbBulkBlock().ExecuteAsync(Ctx(new JsonObject
            { ["vendorId"] = "FFFF", ["productId"] = "0001" }), CancellationToken.None));

    [Fact]
    public async Task UsbHid_loops_report_back()
    {
        var result = await new UsbHidBlock().ExecuteAsync(Ctx(new JsonObject
        {
            ["vendorId"] = "072F", ["productId"] = "2200", ["reportHex"] = "00A1B2C3",
        }), CancellationToken.None);

        var report = result.Ports["main"].Single().Json;
        Assert.Equal(4, (int)report["bytesTransferred"]!);
        Assert.Equal("00a1b2c3", (string?)report["reportInHex"]!);
    }

    [Fact]
    public async Task SerialPort_echoes_data()
    {
        var result = await new SerialPortBlock().ExecuteAsync(Ctx(new JsonObject
        { ["port"] = "COM3", ["data"] = "AT+CSQ" }), CancellationToken.None);

        var data = result.Ports["main"].Single().Json;
        Assert.Equal("COM3", (string?)data["port"]!);
        Assert.Equal("AT+CSQ", (string?)data["data"]!);
        Assert.Equal(6, (int)data["bytes"]!);

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            new SerialPortBlock().ExecuteAsync(Ctx(new JsonObject
            { ["port"] = "COM9" }), CancellationToken.None));
    }

    [Fact]
    public async Task Scan_stores_image_in_binary_store()
    {
        var binary = new CapturingBinaryStore();
        var result = await new ScanBlock().ExecuteAsync(
            Ctx(new JsonObject { ["scanner"] = "Canon DR-C225", ["dpi"] = 300 }, binary),
            CancellationToken.None);

        var scan = result.Ports["main"].Single().Json;
        Assert.Equal(1, (int)scan["pages"]!);
        Assert.Equal(240, (int)scan["sizeBytes"]!);            // 300/10*8 — детерминированно
        Assert.Equal((string?)scan["fileRef"]!, binary.Saved.Single().Ref);
        Assert.Equal(240, binary.Saved.Single().Size);
    }

    [Fact]
    public async Task BarcodeRead_returns_code()
    {
        var result = await new BarcodeReadBlock().ExecuteAsync(Ctx(new JsonObject
        {
            ["scanner"] = "Zebra DS2278",
            ["expectedCode"] = "4600701234567",
        }), CancellationToken.None);

        var scan = result.Ports["main"].Single().Json;
        Assert.Equal("4600701234567", (string?)scan["code"]!);
        Assert.Equal("EAN-13", (string?)scan["symbology"]!);
    }

    [Fact]
    public async Task CameraCapture_stores_snapshot()
    {
        var binary = new CapturingBinaryStore();
        var result = await new CameraCaptureBlock().ExecuteAsync(
            Ctx(new JsonObject { ["camera"] = "Front 1080p", ["width"] = 320, ["height"] = 240 }, binary),
            CancellationToken.None);

        var shot = result.Ports["main"].Single().Json;
        Assert.Equal(320, (int)shot["width"]!);
        Assert.Equal(240, (int)shot["height"]!);
        Assert.Equal(76, (int)shot["sizeBytes"]!);              // 320*240/1000
        Assert.Equal((string?)shot["fileRef"]!, binary.Saved.Single().Ref);
    }

    [Fact]
    public async Task SmartCard_reads_atr_and_data()
    {
        var atr = (await new SmartCardBlock().ExecuteAsync(Ctx(new JsonObject
        { ["reader"] = "ACS ACR122U", ["action"] = "atr" }), CancellationToken.None)
            ).Ports["main"].Single().Json;
        Assert.Equal("ACS ACR122U", (string?)atr["reader"]!);
        Assert.Equal("3B8F80018031804500637400", (string?)atr["atr"]!);
        Assert.Equal("", (string?)atr["data"]!);

        var data = (await new SmartCardBlock().ExecuteAsync(Ctx(new JsonObject
        { ["reader"] = "ACS ACR122U", ["action"] = "data" }), CancellationToken.None)
            ).Ports["main"].Single().Json;
        Assert.Equal("000102030405060708090A0B0C", (string?)data["data"]!);
    }

    [Fact]
    public async Task Hardware_not_configured_fails_for_every_block()
    {
        foreach (var block in new IBlock[]
        {
            new PrintFileBlock(), new PrinterInfoBlock(), new UsbListBlock(), new UsbBulkBlock(),
            new UsbHidBlock(), new SerialPortBlock(), new ScanBlock(), new BarcodeReadBlock(),
            new CameraCaptureBlock(), new SmartCardBlock(),
        })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => block.ExecuteAsync(TestBlocks.Ctx([]), CancellationToken.None));
        }
    }
}
