using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Gateway;
using Xunit;

namespace FlowForge.Gateway.Tests;

/// <summary>S6 (аудит 2026-12-29): BlockConfigSchemaValidator — реальная JSON-Schema
/// валидация конфига узла против схемы блока (подмножество draft 2020-12,
/// покрывающее схемы Blocks.Std).</summary>
public sealed class BlockConfigSchemaValidatorTests
{
    private static readonly NullPorts Ports = new();

    [Fact]
    public async Task валидный_конфиг_проходит()
    {
        var validator = Validator("""{ "type": "object", "properties": { "path": { "type": "string" }, "limit": { "type": "integer", "minimum": 1 } }, "required": [ "path" ] }""");
        var outcome = await validator.ValidateAsync(Ctx("""{ "path": "/tmp/x", "limit": 5 }"""), default);
        Assert.True(outcome.Valid, string.Join("; ", outcome.Errors));
    }

    [Fact]
    public async Task отсутствующее_обязательное_поле_пропадает_в_ошибках()
    {
        var validator = Validator("""{ "type": "object", "properties": { "path": { "type": "string" } }, "required": [ "path" ] }""");
        var outcome = await validator.ValidateAsync(Ctx("{}"), default);
        Assert.False(outcome.Valid);
        Assert.Contains(outcome.Errors, e => e.Contains("обязательное поле отсутствует"));
    }

    [Fact]
    public async Task неверный_тип_значения_отклоняется()
    {
        var validator = Validator("""{ "type": "object", "properties": { "limit": { "type": "integer" } } }""");
        var outcome = await validator.ValidateAsync(Ctx("""{ "limit": "пять" }"""), default);
        Assert.False(outcome.Valid);
        Assert.Contains(outcome.Errors, e => e.Contains("ожидается integer"));
    }

    [Fact]
    public async Task число_принимает_целое_подтип()
    {
        var validator = Validator("""{ "type": "object", "properties": { "ratio": { "type": "number", "minimum": 0 } } }""");
        var outcome = await validator.ValidateAsync(Ctx("""{ "ratio": 3 }"""), default);
        Assert.True(outcome.Valid, string.Join("; ", outcome.Errors));
    }

    [Fact]
    public async Task enum_несовпадение_отклоняется()
    {
        var validator = Validator("""{ "type": "object", "properties": { "mode": { "type": "string", "enum": [ "auto", "full" ] } } }""");
        var outcome = await validator.ValidateAsync(Ctx("""{ "mode": "half" }"""), default);
        Assert.False(outcome.Valid);
        Assert.Contains(outcome.Errors, e => e.Contains("enum"));
    }

    [Fact]
    public async Task minimum_нарушение_отклоняется()
    {
        var validator = Validator("""{ "type": "object", "properties": { "timeoutMs": { "type": "integer", "minimum": 1000 } } }""");
        var outcome = await validator.ValidateAsync(Ctx("""{ "timeoutMs": 100 }"""), default);
        Assert.False(outcome.Valid);
        Assert.Contains(outcome.Errors, e => e.Contains("minimum"));
    }

    [Fact]
    public async Task additionalProperties_false_ловит_лишнее_поле()
    {
        var validator = Validator("""{ "type": "object", "properties": { "path": { "type": "string" } }, "additionalProperties": false }""");
        var outcome = await validator.ValidateAsync(Ctx("""{ "path": "x", "extra": 1 }"""), default);
        Assert.False(outcome.Valid);
        Assert.Contains(outcome.Errors, e => e.Contains("additionalProperties"));
    }

    [Fact]
    public async Task вложенные_properties_проверяются_рекурсивно()
    {
        var validator = Validator("""{ "type": "object", "properties": { "connection": { "type": "object", "properties": { "port": { "type": "integer" } }, "required": [ "port" ] } } }""");
        var outcome = await validator.ValidateAsync(Ctx("""{ "connection": { "host": "db" } }"""), default);
        Assert.False(outcome.Valid);
        Assert.Contains(outcome.Errors, e => e.Contains("connection.port"));
    }

