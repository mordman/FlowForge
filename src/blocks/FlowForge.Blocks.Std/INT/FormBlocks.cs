using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>INT-01 FormTrigger: динамическая форма (§4.16) — публичная подписанная
/// single-use ссылка GET/POST /forms/{wf}/{node}; отправка формы запускает run,
/// ответы приходят триггерным item. Блок в run-контексте пропускает payload дальше.</summary>
[Block("INT.FormTrigger", "1.0.0", Category = "INT", DisplayName = "FormTrigger (форма)")]
public sealed class FormTriggerBlock : IBlock
{
    public string TypeId => "INT.FormTrigger";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "form": {
              "type": "object",
              "title": "Схема формы",
              "properties": {
                "title": { "type": "string", "default": "Форма" },
                "message": { "type": "string", "title": "Подсказка" },
                "fields": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "properties": {
                      "name": { "type": "string" },
                      "label": { "type": "string" },
                      "type": { "type": "string", "enum": ["text", "number", "email", "date", "select", "checkbox"] },
                      "required": { "type": "boolean", "default": false },
                      "options": { "type": "array", "items": { "type": "string" } }
                    },
                    "required": ["name", "label"]
                  }
                }
              }
            }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (ctx.Input.Items.Count > 0)
            return Task.FromResult(StartBlock.Passthrough(ctx.Input.Items));

        var payload = (ctx.Config["form"] as JsonObject)?["message"] is { } message
            ? new JsonObject { ["message"] = message.DeepClone() }
            : new JsonObject();
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [new Item(payload)] }));
    }
}

/// <summary>INT-05 ApprovalRequest: карточка согласования с кнопками (§4.16):
/// пауза run, quorum решений, возобновление по выбору — порт = имя решения
/// (approve/reject/…). Исполняется движком графа.</summary>
[Block("INT.ApprovalRequest", "1.0.0", Category = "INT", DisplayName = "ApprovalRequest (согласование)")]
public sealed class ApprovalRequestBlock : IBlock
{
    public string TypeId => "INT.ApprovalRequest";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "title": { "type": "string", "default": "Согласование" },
            "options": { "type": "array", "items": { "type": "string" }, "default": ["approve", "reject"] },
            "quorum": { "type": "integer", "default": 1, "minimum": 1 },
            "approvers": { "type": "array", "items": { "type": "string" } },
            "deadlineMs": { "type": "integer", "default": 604800000 }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => throw new EngineOnlyException(
            "INT.ApprovalRequest исполняется движком графа (§4.16): пауза, quorum, порты по решению");
}
