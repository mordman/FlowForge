using System.Text.Json.Nodes;
using FlowForge.Blocks;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>Общие помощники тестов блоков: контекст с подставными портами (null-заглушки по умолчанию).</summary>
internal static class TestBlocks
{
    public static BlockContext Ctx(
        JsonObject? config = null,
        IReadOnlyList<Item>? items = null,
        VariableScope? vars = null,
        string blockId = "block-1",
        ICredentialResolver? credentials = null,
        IBinaryStore? binary = null,
        IDbProviderFactory? db = null,
        IHttpClientFactory? http = null,
        IChatSessionStore? chats = null,
        IChatNotifier? chatNotifier = null,
        IVectorStore? vectors = null,
        IHardwareGateway? hardware = null) => new(
        RunId: "run-1",
        BlockId: blockId,
        TenantId: "t-test",
        Input: new Batch(items ?? []),
        Config: config ?? [],
        Vars: vars ?? new VariableScope(),
        Credentials: credentials ?? new NullCredentialResolver(),
        Binary: binary ?? new NullBinaryStore(),
        Db: db ?? new NullDbProviderFactory(),
        Http: http ?? new NullHttpClientFactory(),
        Chat: chats,
        ChatNotifier: chatNotifier,
        Vectors: vectors,
        Hardware: hardware,
        Ct: CancellationToken.None,
        BlockType: "TEST",
        WorkflowId: "wf-test");

    public static Item Item(JsonObject json) => new(json);

    public static Item Item(string json) => new(JsonNode.Parse(json)!.AsObject());

    public static JsonObject Json(string json) => JsonNode.Parse(json)!.AsObject();

    public static List<Item> Items(params string[] jsons)
        => [.. jsons.Select(j => Item(j))];

    public static IReadOnlyList<Item> Output(BlockResult result, string port = "main")
        => result.EffectivePorts.TryGetValue(port, out var items) ? items : [];

    private sealed class NullCredentialResolver : ICredentialResolver
    {
        public Task<ResolvedCredential> ResolveAsync(string credentialRef, CancellationToken ct)
            => throw new InvalidOperationException("no credentials in unit tests");
    }

    private sealed class NullBinaryStore : IBinaryStore
    {
        public Task<string> PutAsync(Stream stream, string? contentType, CancellationToken ct)
            => throw new InvalidOperationException("no binary in unit tests");
        public Task<Stream> GetAsync(string reference, CancellationToken ct)
            => throw new InvalidOperationException("no binary in unit tests");
        public Task DeleteAsync(string reference, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NullDbProviderFactory : IDbProviderFactory
    {
        public System.Data.Common.DbConnection Create(string provider, string connectionString)
            => throw new InvalidOperationException("no db in unit tests");
    }

    private sealed class NullHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
            => throw new InvalidOperationException("no http in unit tests");
    }
}