    [Fact]
    public async Task массив_items_и_minItems_проверяются()
    {
        var validator = Validator("""{ "type": "object", "properties": { "fields": { "type": "array", "minItems": 1, "items": { "type": "string" } } } }""");
        var badType = await validator.ValidateAsync(Ctx("""{ "fields": [ "a", 5 ] }"""), default);
        Assert.False(badType.Valid);
        Assert.Contains(badType.Errors, e => e.Contains("fields[1]"));

        var empty = await validator.ValidateAsync(Ctx("""{ "fields": [] }"""), default);
        Assert.False(empty.Valid);
        Assert.Contains(empty.Errors, e => e.Contains("minItems"));
    }

    [Fact]
    public async Task pattern_строки_проверяется()
    {
        var validator = Validator("""{ "type": "object", "properties": { "id": { "type": "string", "pattern": "^[A-Za-z0-9-]+$" } } }""");
        var outcome = await validator.ValidateAsync(Ctx("""{ "id": "wf 1!" }"""), default);
        Assert.False(outcome.Valid);
        Assert.Contains(outcome.Errors, e => e.Contains("pattern"));
    }

    [Fact]
    public async Task незарегистрированный_тип_блока_молчит_в的回答_реестра()
    {
        var validator = Validator("""{ "type": "object", "properties": { "x": { "type": "string" } }, "required": [ "x" ] }""");
        var outcome = await validator.ValidateAsync(Ctx("{}", blockType: "MISSING.Block"), default);
        Assert.True(outcome.Valid);   // реестр даст точную ошибку при Resolve
    }

    [Fact]
    public async Task anyOf_схема_не_валидируется_консервативно()
    {
        var validator = Validator("""{ "anyOf": [ { "type": "object" }, { "type": "string" } ] }""");
        var outcome = await validator.ValidateAsync(Ctx("""{ "что": "угодно" }""", blockType: "ANYOF.Block"), default);
        Assert.True(outcome.Valid);   // fail-open по незнакомым ключам
    }

    private static BlockConfigSchemaValidator Validator(params string[] schemas)
    {
        var blocks = schemas.Select((s, i) => new FakeBlock(
            i == 0 ? "TEST.Validator" : $"BLOCK{i}.Validator", JsonNode.Parse(s)!.AsObject()));
        return new BlockConfigSchemaValidator(new BlockRegistry([.. blocks]));
    }

    private static BlockContext Ctx(string configJson, string blockType = "TEST.Validator") => new(
        RunId: "run-test", BlockId: "node-1", TenantId: "t-test",
        Input: new Batch([]), Config: JsonNode.Parse(configJson)!.AsObject(),
        Vars: new VariableScope(), Credentials: Ports, Binary: Ports, Db: Ports, Http: Ports,
        Ct: CancellationToken.None, BlockType: blockType);

    private sealed class FakeBlock(string typeId, JsonObject schema) : IBlock
    {
        public string TypeId => typeId;
        public string Version => "1.0.0";
        public BlockSchema Schema => new(typeId, Version, schema);
        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct) => throw new InvalidOperationException();
    }

    private sealed class NullPorts : ICredentialResolver, IBinaryStore, IDbProviderFactory, FlowForge.Blocks.IHttpClientFactory
    {
        public Task<ResolvedCredential> ResolveAsync(string credentialRef, CancellationToken ct) => throw new InvalidOperationException();
        public Task<string> PutAsync(Stream stream, string? contentType, CancellationToken ct) => throw new InvalidOperationException();
        public Task<Stream> GetAsync(string reference, CancellationToken ct) => throw new InvalidOperationException();
        public Task DeleteAsync(string reference, CancellationToken ct) => Task.CompletedTask;
        public System.Data.Common.DbConnection Create(string provider, string connectionString) => throw new InvalidOperationException();
        public HttpClient CreateClient(string name) => throw new InvalidOperationException();
    }
}
