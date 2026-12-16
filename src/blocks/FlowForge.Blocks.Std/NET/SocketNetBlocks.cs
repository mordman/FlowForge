using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>NET-09 TcpSocket: send / sendReceive с таймаутом (§4.7).</summary>
[Block("NET.TcpSocket", "1.0.0", Category = "NET", DisplayName = "TcpSocket (TCP-клиент)")]
public sealed class TcpSocketBlock : IBlock
{
    public string TypeId => "NET.TcpSocket";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "host": { "type": "string" },
            "port": { "type": "integer" },
            "payload": { "type": "string", "title": "Отправка (выражение)" },
            "mode": { "type": "string", "enum": ["send", "sendReceive"], "default": "send" },
            "encoding": { "type": "string", "default": "utf-8", "enum": ["utf-8", "ascii"] },
            "readUntilClose": { "type": "boolean", "default": false },
            "timeoutMs": { "type": "integer", "default": 10000 }
          },
          "required": ["host", "port", "payload"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var host = ctx.Config.Get<string>("host")
            ?? throw new InvalidOperationException("NET.TcpSocket: config.host обязателен");
        var port = ctx.Config.Get<int?>("port")
            ?? throw new InvalidOperationException("NET.TcpSocket: config.port обязателен");
        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var payload = engine.Interpolate(ctx.Config.Get<string>("payload")
            ?? throw new InvalidOperationException("NET.TcpSocket: config.payload обязателен"), ectx);
        var mode = ctx.Config.Get<string>("mode") ?? "send";
        var encoding = (ctx.Config.Get<string>("encoding") ?? "utf-8") == "ascii"
            ? Encoding.ASCII : Encoding.UTF8;
        var timeoutMs = Math.Max(100, ctx.Config.Get<int?>("timeoutMs") ?? 10_000);

        using var client = new TcpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);
        await client.ConnectAsync(host, port, timeoutCts.Token);

        var bytes = encoding.GetBytes(payload);
        await using var stream = client.GetStream();
        await stream.WriteAsync(bytes, timeoutCts.Token);
        await stream.FlushAsync(timeoutCts.Token);

        var outputs = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var enriched = item.WithJson(j =>
            {
                j["bytesSent"] = bytes.Length;
                return j;
            });
            outputs.Add(mode == "sendReceive"
                ? await ReadReplyAsync(stream, encoding, enriched, ctx, timeoutCts.Token)
                : enriched);
        }

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = outputs });
    }

    private static async Task<Item> ReadReplyAsync(
        NetworkStream stream, Encoding encoding, Item item, BlockContext ctx, CancellationToken ct)
    {
        var readUntilClose = ctx.Config.Get<bool?>("readUntilClose") == true;
        using var memory = new MemoryStream();
        var buffer = new byte[8 * 1024];
        if (readUntilClose)
        {
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
                await memory.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        else
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read > 0)
                await memory.WriteAsync(buffer.AsMemory(0, read), ct);
        }

        return item.WithJson(j =>
        {
            j["response"] = encoding.GetString(memory.ToArray());
            j["bytesReceived"] = memory.Length;
            return j;
        });
    }
}

/// <summary>NET-10 WakeOnLan: магический UDP-пакет 6×0xFF + 16×MAC (§4.7).</summary>
[Block("NET.WakeOnLan", "1.0.0", Category = "NET", DisplayName = "WakeOnLan (WoL)")]
public sealed class WakeOnLanBlock : IBlock
{
    public string TypeId => "NET.WakeOnLan";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "mac": { "type": "string", "title": "MAC-адрес (выражение, напр. AA:BB:CC:DD:EE:FF)" },
            "broadcast": { "type": "string", "default": "255.255.255.255" },
            "port": { "type": "integer", "default": 9 }
          },
          "required": ["mac"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var mac = engine.Interpolate(ctx.Config.Get<string>("mac")
            ?? throw new InvalidOperationException("NET.WakeOnLan: config.mac обязателен"), ectx);
        var broadcast = ctx.Config.Get<string>("broadcast") ?? "255.255.255.255";
        var port = ctx.Config.Get<int?>("port") ?? 9;

        var address = ParseMac(mac);
        var packet = new byte[6 + 16 * 6];
        for (var i = 0; i < 6; i++)
            packet[i] = 0xFF;
        for (var i = 0; i < 16; i++)
            address.CopyTo(packet, 6 + i * 6);

        using var client = new UdpClient();
        client.Connect(broadcast, port);
        var sent = await client.SendAsync(packet, ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j =>
            {
                j["mac"] = mac;
                j["packetBytes"] = packet.Length;
                j["udpSent"] = sent;
                return j;
            }))],
        });
    }

    internal static byte[] ParseMac(string mac)
    {
        var hex = new string(mac.Where(char.IsLetterOrDigit).ToArray());
        if (hex.Length != 12)
            throw new InvalidOperationException($"NET.WakeOnLan: некорректный MAC {mac}");
        return Convert.FromHexString(hex);
    }
}
