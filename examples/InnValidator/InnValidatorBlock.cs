using System.Text.Json.Nodes;
using FlowForge.Blocks;

namespace FlowForge.Examples;

/// <summary>
/// Пример кастомного блока (§5.2): проверка ИНН 10/12 цифр по контрольным числам.
/// Алгоритм: 10 цифр — коэффициенты [2,4,10,3,5,9,4,6,8]; 12 цифр — [7,2,4,10,3,5,9,4,6,8]
/// и [3,7,2,4,10,3,5,9,4,6,8]. Порты: valid / invalid.
/// </summary>
public static class InnChecksum
{
    private static readonly int[] C10 = [2, 4, 10, 3, 5, 9, 4, 6, 8];
    private static readonly int[] C12A = [7, 2, 4, 10, 3, 5, 9, 4, 6, 8];
    private static readonly int[] C12B = [3, 7, 2, 4, 10, 3, 5, 9, 4, 6, 8];

    public static bool IsValid(string? inn)
    {
        if (string.IsNullOrWhiteSpace(inn) || !inn.All(char.IsDigit)) return false;
        if (inn.Length == 10) return Digit(inn, C10) == inn[9] - '0';
        if (inn.Length == 12)
            return Digit(inn, C12A) == inn[10] - '0'
                && Digit(inn, C12B) == inn[11] - '0';
        return false;
    }

    private static int Digit(string inn, int[] coefficients) =>
        coefficients.Select((k, i) => k * (inn[i] - '0')).Sum() % 11 % 10;
}

[Block("CUSTOM.InnValidator", "1.0.0", Category = "CUSTOM", DisplayName = "Проверка ИНН")]
public sealed class InnValidatorBlock : IBlock
{
    public string TypeId => "CUSTOM.InnValidator";
    public string Version => "1.0.0";
    public BlockSchema Schema => BlockSchema.FromResource("CUSTOM.InnValidator.schema.json");

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var field = ctx.Config.Get<string>("field") ?? "inn";
        var valid = new List<Item>();
        var invalid = new List<Item>();

        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var inn = item.Json[field]?.ToString();
            var ok = InnChecksum.IsValid(inn);
            var enriched = item.WithJson(j => j["innValid"] = ok);
            (ok ? valid : invalid).Add(enriched);
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>>
        {
            ["valid"] = valid,
            ["invalid"] = invalid,
        }));
    }
}
