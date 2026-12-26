using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace FlowForge.Blocks.Std;

/// <summary>DOC-01 HtmlToPdf: рендер PDF из HTML/шаблона (§4.13). Мини-рендер
/// h1-h3/p/b/br (полный CSS — внешний headless-движок, M5+); PDF → IBinaryStore.</summary>
[Block("DOC.HtmlToPdf", "1.0.0", Category = "DOC", DisplayName = "HtmlToPdf (PDF из HTML)")]
public sealed class HtmlToPdfBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "DOC.HtmlToPdf";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "html": { "type": "string", "title": "HTML (выражение)" },
            "targetField": { "type": "string", "default": "pdfRef" }
          },
          "required": ["html"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var html = Engine.Interpolate(ctx.Config.Get<string>("html")
            ?? throw new InvalidOperationException("DOC.HtmlToPdf: config.html обязателен"), ectx);
        var targetField = ctx.Config.Get<string>("targetField") ?? "pdfRef";

        using var document = new PdfSharp.Pdf.PdfDocument();
        var page = document.AddPage();
        using var graphics = PdfSharp.Drawing.XGraphics.FromPdfPage(page);
        var cursorY = 40.0;
        foreach (var line in Render(html))
        {
            ct.ThrowIfCancellationRequested();
            if (cursorY > page.Height - 40)
            {
                page = document.AddPage();
                graphics.Dispose();
                cursorY = 40.0;
            }
            graphics.DrawString(line.Text, new PdfSharp.Drawing.XFont(DocFontSupport.ResolveFamilyName(), line.Size,
                line.Bold ? PdfSharp.Drawing.XFontStyleEx.Bold : PdfSharp.Drawing.XFontStyleEx.Regular),
                PdfSharp.Drawing.XBrushes.Black, 40, cursorY);
            cursorY += line.Size * 1.6;
        }
        using var buffer = new MemoryStream();
        document.Save(buffer);
        buffer.Position = 0;
        var fileRef = await ctx.Binary.PutAsync(buffer, "application/pdf", ct);

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var json = item.Json.DeepClone().AsObject();
            json[targetField] = fileRef;
            items.Add(new Item(json));
        }
        if (items.Count == 0)   // действие с квитанцией: пустой вход → синтетический item
            items.Add(new Item(new JsonObject { [targetField] = fileRef }));
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }

    internal sealed record Line(string Text, double Size, bool Bold);

    /// <summary>Мини-разбор: теги задают размер/жирность, текст — плоский.</summary>
    internal static IEnumerable<Line> Render(string html)
    {
        var text = html.Replace("<br/>", "\n").Replace("<br>", "\n").Replace("</p>", "\n")
            .Replace("</h1>", "\n").Replace("</h2>", "\n").Replace("</h3>", "\n");
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var (plain, size, bold) = line switch
            {
                var l when l.StartsWith("<h1>") => (Strip(l), 20, true),
                var l when l.StartsWith("<h2>") => (Strip(l), 16, true),
                var l when l.StartsWith("<h3>") => (Strip(l), 14, true),
                _ => (Strip(line), 11, false),
            };
            if (plain.Length == 0) continue;
            yield return new Line(plain, size, bold);
        }

        static string Strip(string s) => s
            .Replace("<h1>", "").Replace("<h2>", "").Replace("<h3>", "")
            .Replace("<p>", "").Replace("<b>", "").Replace("</b>", "")
            .Replace("<i>", "").Replace("</i>", "").Trim();
    }
}

