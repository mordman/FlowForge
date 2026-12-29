// Модель канваса ⇄ DSL (§1.7, §6.1) — зеркало TS-логики веб-клиента.
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowForge.ClientCore;

public sealed class CanvasNode
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string? Version { get; set; }
    public string? Title { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public Dictionary<string, object?> Config { get; set; } = [];
    public string? ItemMode { get; set; }
    public string? OnError { get; set; }
    public string? Activation { get; set; }
    public string? MissingBranchPolicy { get; set; }
    public bool? ExecuteOnce { get; set; }
    public bool? Checkpoint { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? Group { get; set; }
    public string? Notes { get; set; }

    /// <summary>B11: node-политики — raw-JSON, переносятся в ToDsl без потерь.</summary>
    public JsonElement? Policies { get; set; }

    public string TitleOrId => string.IsNullOrEmpty(Title) ? Id : Title!;
}

public sealed class CanvasEdge
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Type { get; set; } = "data";
    public string? Condition { get; set; }

    /// <summary>B11: выражение ребра при condition=expression.</summary>
    public string? Expr { get; set; }
}

public sealed class CanvasModel
{
    public string WorkflowId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    public List<CanvasNode> Nodes { get; set; } = [];
    public List<CanvasEdge> Edges { get; set; } = [];
    public List<VisualGroup> VisualGroups { get; set; } = [];

    /// <summary>B11 (аудит 2026-12-29): исходный DSL — корневые секции (params/vars/settings/
    /// environments/eventHandlers, groups, описание, layout) переносятся в ToDsl без потерь.</summary>
    public WorkflowDsl? Source { get; set; }

    public CanvasNode? Find(string id) => Nodes.FirstOrDefault(n => n.Id == id);
}

public static class DslModel
{
    public const double NodeW = 168;
    public const double NodeH = 56;

    public static CanvasModel FromDsl(WorkflowDsl dsl)
    {
        var model = new CanvasModel
        {
            WorkflowId = dsl.Metadata?.Id ?? "",
            Name = dsl.Metadata?.Name ?? dsl.Metadata?.Id ?? "",
            Version = dsl.Metadata?.Version ?? "1.0.0",
            VisualGroups = dsl.Layout?.VisualGroups ?? [],
        };
        foreach (var n in dsl.Graph?.Nodes ?? [])
        {
            model.Nodes.Add(new CanvasNode
            {
                Id = n.Id, Type = n.Type, Version = n.Version, Title = n.Title,
                X = n.X ?? 40, Y = n.Y ?? 40,
                Config = n.Config ?? [],
                ItemMode = n.ItemMode, OnError = n.OnError, Activation = n.Activation,
                MissingBranchPolicy = n.MissingBranchPolicy,
                ExecuteOnce = n.ExecuteOnce, Checkpoint = n.Checkpoint,
                IdempotencyKey = n.IdempotencyKey, Group = n.Group,
                Notes = n.Notes, Policies = n.Policies,
            });
        }
        foreach (var e in dsl.Graph?.Edges ?? [])
            model.Edges.Add(new CanvasEdge { From = e.From, To = e.To, Type = e.Type ?? "data", Condition = e.Condition, Expr = e.Expr });
        model.Source = dsl;   // B11: корневые секции переживут сохранение
        return model;
    }

    public static WorkflowDsl ToDsl(CanvasModel model)
    {
        // B11 (аудит 2026-12-29): корневые секции исходного DSL (params/vars/settings/environments/
        // eventHandlers), graph.groups и описание канвас не редактирует — переносим без потерь
        // (раньше ToDsl собирал только schemaVersion+metadata+graph+layout и терял остальное).
        var source = model.Source;
        var dsl = new WorkflowDsl
        {
            SchemaVersion = source?.SchemaVersion ?? "1.0",
            Metadata = new WorkflowMetadata
            {
                Id = model.WorkflowId, Name = model.Name, Version = model.Version,
                Description = source?.Metadata?.Description,
            },
            Graph = new WorkflowGraph { Groups = source?.Graph?.Groups },
            Params = source?.Params,
            Vars = source?.Vars,
            Settings = source?.Settings,
            Environments = source?.Environments,
            EventHandlers = source?.EventHandlers,
        };
        foreach (var n in model.Nodes)
        {
            dsl.Graph.Nodes.Add(new DslNode
            {
                Id = n.Id, Type = n.Type, Version = n.Version ?? "1.0.0", Title = n.Title,
                X = Math.Round(n.X), Y = Math.Round(n.Y), Config = n.Config,
                ItemMode = n.ItemMode, OnError = n.OnError, Activation = n.Activation,
                MissingBranchPolicy = n.MissingBranchPolicy,
                ExecuteOnce = n.ExecuteOnce, Checkpoint = n.Checkpoint,
                IdempotencyKey = n.IdempotencyKey, Group = n.Group,
                Notes = n.Notes, Policies = n.Policies,
            });
        }
        foreach (var e in model.Edges)
        {
            dsl.Graph.Edges.Add(new DslEdge
            {
                From = e.From, To = e.To,
                Type = e.Type == "data" ? null : e.Type,
                Condition = e.Condition,
                Expr = e.Expr,
            });
        }
        if (model.VisualGroups.Count > 0)
            dsl.Layout = new WorkflowLayout { VisualGroups = model.VisualGroups };
        else if (source?.Layout is { } layout)
            dsl.Layout = layout;
        return dsl;
    }

