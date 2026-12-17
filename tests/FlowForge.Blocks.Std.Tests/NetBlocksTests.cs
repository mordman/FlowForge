using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Credentials;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M2.2b — NET-группа (§4.7): SOAP, GraphQL, download, FTP/SFTP/S3-порты,
/// SMB UNC, реальный TCP и WoL.</summary>
public sealed class NetBlocksTests
{
    private sealed record CapturedRequest(string Url, string Body, string? ContentType);

    private sealed class FakeHttp : IHttpClientFactory
    {
        private readonly Func<CapturedRequest, (string Body, string ContentType)> _respond;

        public FakeHttp(Func<CapturedRequest, (string Body, string ContentType)> respond)
            => _respond = respond;

        public readonly List<CapturedRequest> Requests = [];

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(FakeHttp owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                var body = request.Content is null ? ""
                    : await request.Content.ReadAsStringAsync(ct);
                var captured = new CapturedRequest(
                    request.RequestUri?.ToString() ?? "",
                    body,
                    request.Content?.Headers.ContentType?.MediaType);
                owner.Requests.Add(captured);
                var (responseBody, contentType) = owner._respond(captured);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(responseBody, Encoding.UTF8, contentType),
                };
            }
        }
    }

    private sealed class MemoryFiles : IFileStorage
    {
        public readonly Dictionary<string, byte[]> Files = new(StringComparer.Ordinal);
        public string Root => "/";

        public Task<Stream> ReadAsync(string path, CancellationToken ct)
            => Files.TryGetValue(path, out var bytes)
                ? Task.FromResult<Stream>(new MemoryStream(bytes))
                : throw new FileNotFoundException(path);

        public Task WriteAsync(string path, Stream content, CancellationToken ct)
        {
            using var memory = new MemoryStream();
            content.CopyTo(memory);
            Files[path] = memory.ToArray();
            return Task.CompletedTask;
        }

        public Task CopyAsync(string from, string to, CancellationToken ct)
        {
            Files[to] = Files[from];
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string path, CancellationToken ct)
        {
            Files.Remove(path);
            return Task.CompletedTask;
        }

        public Task<bool> ExistsAsync(string path, CancellationToken ct) => Task.FromResult(Files.ContainsKey(path));
        public Task AppendAsync(string path, Stream content, CancellationToken ct) => Task.CompletedTask;
        public Task MoveAsync(string fromPath, string toPath, CancellationToken ct) => Task.CompletedTask;
        public Task<FileEntry?> InfoAsync(string path, CancellationToken ct) => Task.FromResult<FileEntry?>(null);
        public Task CreateFolderAsync(string path, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteFolderAsync(string path, bool recursive, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<FileEntry>> ListAsync(string folder, string? mask, bool recursive, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<FileEntry>>([]);
    }

    private sealed class MemoryBinary : IBinaryStore
    {
        public readonly Dictionary<string, (byte[] Bytes, string? ContentType)> Blobs = new();

        public Task<string> PutAsync(Stream stream, string? contentType, CancellationToken ct)
        {
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var reference = "bin-" + Guid.NewGuid().ToString("N");
            Blobs[reference] = (memory.ToArray(), contentType);
            return Task.FromResult(reference);
        }

        public Task<Stream> GetAsync(string reference, CancellationToken ct)
            => Task.FromResult<Stream>(new MemoryStream(Blobs[reference].Bytes));

        public Task DeleteAsync(string reference, CancellationToken ct)
        {
            Blobs.Remove(reference);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeFtp : IFtpTransfer
    {
        public TransferReport? Last;

        public Task<TransferReport> TransferAsync(
            TransferDirection direction, string host, int port, string username, string password,
            string remotePath, Stream payload, CancellationToken ct)
        {
            using var memory = new MemoryStream();
            payload.CopyTo(memory);
            Last = new TransferReport(direction, $"ftp://{host}:{port}{remotePath}",
                memory.Length, 5);
            return Task.FromResult(Last);
        }
    }

    private sealed class FakeSftp : ISftpTransfer
    {
        public TransferReport? Last;

        public Task<TransferReport> TransferAsync(
            TransferDirection direction, string host, int port, string username, string password,
            string remotePath, Stream payload, CancellationToken ct)
        {
            using var memory = new MemoryStream();
            payload.CopyTo(memory);
            Last = new TransferReport(direction, $"sftp://{host}:{port}{remotePath}",
                memory.Length, 3);
            return Task.FromResult(Last);
        }
    }

    private sealed class MemoryObjects : IObjectStorage
    {
        public readonly Dictionary<string, byte[]> Store = new(StringComparer.Ordinal);

        public Task<TransferReport> PutAsync(string bucket, string objectName, Stream payload, CancellationToken ct)
        {
            using var memory = new MemoryStream();
            payload.CopyTo(memory);
            Store[$"{bucket}/{objectName}"] = memory.ToArray();
            return Task.FromResult(new TransferReport(
                TransferDirection.Upload, $"s3://{bucket}/{objectName}", memory.Length, 4));
        }

        public Task<TransferReport> GetAsync(string bucket, string objectName, Stream target, CancellationToken ct)
        {
            var bytes = Store[$"{bucket}/{objectName}"];
            target.Write(bytes, 0, bytes.Length);
            return Task.FromResult(new TransferReport(
                TransferDirection.Download, $"s3://{bucket}/{objectName}", bytes.Length, 2));
        }

        public Task<IReadOnlyList<string>> ListAsync(string bucket, string prefix, int maxKeys, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<string>>(
                [.. Store.Keys
                    .Where(k => k.StartsWith(bucket + "/" + prefix, StringComparison.Ordinal))
                    .Take(maxKeys)
                    .Select(k => k[(bucket.Length + 1)..])]);

        public Task DeleteAsync(string bucket, string objectName, CancellationToken ct)
        {
            Store.Remove($"{bucket}/{objectName}");
            return Task.CompletedTask;
        }
    }

    private static async Task<BlockContext> CtxAsync(
        JsonObject config, IReadOnlyList<Item>? items = null, IHttpClientFactory? http = null,
        IBinaryStore? binary = null, ICredentialResolver? credentials = null)
    {
        var hub = new InMemoryCredentialHub("t-test");
        await hub.UpsertAsync("ftp", "httpBasic", new Dictionary<string, string>
        {
            ["username"] = "u",
            ["password"] = "p",
        });
        return TestBlocks.Ctx(config, items,
            credentials: credentials ?? hub, binary: binary, http: http);
    }

    private static JsonObject Config(string json) => (JsonNode.Parse(json) as JsonObject)!;
    private static List<Item> Run(BlockResult result, string port = "main")
        => [.. result.EffectivePorts.GetValueOrDefault(port) ?? []];
    private static Item ItemOf(string json) => new((JsonNode.Parse(json) as JsonObject)!);

    [Fact]
    public async Task SoapCall_posts_envelope_with_action_and_parses_response()
    {
        var http = new FakeHttp(_ => ("""
            <?xml version="1.0" encoding="utf-8"?>
            <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
              <soap:Body><GetInnResponse xmlns="urn:gov"><inn>7707083893</inn></GetInnResponse></soap:Body>
            </soap:Envelope>
            """, "text/xml"));
        var block = new SoapCallBlock();
        var result = await block.ExecuteAsync(await CtxAsync(Config("""
            { "url": "https://api.test/inn", "soapAction": "urn:GetInn",
              "bodyTemplate": "<soap:Envelope><soap:Body><inn>{{ '7707083893' }}</inn></soap:Body></soap:Envelope>" }
            """), [ItemOf("""{"q": 1}""")], http: http), CancellationToken.None);

        var item = Assert.Single(Run(result));
        Assert.Contains("7707083893", (string)item.Json["soapBody"]!);
        Assert.Equal(200, (int)item.Json["httpStatus"]!);
        var request = Assert.Single(http.Requests);
        Assert.Equal("text/xml", request.ContentType);
        Assert.Contains("7707083893", request.Body);   // интерполяция тела сработала
    }

    [Fact]
    public async Task GraphQL_posts_query_variables_and_merges_data()
    {
        var http = new FakeHttp(_ => (
            """{"data": {"invoice": {"number": "INV-1", "amount": 100}}}""", "application/json"));
        var block = new GraphQlBlock();
        var result = await block.ExecuteAsync(await CtxAsync(Config("""
            { "url": "https://api.test/graphql",
              "query": "query($id: ID!) { invoice(id: $id) { number amount } }",
              "variables": { "id": "={{ '42' }}" } }
            """), [ItemOf("{}")], http: http), CancellationToken.None);

        var item = Assert.Single(Run(result));
        var invoice = item.Json["invoice"]!.AsObject();
        Assert.Equal("INV-1", (string)invoice["number"]!);
        var request = Assert.Single(http.Requests);
        Assert.Contains("invoice(id: $id)", request.Body);
        Assert.Contains("\"id\":\"42\"", request.Body.Replace(" ", ""));
    }

    [Fact]
    public async Task HttpDownload_stores_binary_and_returns_reference()
    {
        var binary = new MemoryBinary();
        var http = new FakeHttp(_ => ("PDF-BYTES-CONTENT", "application/pdf"));
        var block = new HttpDownloadBlock();
        var result = await block.ExecuteAsync(await CtxAsync(Config("""
            { "url": "https://files.test/report-{{ '7' }}.pdf" }
            """), [ItemOf("{}")], http: http, binary: binary), CancellationToken.None);

        var item = Assert.Single(Run(result));
        var reference = (string)item.Json["binaryRef"]!;
        Assert.StartsWith("bin-", reference);
        Assert.Equal("application/pdf", (string)item.Json["contentType"]!);
        Assert.Equal("PDF-BYTES-CONTENT", Encoding.UTF8.GetString(binary.Blobs[reference].Bytes));
        Assert.Equal("https://files.test/report-7.pdf", http.Requests[0].Url);   // интерполяция URL
    }

    [Fact]
    public async Task FtpTransfer_uploads_storage_file_through_port()
    {
        var files = new MemoryFiles();
        files.Files["/out/invoice.csv"] = Encoding.UTF8.GetBytes("a;b\n1;2\n");
        var ftp = new FakeFtp();
        var block = new FtpTransferBlock(ftp, files);
        var result = await block.ExecuteAsync(await CtxAsync(Config("""
            { "direction": "upload", "host": "ftp.test", "credential": "cred://ftp",
              "remotePath": "/upload/invoice.csv", "localPath": "/out/invoice.csv" }
            """)), CancellationToken.None);

        var item = Assert.Single(Run(result));
        Assert.Equal("upload", (string)item.Json["direction"]!);
        Assert.Equal(8L, (long)item.Json["bytes"]!);   // "a;b\n1;2\n"
        Assert.Equal("ftp://ftp.test:21/upload/invoice.csv", (string)item.Json["destination"]!);
    }

    [Fact]
    public async Task SftpTransfer_downloads_remote_file_to_storage()
    {
        var files = new MemoryFiles();
        var sftp = new FakeSftp();
        var block = new SftpTransferBlock(sftp, files);
        var result = await block.ExecuteAsync(await CtxAsync(Config("""
            { "direction": "download", "host": "sftp.test", "port": 22, "credential": "cred://ftp",
              "remotePath": "/data/out.zip", "localPath": "/in/out.zip" }
            """)), CancellationToken.None);

        Assert.Equal("download", (string)Run(result)[0].Json["direction"]!);
        Assert.True(await files.ExistsAsync("/in/out.zip", CancellationToken.None));
        Assert.Equal("sftp://sftp.test:22/data/out.zip", sftp.Last!.Destination);
    }

    [Fact]
    public async Task S3Object_put_get_list_delete_roundtrip()
    {
        var files = new MemoryFiles();
        files.Files["/docs/a.txt"] = Encoding.UTF8.GetBytes("hello");
        var objects = new MemoryObjects();
        var block = new S3ObjectBlock(objects, files);
        var config = Config("""
            { "operation": "put", "bucket": "docs", "objectName": "a.txt", "localPath": "/docs/a.txt" }
            """);
        var put = await block.ExecuteAsync(await CtxAsync(config), CancellationToken.None);
        Assert.Equal(5L, (long)Run(put)[0].Json["bytes"]!);

        var list = await block.ExecuteAsync(await CtxAsync(Config(
            """{ "operation": "list", "bucket": "docs", "prefix": "" }""")), CancellationToken.None);
        Assert.Equal("a.txt", (string)Run(list)[0].Json["objectName"]!);

        var get = await block.ExecuteAsync(await CtxAsync(Config("""
            { "operation": "get", "bucket": "docs", "objectName": "a.txt", "localPath": "/docs/a-copy.txt" }
            """)), CancellationToken.None);
        Assert.Equal(5L, (long)Run(get)[0].Json["bytes"]!);
        Assert.Equal("hello", Encoding.UTF8.GetString(files.Files["/docs/a-copy.txt"]));

        var deleted = await block.ExecuteAsync(await CtxAsync(Config("""
            { "operation": "delete", "bucket": "docs", "objectName": "a.txt" }
            """)), CancellationToken.None);
        Assert.True((bool)Run(deleted)[0].Json["deleted"]!);
        Assert.Empty(await objects.ListAsync("docs", "", 100, CancellationToken.None));
    }

    [Fact]
    public async Task SmbCopy_round_trips_through_unc_transfer()
    {
        var files = new MemoryFiles();
        var directory = Path.Combine(Path.GetTempPath(), "ff-smb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var remotePath = Path.Combine(directory, "shared.txt");
        await File.WriteAllTextAsync(remotePath, "smb-payload");
        try
        {
            var block = new SmbCopyBlock(new UncSmbTransfer(), files);

            var download = await block.ExecuteAsync(await CtxAsync(Config($$"""
                { "direction": "download", "uncPath": "{{remotePath.Replace("\\", "\\\\")}}", "localPath": "/in/shared.txt" }
                """)), CancellationToken.None);
            Assert.Equal((long)"smb-payload".Length, (long)Run(download)[0].Json["bytes"]!);
            Assert.Equal("smb-payload", Encoding.UTF8.GetString(files.Files["/in/shared.txt"]));

            files.Files["/out/reply.txt"] = Encoding.UTF8.GetBytes("reply");
            var upload = await block.ExecuteAsync(await CtxAsync(Config($$"""
                { "direction": "upload", "uncPath": "{{Path.Combine(directory, "reply.txt").Replace("\\", "\\\\")}}", "localPath": "/out/reply.txt" }
                """)), CancellationToken.None);
            Assert.Equal("reply", await File.ReadAllTextAsync(Path.Combine(directory, "reply.txt")));
            Assert.Equal("upload", (string)Run(upload)[0].Json["direction"]!);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task TcpSocket_sends_and_receives_reply_from_local_listener()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var buffer = new byte[256];
            var read = await stream.ReadAsync(buffer);
            var received = Encoding.UTF8.GetString(buffer, 0, read);
            await stream.WriteAsync(Encoding.UTF8.GetBytes("ECHO:" + received));
        });

        var block = new TcpSocketBlock();
        var result = await block.ExecuteAsync(await CtxAsync(Config($$"""
            { "host": "127.0.0.1", "port": {{port}}, "payload": "ping", "mode": "sendReceive" }
            """), [ItemOf("{}")]), CancellationToken.None);
        await serverTask;
        listener.Stop();

        var item = Assert.Single(Run(result));
        Assert.Equal(4, (int)item.Json["bytesSent"]!);
        Assert.Equal("ECHO:ping", (string)item.Json["response"]!);
    }

    [Fact]
    public async Task WakeOnLan_broadcasts_magic_packet()
    {
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)listener.Client.LocalEndPoint!).Port;
        var receiveTask = listener.ReceiveAsync();

        var block = new WakeOnLanBlock();
        var result = await block.ExecuteAsync(await CtxAsync(Config($$"""
            { "mac": "AA:BB:CC:DD:EE:FF", "broadcast": "127.0.0.1", "port": {{port}} }
            """), [ItemOf("{}")]), CancellationToken.None);

        var received = (await receiveTask).Buffer;
        Assert.Equal(102, received.Length);   // 6×0xFF + 16×6 MAC
        Assert.True(received.Take(6).SequenceEqual(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }));
        var mac = Convert.FromHexString("AABBCCDDEEFF");
        Assert.True(received.Skip(6).Chunk(6).All(chunk => chunk.SequenceEqual(mac)));
        var item = Assert.Single(Run(result));
        Assert.Equal(102, (int)item.Json["packetBytes"]!);
    }

    [Fact]
    public void WakeOnLan_rejects_invalid_mac()
    {
        Assert.Throws<InvalidOperationException>(
            () => WakeOnLanBlock.ParseMac("zz:zz"));
        Assert.Equal(
            Convert.FromHexString("0102030405A6"),
            WakeOnLanBlock.ParseMac("01-02-03-04-05-a6"));
    }
}
