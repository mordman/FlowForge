using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Blocks.Std.Tests;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M5.1c — SEC 7 + OPS 3 (§4.17/§4.19).</summary>
public sealed class SecOpsBlocksTests
{
    private sealed class FakeVault : IVaultClient
    {
        public Task<VaultSecret> GetSecretAsync(string path, CancellationToken ct = default)
            => Task.FromResult(new VaultSecret(path, new Dictionary<string, string>
            {
                ["value"] = $"secret-of-{path}",
                ["login"] = "svc-account",
            }));
    }

    private sealed class RecordingMetrics : IMetricsRecorder
    {
        public readonly List<string> Names = [];
        public JsonObject SnapshotJson = [];

        public void Increment(string name, double delta = 1, IReadOnlyDictionary<string, string>? tags = null)
            => Names.Add($"{name}:+{delta}");

        public void Gauge(string name, double value, IReadOnlyDictionary<string, string>? tags = null)
            => Names.Add($"{name}:={value}");

        public void Observe(string name, double value, IReadOnlyDictionary<string, string>? tags = null)
            => Names.Add($"{name}:{value}");

        public JsonObject Snapshot() => SnapshotJson;
    }

    private static Item J(string json) => new(TestBlocks.Json(json));

    [Fact]
    public async Task Hash_produces_sha256_and_hmac()
    {
        var result = await new HashBlock().ExecuteAsync(TestBlocks.Ctx(new JsonObject
        { ["data"] = "данные" }, items: [J("{}")]), CancellationToken.None);
        var hash = (string?)result.Ports["main"].Single().Json["hash"]!;
        Assert.Equal(64, hash!.Length);
        Assert.Equal("sha256", (string?)result.Ports["main"].Single().Json["hashAlgorithm"]!);

        var hmac = await new HashBlock().ExecuteAsync(TestBlocks.Ctx(new JsonObject
        { ["data"] = "данные", ["hmacKey"] = "ключ", ["algorithm"] = "sha512" },
            items: [J("{}")]), CancellationToken.None);
        Assert.Equal(128, ((string?)hmac.Ports["main"].Single().Json["hash"]!).Length);
        Assert.Equal("hmac-sha512", (string?)hmac.Ports["main"].Single().Json["hashAlgorithm"]!);
    }

