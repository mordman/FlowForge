using FlowForge.ClientCore;
using Xunit;

namespace FlowForge.ClientCore.Tests;

public sealed class UndoStackTests
{
    [Fact]
    public void Push_undo_redo_cycle()
    {
        var stack = new UndoStack<int>();
        stack.Push(1);                       // базлайн
        stack.Push(2);
        stack.Push(3);
        Assert.True(stack.TryUndo(out var a));
        Assert.Equal(2, a);
        Assert.True(stack.TryUndo(out var b));
        Assert.Equal(1, b);
        Assert.False(stack.TryUndo(out _));   // до базлайна
        Assert.True(stack.TryRedo(out var c));
        Assert.Equal(2, c);
        Assert.True(stack.TryRedo(out var d));
        Assert.Equal(3, d);
        Assert.False(stack.TryRedo(out _));
    }

    [Fact]
    public void Undo_on_baseline_returns_false()
    {
        var stack = new UndoStack<string>();
        Assert.False(stack.CanUndo);
        Assert.False(stack.TryUndo(out _));
        stack.Push("baseline");          // первый push — базлайн: undo до него невозможен
        Assert.False(stack.CanUndo);
        stack.Push("a");
        Assert.True(stack.CanUndo);
        Assert.True(stack.TryUndo(out var s));
        Assert.Equal("baseline", s);
    }

    [Fact]
    public void New_operation_clears_redo_branch()
    {
        var stack = new UndoStack<int>();
        stack.Push(1);       // базлайн
        stack.Push(2);
        stack.TryUndo(out _);
        stack.Push(9);
        Assert.False(stack.CanRedo);
        Assert.False(stack.TryRedo(out _));
    }

    [Fact]
    public void Snapshots_are_cloned()
    {
        var stack = new UndoStack<List<int>>();
        var state = new List<int> { 1, 2 };
        stack.Push(state);                  // базлайн-снапшот
        state.Add(3);
        stack.Push(state);                  // снапшот [1,2,3]
        Assert.True(stack.TryUndo(out var back));
        Assert.Equal([1, 2], back!);
    }

    [Fact]
    public void CanvasModel_snapshots_roundtrip()
    {
        var stack = new UndoStack<CanvasModel>();
        var baseline = new CanvasModel { WorkflowId = "wf", Nodes = [new CanvasNode { Id = "n1", Type = "FLW.Start" }] };
        stack.Push(baseline);
        baseline.Nodes.Add(new CanvasNode { Id = "n2", Type = "ETL.FilterRows" });
        stack.Push(baseline);
        Assert.True(stack.TryUndo(out var previous));
        Assert.Single(previous!.Nodes);
    }
}
