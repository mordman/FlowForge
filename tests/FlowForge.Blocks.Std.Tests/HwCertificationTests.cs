using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M4.1 — hardware certification report (§17): сертификация HW-01..10
/// реальным прогоном блоков против симулятора. FF_GEN_HW_CERT=1 — записать
/// артефакт artifacts/hw-certification.json (проверяется CI-скриптом).</summary>
public sealed class HwCertificationTests
{
    private sealed class CertBinaryStore : IBinaryStore
    {
        public Task<string> PutAsync(Stream stream, string? contentType, CancellationToken ct)
            => Task.FromResult($"bin-cert-{Guid.NewGuid():N}"[..16]);

        public Task<Stream> GetAsync(string reference, CancellationToken ct)
            => throw new NotSupportedException();

        public Task DeleteAsync(string reference, CancellationToken ct) => Task.CompletedTask;
    }

    private static async Task<JsonObject> RunAllAsync()
    {
        var hw = new SimulatedHardwareGateway();
        var binary = new CertBinaryStore();
        BlockContext Ctx(JsonObject config)
            => TestBlocks.Ctx(config, binary: binary, hardware: hw);

        var blocks = new (string Id, string Type, IBlock Block, JsonObject Config)[]
        {
            ("HW-01", "HW.PrintFile", new PrintFileBlock(), new JsonObject
            { ["printer"] = "HP LaserJet 4200", ["fileRef"] = "bin-1", ["copies"] = 2 }),
            ("HW-02", "HW.PrinterInfo", new PrinterInfoBlock(), []),
            ("HW-03", "HW.UsbList", new UsbListBlock(), []),
            ("HW-04", "HW.UsbBulk", new UsbBulkBlock(), new JsonObject
            { ["vendorId"] = "04A9", ["productId"] = "1900", ["writeHex"] = "01", ["readLength"] = 8 }),
            ("HW-05", "HW.UsbHid", new UsbHidBlock(), new JsonObject
            { ["vendorId"] = "072F", ["productId"] = "2200", ["reportHex"] = "00A1" }),
            ("HW-06", "HW.SerialPort", new SerialPortBlock(), new JsonObject
            { ["port"] = "COM3", ["data"] = "AT" }),
            ("HW-07", "HW.Scan", new ScanBlock(), new JsonObject
            { ["scanner"] = "Canon DR-C225", ["dpi"] = 300 }),
            ("HW-08", "HW.BarcodeRead", new BarcodeReadBlock(), new JsonObject
            { ["scanner"] = "Zebra DS2278", ["expectedCode"] = "4600123456789" }),
            ("HW-09", "HW.CameraCapture", new CameraCaptureBlock(), new JsonObject
            { ["camera"] = "Front 1080p", ["width"] = 320, ["height"] = 240 }),
            ("HW-10", "HW.SmartCard", new SmartCardBlock(), new JsonObject
            { ["reader"] = "ACS ACR122U", ["action"] = "atr" }),
        };

        var entries = new JsonArray();
        foreach (var (id, type, block, config) in blocks)
        {
            Exception? error = null;
            try
            {
                var result = await block.ExecuteAsync(Ctx(config), CancellationToken.None);
                var items = result.Ports.GetValueOrDefault("main") ?? [];
                if (items.Count == 0)
                    error = new InvalidOperationException("пустой выход main");
            }
            catch (Exception ex)
            {
                error = ex;
            }
            entries.Add(new JsonObject
            {
                ["id"] = id,
                ["type"] = type,
                ["version"] = block.Version,
                ["gateway"] = "SimulatedHardwareGateway",
                ["passed"] = error is null,
                ["error"] = error?.Message,
            });
        }
        return new JsonObject
        {
            ["generatedAt"] = DateTimeOffset.UtcNow,
            ["environment"] = "simulator",
            ["passed"] = entries.All(e => (bool)e!["passed"]!),
            ["blocks"] = entries,
        };
    }

    [Fact]
    public async Task All_ten_hw_blocks_pass_certification_against_simulator()
    {
        var report = await RunAllAsync();
        var blocks = report["blocks"]!.AsArray();

        Assert.Equal(10, blocks.Count);
        Assert.All(blocks, entry => Assert.True((bool)entry!["passed"]!,
            $"{(string?)entry!["id"]!}: {(string?)entry!["error"]}"));
        Assert.True((bool)report["passed"]!);

        // опциональная запись артефакта (локальная генерация; CI — валидирует коммит)
        if (Environment.GetEnvironmentVariable("FF_GEN_HW_CERT") == "1")
        {
            var path = Path.Combine(
                Directory.GetCurrentDirectory().Split("tests" + Path.DirectorySeparatorChar)[0]
                    is { Length: > 0 } root ? Path.Combine(root, "artifacts") : "artifacts",
                "hw-certification.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path,
                report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
