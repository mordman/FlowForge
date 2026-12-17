using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>LLM-10 Summarize: суммаризация текста (style: short | bullets | detailed).</summary>
[Block("LLM.Summarize", "1.0.0", Category = "LLM", DisplayName = "Summarize")]
public sealed class SummarizeBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.Summarize";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "model": { "type": "string" },
            "credential": { "type": "string" },
            "text": { "type": "string", "title": "Текст (выражение)" },
            "style": { "type": "string", "enum": ["short", "bullets", "detailed"], "default": "short" }
          },
          "required": ["model", "credential", "text"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var (summary, usage) = await LlmHttp.PostChatAsync(
            ctx, TypeId, BuildMessages(ctx, "Сократи текст."), Model(ctx), null, null, null, ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["summary"] = summary,
                ["completionTokens"] = usage["completion_tokens"]?.GetValue<int>(),
            })],
        });
    }

    private List<LlmHttp.ChatTurn> BuildMessages(
        BlockContext ctx, string instruction, string? styleOverride = null)
    {
        var style = styleOverride ?? ctx.Config.Get<string>("style") ?? "short";
        var styleText = style switch
        {
            "bullets" => " Сформулируй 3-5 тезисов, каждый с новой строки, без вступления.",
            "detailed" => " Дай развёрнутое изложение (до 10 предложений), сохрани ключевые числа и имена.",
            _ => " Уложись в одно-два предложения.",
        };
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        return
        [
            new("system", "Ты — редактор." + instruction + styleText + " Отвечай на русском."),
            new("user", Engine.Interpolate(
                ctx.Config.Get<string>("text")
                    ?? throw new InvalidOperationException("LLM.Summarize: config.text обязателен"),
                ectx)),
        ];
    }

    internal static string Model(BlockContext ctx)
        => ctx.Config.Get<string>("model")
            ?? throw new InvalidOperationException("config.model обязателен");
}