    // ── VisualGroups (§6.1): Ctrl+G
    public static CanvasModel GroupNodes(CanvasModel model, IReadOnlyList<string> nodeIds, string title, string color = "#e8f0fe")
    {
        if (nodeIds.Count == 0) return model;
        var id = $"vg{model.VisualGroups.Count + 1}";
        model.VisualGroups.Add(new VisualGroup { Id = id, Title = title, Color = color, Children = [.. nodeIds] });
        return model;
    }

    public static CanvasModel UngroupNodes(CanvasModel model, string groupId)
    {
        model.VisualGroups.RemoveAll(g => g.Id == groupId);
        return model;
    }

    public static (double X, double Y, double W, double H) GroupBounds(CanvasModel model, VisualGroup group)
    {
        var members = model.Nodes.Where(n => group.Children.Contains(n.Id)).ToList();
        if (members.Count == 0) return (0, 0, 0, 0);
        var minX = members.Min(n => n.X);
        var minY = members.Min(n => n.Y);
        var maxX = members.Max(n => n.X + NodeW);
        var maxY = members.Max(n => n.Y + NodeH);
        return (minX - 14, minY - 40, maxX - minX + 28, maxY - minY + 54);
    }

    // ── Авто-раскладка: волны по зависимости (топологический порядок), слои слева-направо
    public static CanvasModel AutoLayout(CanvasModel model)
    {
        var indegree = model.Nodes.ToDictionary(n => n.Id, _ => 0);
        foreach (var e in model.Edges)
            if (indegree.ContainsKey(e.To)) indegree[e.To]++;

        var layer = new Dictionary<string, int>();
        var frontier = model.Nodes.Where(n => indegree[n.Id] == 0).Select(n => n.Id).ToList();
        foreach (var id in frontier) layer[id] = 0;
        var depth = 0;
        while (frontier.Count > 0)
        {
            depth++;
            var next = new List<string>();
            foreach (var id in frontier)
            {
                foreach (var e in model.Edges.Where(e2 => e2.From == id))
                {
                    if (!layer.ContainsKey(e.To))
                    {
                        if (--indegree[e.To] <= 0)
                        {
                            layer[e.To] = depth;
                            next.Add(e.To);
                        }
                    }
                }
            }
            frontier = next;
            if (depth > 50) break;
        }
        foreach (var n in model.Nodes)
            if (!layer.ContainsKey(n.Id)) layer[n.Id] = depth + 1;

        var byLayer = layer.GroupBy(kv => kv.Value, kv => kv.Key)
            .ToDictionary(g => g.Key, g => g.ToList());
        foreach (var n in model.Nodes)
        {
            var l = layer[n.Id];
            var column = byLayer[l];
            var row = column.IndexOf(n.Id);
            n.X = 60 + l * (NodeW + 70);
            n.Y = 60 + row * (NodeH + 40);
        }
        return model;
    }

    // Категория блока → цвет (та же палитра, что в веб-клиенте)
    public static string CategoryColor(string type)
    {
        var prefix = type.Contains('.') ? type.Split('.')[0] : "CUSTOM";
        return prefix switch
        {
            "FLW" => "#64748b", "ETL" => "#0ea5e9", "DB" => "#8b5cf6", "NET" => "#0d9488",
            "SND" => "#f59e0b", "RCV" => "#84cc16", "MQ" => "#06b6d4", "AUN" => "#ef4444",
            "AUZ" => "#dc2626", "TIM" => "#7c3aed", "VAR" => "#10b981", "SCR" => "#eab308",
            "OPS" => "#3b82f6", "SEC" => "#f43f5e", "FS" => "#22c55e", "ZIP" => "#a855f7",
            "DOC" => "#ec4899", "LLM" => "#d946ef", "HW" => "#f97316", "INT" => "#14b8a6",
            _ => "#94a3b8",
        };
    }
}
