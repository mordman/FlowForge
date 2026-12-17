using System.Text.Json.Nodes;
using FlowForge.Blocks;

namespace FlowForge.GraphEngine;

/// <summary>Узел графа (DSL node): исполнимые опции §1.4.</summary>
public sealed record GraphNodeDef(
    string Id,
    string Type,
    string Version,
    string Title,
    JsonObject Config,
    string? ItemMode,              // allItems | perItem
    string? OnError,               // stopBranch | continueErrorOutput
    string? Activation,           // any | all
    string? MissingBranchPolicy,  // wait | skip | empty
    bool ExecuteOnce,
    bool Checkpoint,
    string? IdempotencyKey,
    BlockPolicies? Policies,
    string? Group = null)
{
    public bool IsTrigger => Type.StartsWith("TIM.", StringComparison.Ordinal)
        || Type is "INT.FormTrigger" or "INT.ChatTrigger"
        || Type.StartsWith("RCV.", StringComparison.Ordinal)
        || Type is "FLW.Start" or "FLW.ErrorTrigger";
}

/// <summary>Ребро: From/To в форме "node" или "node:port"; data (items+активация) | control (§5.1).</summary>
/// <summary>Группа исполнения (§5.2): заголовок/цвет для редактора,
/// concurrency — общий лимит параллельных узлов группы.</summary>
public sealed record ExecutionGroupDef(string Id, string Title, string? Color, int? Concurrency);

public sealed record GraphEdgeDef(
    string From,
    string To,
    string Type,                   // data | control
    string Condition,              // onSuccess | onFailure | onCompletion | expression
    string? Expr);

/// <summary>Скомпилированный граф: DAG из DSL, индексы рёбер, topo-порядок, стоки.</summary>
public sealed class WorkflowGraph
{
    public const string MainPort = "main";
    public const string ErrorPort = "error";

    private readonly Dictionary<string, List<GraphEdgeDef>> _outEdges = [];
    private readonly Dictionary<string, List<GraphEdgeDef>> _inEdges = [];
    public IReadOnlyList<ExecutionGroupDef> GroupDefs { get; private set; } = [];

    public WorkflowGraph(
        IReadOnlyList<GraphNodeDef> nodes,
        IReadOnlyList<GraphEdgeDef> edges,
        IReadOnlyList<ExecutionGroupDef>? groups = null)
    {
        var duplicates = nodes.GroupBy(n => n.Id, StringComparer.Ordinal)
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicates is not null)
            throw new InvalidOperationException($"WorkflowGraph: дубль id узла {duplicates.Key}");

        Nodes = nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        GroupDefs = groups ?? [];
        foreach (var id in Nodes.Keys)
        {
            _outEdges[id] = [];
            _inEdges[id] = [];
        }

        foreach (var edge in edges)
        {
            var (fromNode, _) = SplitPort(edge.From);
            var (toNode, _) = SplitPort(edge.To);
            if (!Nodes.ContainsKey(fromNode))
                throw new InvalidOperationException($"WorkflowGraph: ребро из несуществующего узла {edge.From}");
            if (!Nodes.ContainsKey(toNode))
                throw new InvalidOperationException($"WorkflowGraph: ребро в несуществующий узел {edge.To}");
            if (fromNode == toNode)
                throw new InvalidOperationException($"WorkflowGraph: петля {fromNode} → {toNode}");
            if (edge.Type is not ("data" or "control"))
                throw new InvalidOperationException($"WorkflowGraph: неизвестный тип ребра {edge.Type}");
            if (edge.Condition is not ("onSuccess" or "onFailure" or "onCompletion" or "expression"))
                throw new InvalidOperationException($"WorkflowGraph: неизвестное условие ребра {edge.Condition}");
            _outEdges[fromNode].Add(edge);
            _inEdges[toNode].Add(edge);
        }

        TopoOrder = ComputeTopoOrder();
        Sinks = [.. Nodes.Keys.Where(id => _outEdges[id].Count == 0).OrderBy(id => id, StringComparer.Ordinal)];
    }

    public IReadOnlyDictionary<string, GraphNodeDef> Nodes { get; }
    public IReadOnlyList<string> TopoOrder { get; }
    public IReadOnlyList<string> Sinks { get; }

    public GraphNodeDef Node(string id)
        => Nodes.TryGetValue(id, out var node) ? node : throw new KeyNotFoundException($"нет узла {id}");

    public IReadOnlyList<GraphEdgeDef> OutEdges(string nodeId) => _outEdges[nodeId];
    public IReadOnlyList<GraphEdgeDef> InEdges(string nodeId) => _inEdges[nodeId];

    public IReadOnlyList<GraphEdgeDef> OutEdges(string nodeId, string port)
        => [.. _outEdges[nodeId].Where(e => SplitPort(e.From).Port == port)];

    public static (string Node, string Port) SplitPort(string from)
    {
        var idx = from.IndexOf(':');
        return idx < 0 ? (from, MainPort) : (from[..idx], from[(idx + 1)..]);
    }

    /// <summary>Kahn-топосорт; цикл → исключение (§1: граф = DAG).</summary>
    private List<string> ComputeTopoOrder()
    {
        var indegree = Nodes.Keys.ToDictionary(id => id, id => _inEdges[id].Count);
        var queue = new Queue<string>(
            Nodes.Keys.Where(id => indegree[id] == 0).OrderBy(id => id, StringComparer.Ordinal));
        var order = new List<string>(Nodes.Count);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            order.Add(id);
            foreach (var edge in _outEdges[id])
            {
                var target = SplitPort(edge.To).Node;
                if (--indegree[target] == 0)
                    queue.Enqueue(target);
            }
        }

        if (order.Count != Nodes.Count)
        {
            var cyclic = string.Join(", ", indegree.Where(kv => kv.Value > 0).Select(kv => kv.Key));
            throw new InvalidOperationException($"WorkflowGraph: цикл в графе ({cyclic})");
        }

        return order;
    }

    /// <summary>Валидация типов блоков против реестра (контейнеры — движку, не реестру).</summary>
    public void ValidateBlocks(BlockRegistry registry, string workflowId)
    {
        foreach (var node in Nodes.Values)
        {
            if (!registry.Exists(node.Type) && !EngineConstructs.All.Contains(node.Type))
                throw new InvalidOperationException(
                    $"Сценарий {workflowId}: узел {node.Id} ссылается на незарегистрированный блок {node.Type}");
        }
    }

    /// <summary>BFS-регион от порта контейнера (тела Try/Catch/Finally/Retry), исключая узлы exclude.</summary>
    public IReadOnlyList<string> RegionFrom(string node, string port, ISet<string> exclude)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var edge in OutEdges(node, port))
        {
            var target = SplitPort(edge.To).Node;
            if (!exclude.Contains(target))
                queue.Enqueue(target);
        }

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!visited.Add(current))
                continue;
            foreach (var edge in _outEdges[current])
            {
                var target = SplitPort(edge.To).Node;
                if (!visited.Contains(target) && !exclude.Contains(target))
                    queue.Enqueue(target);
            }
        }

        visited.Remove(node);
        return [.. visited];
    }
}

/// <summary>Контейнерные TypeId, исполняемые движком (§5.1), — конвейер их не вызывает.</summary>
public static class EngineConstructs
{
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        "FLW.SubWorkflow", "FLW.TryCatchFinally", "FLW.Retry", "DB.DbTransaction",
        "FLW.WaitEvent", "INT.ApprovalRequest",
    };
}
