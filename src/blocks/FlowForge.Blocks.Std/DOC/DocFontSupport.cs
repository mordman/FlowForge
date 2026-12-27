using SixLabors.Fonts;

namespace FlowForge.Blocks.Std;

/// <summary>DOC-блоки: кроссплатформенный выбор шрифта. DejaVu Sans есть в Linux-образах,
/// но отсутствует в Windows; хардкод одного имени роняет рендер на части хостов.</summary>
internal static class DocFontSupport
{
    private static readonly string[] Candidates =
        ["DejaVu Sans", "Liberation Sans", "Arial", "Verdana", "Times New Roman"];

    private static readonly Lazy<string> FamilyName = new(Resolve);

    public static string ResolveFamilyName() => FamilyName.Value;

    private static string Resolve()
    {
        foreach (var candidate in Candidates)
            if (SystemFonts.TryGet(candidate, out _))
                return candidate;
        foreach (var family in SystemFonts.Families)
            return family.Name;
        throw new InvalidOperationException("DOC: в системе нет доступных шрифтов для рендера");
    }
}