/// <summary>DOC-02 PdfMergeSplit: склейка архивов / выбор страниц (§4.13, pdfpig).</summary>
[Block("DOC.PdfMergeSplit", "1.0.0", Category = "DOC", DisplayName = "PdfMergeSplit (склейка/страницы)")]
public sealed class PdfMergeSplitBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "DOC.PdfMergeSplit";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "mode": { "type": "string", "enum": ["merge", "split"], "default": "merge" },
            "files": { "type": "array", "items": { "type": "string" },
                       "title": "fileRef-ы для merge (выражения)" },
            "file": { "type": "string", "title": "fileRef для split (выражение)" },
            "pages": { "type": "string", "title": "Страницы для split: 1-3,5" },
            "targetField": { "type": "string", "default": "pdfRef" }
          }
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var mode = ctx.Config.Get<string>("mode") ?? "merge";
        var targetField = ctx.Config.Get<string>("targetField") ?? "pdfRef";
        using var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();

        if (mode == "merge")
        {
            var files = (ctx.Config.Get<JsonArray?>("files") ?? [])
                .Select(f => Engine.Interpolate(f?.ToString() ?? "", ectx)).ToList();
            if (files.Count == 0)
                throw new InvalidOperationException("DOC.PdfMergeSplit: config.files пуст (merge)");
            foreach (var fileRef in files)
            {
                ct.ThrowIfCancellationRequested();
                using var source = await OpenPdfAsync(ctx, fileRef, ct);
                for (var pageNumber = 1; pageNumber <= source.NumberOfPages; pageNumber++)
                    builder.AddPage(source, pageNumber);
            }
        }
        else
        {
            var fileRef = Engine.Interpolate(ctx.Config.Get<string>("file")
                ?? throw new InvalidOperationException("DOC.PdfMergeSplit: config.file обязателен (split)"), ectx);
            var pages = ParsePages(ctx.Config.Get<string>("pages") ?? "");
            using var source = await OpenPdfAsync(ctx, fileRef, ct);
            foreach (var pageNumber in pages.Where(p => p >= 1 && p <= source.NumberOfPages))
                builder.AddPage(source, pageNumber);
        }

        var pdfBytes = builder.Build();
        var newRef = await ctx.Binary.PutAsync(new MemoryStream(pdfBytes), "application/pdf", ct);

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject
            {
                ["pdfRef"] = newRef,
                [targetField] = newRef,
                ["pages"] = builder.Pages.Count,
            }),
        ]});
    }

    private static async Task<UglyToad.PdfPig.PdfDocument> OpenPdfAsync(BlockContext ctx, string fileRef, CancellationToken ct)
    {
        await using var stream = await ctx.Binary.GetAsync(fileRef, ct);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        return UglyToad.PdfPig.PdfDocument.Open(buffer.ToArray());
    }

    internal static IEnumerable<int> ParsePages(string spec)
    {
        foreach (var part in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Contains('-') && part.Split('-') is [var from, var to] &&
                int.TryParse(from, out var start) && int.TryParse(to, out var end))
            {
                for (var page = start; page <= end; page++) yield return page;
            }
            else if (int.TryParse(part, out var single))
                yield return single;
        }
    }
}

/// <summary>DOC-03 PdfExtractText: текст по страницам (§4.13, pdfpig Words).</summary>
[Block("DOC.PdfExtractText", "1.0.0", Category = "DOC", DisplayName = "PdfExtractText (текст PDF)")]
public sealed class PdfExtractTextBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "DOC.PdfExtractText";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "file": { "type": "string", "title": "fileRef (выражение)" },
            "asItems": { "type": "boolean", "default": true, "title": "Страница — item (иначе текст в поле)" },
            "targetField": { "type": "string", "default": "text" }
          },
          "required": ["file"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var fileRef = Engine.Interpolate(ctx.Config.Get<string>("file")
            ?? throw new InvalidOperationException("DOC.PdfExtractText: config.file обязателен"), ectx);
        var targetField = ctx.Config.Get<string>("targetField") ?? "text";

        await using var stream = await ctx.Binary.GetAsync(fileRef, ct);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        using var document = UglyToad.PdfPig.PdfDocument.Open(buffer.ToArray());
        var pages = document.GetPages()
            .Select(p => new { Number = p.Number, Text = p.Text })
            .ToList();

        var asItems = ctx.Config.Get<bool?>("asItems") ?? true;
        List<Item> items;
        if (asItems)
        {
            items = [.. pages.Select(p => new Item(new JsonObject
            {
                ["page"] = p.Number,
                [targetField] = p.Text,
                ["fileRef"] = fileRef,
            }))];
        }
        else
        {
            items = [new Item(new JsonObject
            {
                [targetField] = string.Join("\n\n", pages.Select(p => p.Text)),
                ["pages"] = pages.Count,
            })];
        }
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}

