using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Blocks.Std.Tests;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M2.4b — чаты (§4.16): INT-02/03/04 на InMemoryChatSessions.</summary>
public sealed class ChatBlocksTests
{
    private sealed class CapturingNotifier : IChatNotifier
    {
        public List<ChatMessage> Published { get; } = [];

        public Task PublishAsync(string sessionId, ChatMessage message, CancellationToken ct = default)
        {
            Published.Add(message);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ChatTrigger_passes_input_through()
    {
        var block = new ChatTriggerBlock();
        var incoming = TestBlocks.Item(new JsonObject { ["sessionId"] = "chat-1", ["text"] = "привет" });
        var result = await block.ExecuteAsync(
            TestBlocks.Ctx([], [incoming]), CancellationToken.None);

        var outItem = Assert.Single(result.Ports["main"]);
        Assert.Equal("chat-1", (string?)outItem.Json["sessionId"]);
    }

    [Fact]
    public async Task ChatMessage_appends_and_publishes_to_session()
    {
        var chats = new InMemoryChatSessions();
        var notifier = new CapturingNotifier();
        var session = await chats.CreateSessionAsync("wf", "chat", null);
        await chats.AppendAsync(session.SessionId, new ChatMessage(session.SessionId, "user", "привет"));

        var block = new ChatMessageBlock();
        var input = TestBlocks.Item(new JsonObject { ["sessionId"] = session.SessionId });
        var result = await block.ExecuteAsync(
            TestBlocks.Ctx(new JsonObject { ["text"] = "Здравствуйте! Чем помочь?" }, [input],
                chats: chats, chatNotifier: notifier),
            CancellationToken.None);

        var receipt = Assert.Single(result.Ports["main"]).Json;
        Assert.True((bool)receipt["delivered"]!);
        var history = await chats.GetHistoryAsync(session.SessionId);
        Assert.Equal(2, history.Count);                       // user + assistant
        Assert.Equal("assistant", history[1].Role);
        Assert.Equal("Здравствуйте! Чем помочь?", history[1].Text);
        var published = Assert.Single(notifier.Published);      // потоковый ответ
        Assert.Equal("Здравствуйте! Чем помочь?", published.Text);
    }

    [Fact]
    public async Task ChatMessage_without_store_is_descriptive()
    {
        var block = new ChatMessageBlock();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => block.ExecuteAsync(
                TestBlocks.Ctx(new JsonObject { ["text"] = "x" }), CancellationToken.None));
        Assert.Contains("IChatSessionStore", ex.Message);
    }

    [Fact]
    public async Task ChatMemory_buffer_returns_last_messages()
    {
        var chats = new InMemoryChatSessions();
        var session = await chats.CreateSessionAsync("wf", "chat", null);
        for (var i = 1; i <= 5; i++)
            await chats.AppendAsync(session.SessionId,
                new ChatMessage(session.SessionId, i % 2 == 0 ? "user" : "assistant", $"сообщение {i}"));

        var block = new ChatMemoryBlock();
        var input = TestBlocks.Item(new JsonObject { ["sessionId"] = session.SessionId });
        var result = await block.ExecuteAsync(
            TestBlocks.Ctx(new JsonObject { ["mode"] = "buffer", ["limit"] = 3 }, [input], chats: chats),
            CancellationToken.None);

        var items = result.Ports["main"];
        Assert.Equal(3, items.Count);
        Assert.Equal("сообщение 3", (string?)items[0].Json["text"]);   // последние 3
        Assert.Equal("сообщение 5", (string?)items[2].Json["text"]);
    }

    [Fact]
    public async Task ChatMemory_summary_is_char_budgeted_transcript()
    {
        var chats = new InMemoryChatSessions();
        var session = await chats.CreateSessionAsync("wf", "chat", null);
        await chats.AppendAsync(session.SessionId, new ChatMessage(session.SessionId, "user", "длинное-старое-сообщение"));
        await chats.AppendAsync(session.SessionId, new ChatMessage(session.SessionId, "assistant", "новый ответ"));

        var block = new ChatMemoryBlock();
        var input = TestBlocks.Item(new JsonObject { ["sessionId"] = session.SessionId });
        var result = await block.ExecuteAsync(
            TestBlocks.Ctx(new JsonObject { ["mode"] = "summary", ["limit"] = 20 }, [input], chats: chats),
            CancellationToken.None);

        var summary = Assert.Single(result.Ports["main"]).Json;
        var text = (string)summary["summary"]!;
        Assert.EndsWith("новый ответ", text);                 // хвост диалога в бюджете
        Assert.True(text.Length <= 21);                       // "…" + 20 символов
        Assert.Equal(2, (int)summary["messages"]!);
    }

    [Fact]
    public async Task ChatMemory_vector_ranks_by_relevance()
    {
        var chats = new InMemoryChatSessions();
        var session = await chats.CreateSessionAsync("wf", "chat", null);
        await chats.AppendAsync(session.SessionId,
            new ChatMessage(session.SessionId, "user", "кот рыжий"));
        await chats.AppendAsync(session.SessionId,
            new ChatMessage(session.SessionId, "assistant", "тариф pro стоит дорого"));
        await chats.AppendAsync(session.SessionId,
            new ChatMessage(session.SessionId, "user", "тариф"));

        var block = new ChatMemoryBlock();
        var input = TestBlocks.Item(new JsonObject { ["sessionId"] = session.SessionId });
        var result = await block.ExecuteAsync(
            TestBlocks.Ctx(new JsonObject { ["mode"] = "vector", ["query"] = "тариф" }, [input], chats: chats),
            CancellationToken.None);

        var items = result.Ports["main"];
        Assert.NotEmpty(items);
        Assert.Equal("тариф", (string?)items[0].Json["text"]);   // точное совпадение — score 1.0
        Assert.True((double)items[0].Json["score"]! >= (double)items[^1].Json["score"]!);
    }

    [Fact]
    public void Embeddings_are_deterministic_and_normalized()
    {
        var a1 = ChatTextEmbeddings.Embed("привет мир");
        var a2 = ChatTextEmbeddings.Embed("привет мир");
        var b = ChatTextEmbeddings.Embed("совсем другие слова");

        Assert.Equal(a1, a2);                                   // детерминированность
        Assert.Equal(ChatTextEmbeddings.Dimensions, a1.Length);
        Assert.Equal(1.0, Math.Round(ChatTextEmbeddings.Cosine(a1, a1), 6));   // L2-нормировка
        Assert.True(ChatTextEmbeddings.Cosine(a1, b) < 1.0);
    }
}