    [Fact]
    public async Task Aes_roundtrip_and_wrong_key_fail()
    {
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var item = J($$"""{ "aesKey": "{{key}}", "note": "исходные данные" }""");
        var ctx = TestBlocks.Ctx(new JsonObject { ["data"] = "конфиденциально" }, items: [item]);

        var encrypted = await new AesEncryptBlock().ExecuteAsync(ctx, CancellationToken.None);
        var cipher = (string?)encrypted.Ports["main"].Single().Json["cipher"]!;
        Assert.NotEqual("конфиденциально", cipher);

        var decryptCtx = TestBlocks.Ctx(new JsonObject
        { ["sourceField"] = "cipher", ["targetField"] = "plain" },
            items: [encrypted.Ports["main"].Single()]);
        var decrypted = await new AesDecryptBlock().ExecuteAsync(decryptCtx, CancellationToken.None);
        Assert.Equal("конфиденциально",
            (string?)decrypted.Ports["main"].Single().Json["plain"]!);

        // неверный ключ — ясная ошибка
        var badKeyItem = J($$"""{ "aesKey": "{{Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}}", "cipher": "{{cipher}}" }""");
        var badCtx = TestBlocks.Ctx(new JsonObject { ["sourceField"] = "cipher" }, items: [badKeyItem]);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new AesDecryptBlock().ExecuteAsync(badCtx, CancellationToken.None));
    }

    [Fact]
    public async Task Rsa_sign_and_verify_with_tamper_detection()
    {
        using var rsa = RSA.Create(2048);
        var privatePem = rsa.ExportPkcs8PrivateKeyPem();
        var publicPem = rsa.ExportSubjectPublicKeyInfoPem();
        var item = J($$"""
            { "rsaPrivatePem": {{System.Text.Json.JsonSerializer.Serialize(privatePem)}},
              "rsaPublicPem": {{System.Text.Json.JsonSerializer.Serialize(publicPem)}} }
            """);

        var signed = await new RsaSignBlock().ExecuteAsync(TestBlocks.Ctx(
            new JsonObject { ["data"] = "платёж №7" }, items: [item]), CancellationToken.None);
        var signature = (string?)signed.Ports["main"].Single().Json["signature"]!;
        Assert.NotEmpty(signature);

        var verifyItem = new Item(signed.Ports["main"].Single().Json.DeepClone().AsObject());
        var verified = await new RsaVerifyBlock().ExecuteAsync(TestBlocks.Ctx(
            new JsonObject { ["data"] = "платёж №7" }, items: [verifyItem]), CancellationToken.None);
        Assert.True((bool)verified.Ports["main"].Single().Json["signatureValid"]!);

        // подмена данных → подпись недействительна
        var tampered = await new RsaVerifyBlock().ExecuteAsync(TestBlocks.Ctx(
            new JsonObject { ["data"] = "платёж №8" }, items: [verifyItem]), CancellationToken.None);
        Assert.False((bool)tampered.Ports["main"].Single().Json["signatureValid"]!);
    }

    [Fact]
    public async Task GetSecret_redacts_items_and_sets_runtime_var()
    {
        // B1 (аудит 2026-12-29): значение секрета не сериализуется в outputs — только
        // редакт-маркер в item и значение в runtime-переменную targetField ($vars.secret)
        var vars = new VariableScope();
        var block = new GetSecretBlock(new FakeVault());
        var result = await block.ExecuteAsync(TestBlocks.Ctx(new JsonObject
        { ["path"] = "payments/api-key", ["field"] = "value" },
            items: [J("""{ "order": 1 }"""), J("""{ "order": 2 }""")], vars), CancellationToken.None);

        Assert.Equal(2, result.Ports["main"].Count);
        Assert.Equal("[REDACTED:secret]",
            (string?)result.Ports["main"][0].Json["secret"]!);
        Assert.Equal(1, (int)result.Ports["main"][0].Json["order"]!);
        Assert.True(vars.TryGet("secret", out var secret));
        Assert.Equal("secret-of-payments/api-key", secret);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => block.ExecuteAsync(
            TestBlocks.Ctx(new JsonObject { ["path"] = "x", ["field"] = "нет" },
                items: [J("{}")]), CancellationToken.None));
    }

    [Fact]
    public void MaskData_masks_known_kinds()
    {
        Assert.Equal("a***@example.ru", MaskDataBlock.Mask("anna@example.ru", false, []));
        Assert.Equal("a***@example.ru", MaskDataBlock.Mask("anna@example.ru", false, []));
        var phone = MaskDataBlock.Mask("+79001234567", false, []);
        Assert.Equal("+79***67", phone);
        var inn = MaskDataBlock.Mask("7707083893", false, []);
        Assert.Equal("770***93", inn);   // числовые ИД: 3 первых + *** + 2 последних
        Assert.Equal("****", MaskDataBlock.Mask("2026", true, []));

        var custom = MaskDataBlock.Mask("AB-1234-CD", false,
            [(JsonObject)System.Text.Json.JsonSerializer.SerializeToNode(
                new { pattern = @"\d{4}", replacement = "XXXX" })!]);
        Assert.Equal("AB-XXXX-CD", custom);
    }

    [Fact]
    public async Task Metric_records_counter_gauge_histogram()
    {
        var metrics = new RecordingMetrics();
        var block = new MetricBlock(metrics);

        await block.ExecuteAsync(TestBlocks.Ctx(new JsonObject
        { ["name"] = "orders.processed", ["kind"] = "counter" }), CancellationToken.None);
        await block.ExecuteAsync(TestBlocks.Ctx(new JsonObject
        { ["name"] = "queue.depth", ["kind"] = "gauge", ["value"] = 7 }), CancellationToken.None);
        await block.ExecuteAsync(TestBlocks.Ctx(new JsonObject
        { ["name"] = "step.duration", ["kind"] = "histogram", ["value"] = 42 }), CancellationToken.None);

        Assert.Equal(
        [
            "orders.processed:+1",
            "queue.depth:=7",
            "step.duration:42",
        ], metrics.Names);
    }

    private sealed class HealthHttp : FlowForge.Blocks.IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new HealthHandler());

        private sealed class HealthHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
                => Task.FromResult(request.RequestUri?.AbsolutePath == "/ok"
                    ? new HttpResponseMessage(HttpStatusCode.OK)
                    : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    [Fact]
    public async Task HealthCheck_http_routes_by_health()
    {
        var block = new HealthCheckBlock();
        var healthy = await block.ExecuteAsync(TestBlocks.Ctx(
            new JsonObject { ["target"] = "http://ops/ok" }, http: new HealthHttp()),
            CancellationToken.None);
        Assert.Single(healthy.Ports["healthy"]);
        Assert.Equal(0, healthy.Ports["unhealthy"].Count);
        Assert.True((bool)healthy.Ports["healthy"].Single().Json["healthy"]!);
        Assert.Equal("HTTP 200", (string?)healthy.Ports["healthy"].Single().Json["detail"]!);

        var down = await block.ExecuteAsync(TestBlocks.Ctx(
            new JsonObject { ["target"] = "http://ops/down" }, http: new HealthHttp()),
            CancellationToken.None);
        Assert.Single(down.Ports["unhealthy"]);
        Assert.Equal(0, down.Ports["healthy"].Count);
    }

    private sealed class AlertHttp : FlowForge.Blocks.IHttpClientFactory
    {
        public System.Net.Http.HttpRequestMessage? Last { get; private set; }
        public string? LastBody { get; private set; }

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(AlertHttp owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                owner.Last = request;
                owner.LastBody = request.Content is null ? null
                    : await request.Content.ReadAsStringAsync(ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
        }
    }

    [Fact]
    public async Task OpsAlert_posts_severity_and_run()
    {
        var http = new AlertHttp();
        var result = await new OpsAlertBlock().ExecuteAsync(TestBlocks.Ctx(new JsonObject
        {
            ["webhook"] = "http://duty/hook",
            ["severity"] = "critical",
            ["message"] = "очередь растёт",
        }, http: http), CancellationToken.None);

        Assert.True((bool)result.Ports["main"].Single().Json["alerted"]!);
        Assert.Equal("critical", (string?)result.Ports["main"].Single().Json["severity"]!);
        var payload = JsonNode.Parse(http.LastBody!)!.AsObject();
        Assert.Equal("critical", (string?)payload["severity"]!);
        Assert.Equal("очередь растёт", (string?)payload["message"]!);
        Assert.Equal("run-1", (string?)payload["runId"]!);   // из TestBlocks.Ctx
    }
}
