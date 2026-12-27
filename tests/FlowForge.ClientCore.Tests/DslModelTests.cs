// Тесты DSL-модели (§6): from/to DSL roundtrip, VisualGroups, авто-раскладка.
using FlowForge.ClientCore;
using Xunit;

namespace FlowForge.ClientCore.Tests;

public sealed class DslModelTests
{
    private static WorkflowDsl SampleDsl() => new()
    {
        Metadata = new WorkflowMetadata { Id = "wf-1", Name = "Сценарий", Version = "1.2.0" },
        Graph = new WorkflowGraph
        {
            Nodes =
            [
                new DslNode { Id = "start", Type = "FLW.Start", Version = "1.0.0", Title = "Старт", X = 10, Y = 20 },
                new DslNode { Id = "etl", Type = "ETL.FilterRows", X = 300, Y = 20, ItemMode = "perItem", OnError = "continueErrorOutput", Config = new Dictionary<string, object?> { ["condition"] = "ok" } },
            ],
            Edges = [new DslEdge { From = "start", To = "etl" }],
        },
        Layout = new WorkflowLayout
        {
            VisualGroups = [new VisualGroup { Id = "vg1", Title = "Подготовка", Children = ["start"] }],
        },
    };

    [Fact]
    public void FromDsl_reads_nodes_edges_groups()
    {
        var model = DslModel.FromDsl(SampleDsl());
        Assert.Equal(2, model.Nodes.Count);
        Assert.Equal("perItem", model.Nodes[1].ItemMode);
        Assert.Single(model.Edges);
        Assert.Single(model.VisualGroups);
        Assert.Equal("wf-1", model.WorkflowId);
    }

    [Fact]
    public void ToDsl_roundtrip_keeps_1_4_options()
    {
        var model = DslModel.FromDsl(SampleDsl());
        var back = DslModel.ToDsl(model);
        var etl = back.Graph.Nodes.Single(n => n.Id == "etl");
        Assert.Equal("perItem", etl.ItemMode);
        Assert.Equal("continueErrorOutput", etl.OnError);
        Assert.Equal("ok", etl.Config!["condition"]!.ToString());
        Assert.Single(back.Layout!.VisualGroups);
        Assert.Null(back.Graph.Edges[0].Type);   // data — по умолчанию, опускается
    }

    [Fact]
    public void Control_edge_condition_preserved()
    {
        var dsl = SampleDsl();
        dsl.Graph.Edges[0] = new DslEdge { From = "start", To = "etl", Type = "control", Condition = "onFailure" };
        var back = DslModel.ToDsl(DslModel.FromDsl(dsl));
        Assert.Equal("control", back.Graph.Edges[0].Type);
        Assert.Equal("onFailure", back.Graph.Edges[0].Condition);
    }

    [Fact]
    public void GroupNodes_wraps_selected()
    {
        var model = DslModel.FromDsl(SampleDsl());
        DslModel.GroupNodes(model, ["start", "etl"], "Этап");
        Assert.Equal(2, model.VisualGroups.Count);
        Assert.Equal(["start", "etl"], model.VisualGroups[1].Children);
    }

    [Fact]
    public void UngroupNodes_removes_group()
    {
        var model = DslModel.FromDsl(SampleDsl());
        DslModel.UngroupNodes(model, "vg1");
        Assert.Empty(model.VisualGroups);
    }

    [Fact]
    public void AutoLayout_source_left_of_sink()
    {
        var model = new CanvasModel
        {
            WorkflowId = "w",
            Nodes =
            [
                new CanvasNode { Id = "a", Type = "FLW.Start" },
                new CanvasNode { Id = "b", Type = "ETL.MapFields" },
                new CanvasNode { Id = "c", Type = "SND.EmailSend" },
            ],
            Edges =
            [
                new CanvasEdge { From = "a", To = "b" },
                new CanvasEdge { From = "b", To = "c" },
            ],
        };
        DslModel.AutoLayout(model);
        var x = model.Find("a")!.X;
        Assert.True(x < model.Find("b")!.X);
        Assert.True(model.Find("b")!.X < model.Find("c")!.X);
    }

    [Theory]
    [InlineData("ETL.FilterRows", "#0ea5e9")]
    [InlineData("DB.SqlQuery", "#8b5cf6")]
    [InlineData("LLM.ChatCompletion", "#d946ef")]
    [InlineData("UNKNOWN.X", "#94a3b8")]
    public void CategoryColor_matches_web_palette(string type, string expected)
        => Assert.Equal(expected, DslModel.CategoryColor(type));
}