/// <summary>DOC-04 PdfSign: подпись RSA-SHA256 по хэшу PDF-байтов (§4.13).
/// Честное ограничение: подпись хранится рядом (item), PAdES-встраивание
/// в структуру PDF — инфраструктура M5+; проверка — SEC.RsaVerify.</summary>
[Block("DOC.PdfSign", "1.0.0", Category = "DOC", DisplayName = "PdfSign (подпись PDF)")]
public sealed class PdfSignBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "DOC.PdfSign";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "file": { "type": "string", "title": "fileRef (выражение)" },
            "privateKeyField": { "type": "string", "default": "rsaPrivatePem" },
            "targetField": { "type": "string", "default": "signature" }
          },
          "required": ["file"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var fileRef = Engine.Interpolate(ctx.Config.Get<string>("file")
            ?? throw new InvalidOperationException("DOC.PdfSign: config.file обязателен"), ectx);
        var keyField = ctx.Config.Get<string>("privateKeyField") ?? "rsaPrivatePem";
        var targetField = ctx.Config.Get<string>("targetField") ?? "signature";

        var first = ctx.Input.Items.FirstOrDefault()
            ?? throw new InvalidOperationException("DOC.PdfSign: нужен item с PEM-ключом");
        var pem = first.Json[keyField]?.ToString()
            ?? throw new InvalidOperationException($"DOC.PdfSign: поле {keyField} обязательно (PEM)");

        await using var stream = await ctx.Binary.GetAsync(fileRef, ct);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        using var rsa = RSA.Create();
        rsa.ImportFromPem(pem);
        var signature = rsa.SignData(buffer.ToArray(),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var json = item.Json.DeepClone().AsObject();
            json[targetField] = Convert.ToBase64String(signature);
            json["fileRef"] = fileRef;
            json["algorithm"] = "RSA-SHA256 (PAdES-встраивание — M5+)";
            items.Add(new Item(json));
        }
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}

/// <summary>DOC-05 Ocr: распознавание текста на изображении через OpenAI-
/// совместимый vision-провайдера по креде (§4.13; локальный tesseract —
/// вне песочницы, задокументировано). Ответ: {text}.</summary>
[Block("DOC.Ocr", "1.0.0", Category = "DOC", DisplayName = "Ocr (распознавание)")]
public sealed class OcrBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "DOC.Ocr";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "file": { "type": "string", "title": "Изображение fileRef (выражение)" },
            "credential": { "type": "string", "title": "cred:// vision-провайдера (apiUrl)" },
            "url": { "type": "string", "title": "Endpoint напрямую (dev, без креды)" },
            "language": { "type": "string", "default": "ru" },
            "targetField": { "type": "string", "default": "ocrText" }
          },
          "required": ["file"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var fileRef = Engine.Interpolate(ctx.Config.Get<string>("file")
            ?? throw new InvalidOperationException("DOC.Ocr: config.file обязателен"), ectx);
        var language = Engine.Interpolate(ctx.Config.Get<string>("language") ?? "ru", ectx);
        var targetField = ctx.Config.Get<string>("targetField") ?? "ocrText";

        string apiUrl;
        if (ctx.Config.Get<string>("credential") is { Length: > 0 } credentialRef)
        {
            var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
            apiUrl = credential["apiUrl"]
                ?? throw new InvalidOperationException("DOC.Ocr: в креде нет поля apiUrl");
        }
        else
        {
            apiUrl = ctx.Config.Get<string>("url")
                ?? throw new InvalidOperationException("DOC.Ocr: нужен credential (cred://) или url");
        }

        await using var stream = await ctx.Binary.GetAsync(fileRef, ct);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        var payload = new JsonObject
        {
            ["image_base64"] = Convert.ToBase64String(buffer.ToArray()),
            ["language"] = language,
            ["task"] = "ocr",
        };

        using var client = ctx.Http.CreateClient("ocr");
        using var response = await client.PostAsync(
            $"{apiUrl.TrimEnd('/')}/ocr",
            new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        response.EnsureSuccessStatusCode();
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!.AsObject();
        var text = (string?)body["text"]
            ?? throw new InvalidOperationException("DOC.Ocr: провайдер не вернул text");

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var json = item.Json.DeepClone().AsObject();
            json[targetField] = text;
            items.Add(new Item(json));
        }
        if (items.Count == 0)   // действие с квитанцией
            items.Add(new Item(new JsonObject { [targetField] = text, ["fileRef"] = fileRef }));
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}
