using FlowForge.ClientCore;
using Xunit;

namespace FlowForge.ClientCore.Tests;

public sealed class PinStoreTests
{
    private static Dictionary<string, object?> SampleJson(string key, object value)
        => new() { [key] = value };

    [Fact]
    public void InMemory_roundtrip()
    {
        IPinStore store = new InMemoryPinStore();
        store.Save("wf-1", new Dictionary<string, List<Dictionary<string, object?>>>
        {
            ["nodeA"] = [SampleJson("x", 1)],
        });
        Assert.Equal(1, store.Load("wf-1")["nodeA"][0]["x"]);
    }

    [Fact]
    public void Workflows_isolated()
    {
        IPinStore store = new InMemoryPinStore();
        store.Save("wf-1", new Dictionary<string, List<Dictionary<string, object?>>>
        {
            ["nodeA"] = [SampleJson("s", true)],
        });
        Assert.Empty(store.Load("wf-2"));
    }

    [Fact]
    public void Clear_removes_pin()
    {
        IPinStore store = new InMemoryPinStore();
        store.Save("wf-1", new Dictionary<string, List<Dictionary<string, object?>>>
        {
            ["n"] = [SampleJson("a", 1)],
        });
        store.Clear("wf-1");
        Assert.Empty(store.Load("wf-1"));
    }

    [Fact]
    public void File_roundtrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ff-pin-{Guid.NewGuid():N}");
        IPinStore store = new FilePinStore(dir);
        store.Save("wf-1", new Dictionary<string, List<Dictionary<string, object?>>>
        {
            ["nodeA"] = [SampleJson("qty", 12)],
        });
        var loaded = new FilePinStore(dir).Load("wf-1");
        // после JSON-roundtrip значения — JsonElement (System.Text.Json, Dictionary<object>)
        var value = (System.Text.Json.JsonElement)loaded["nodeA"][0]["qty"]!;
        Assert.Equal(12, value.GetInt32());
    }

    [Fact]
    public void PreviewContext_returns_pin_or_empty()
    {
        IPinStore store = new InMemoryPinStore();
        store.Save("wf-1", new Dictionary<string, List<Dictionary<string, object?>>>
        {
            ["nodeA"] = [SampleJson("k", "v")],
        });
        var ctx = store.PreviewContext("wf-1", "nodeA");
        Assert.Equal("v", ctx["k"]!.ToString());
        Assert.Empty(store.PreviewContext("wf-1", "nodeZ"));
    }
}
