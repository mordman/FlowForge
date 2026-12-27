using System.Text;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Wordprocessing;
using FlowForge.Expressions;
using SixLabors.Fonts;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.Processing;
using Text = DocumentFormat.OpenXml.Wordprocessing.Text;

namespace FlowForge.Blocks.Std;

/// <summary>DOC-06 ExcelRead: xlsx → items (первая строка — заголовки) (§4.13, OpenXML).</summary>
[Block("DOC.ExcelRead", "1.0.0", Category = "DOC", DisplayName = "ExcelRead (чтение xlsx)")]
public sealed class ExcelReadBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "DOC.ExcelRead";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "file": { "type": "string", "title": "fileRef (выражение)" },
            "sheet": { "type": "string", "title": "Лист (имя; по умолчанию первый)" },
            "limit": { "type": "integer", "default": 10000 }
          },
          "required": ["file"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var fileRef = Engine.Interpolate(ctx.Config.Get<string>("file")
            ?? throw new InvalidOperationException("DOC.ExcelRead: config.file обязателен"), ectx);
        var sheetName = ctx.Config.Get<string>("sheet");
        var limit = Math.Max(1, ctx.Config.Get<int?>("limit") ?? 10_000);

        await using var stream = await ctx.Binary.GetAsync(fileRef, ct);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        buffer.Position = 0;
        using var document = SpreadsheetDocument.Open(buffer, isEditable: false);
        var workbook = document.WorkbookPart ?? throw new InvalidOperationException("нет WorkbookPart");
        var sheets = workbook.Workbook.Sheets?.Elements<Sheet>() ?? [];
        var sheet = sheetName is { Length: > 0 }
            ? sheets.FirstOrDefault(s => s.Name == sheetName)
                ?? throw new KeyNotFoundException($"лист {sheetName} не найден")
            : sheets.FirstOrDefault()
                ?? throw new InvalidOperationException("в книге нет листов");
        var worksheetPart = (WorksheetPart)workbook.GetPartById(sheet.Id!.Value!);
        var rows = worksheetPart.Worksheet
            .Descendants<Row>()
            .Where(r => r.Descendants<Cell>().Any())
            .ToList();
        var sharedStrings = workbook.GetPartsOfType<SharedStringTablePart>().Any()
            ? workbook.SharedStringTablePart!.SharedStringTable
            : null;

        var headers = ReadRow(rows.FirstOrDefault(), sharedStrings);
        var items = new List<Item>();
        foreach (var row in rows.Skip(1).Take(limit))
        {
            ct.ThrowIfCancellationRequested();
            var cells = ReadRow(row, sharedStrings);
            var json = new JsonObject();
            for (var i = 0; i < headers.Count; i++)
                json[$"col{i + 1}"] = headers[i];
            for (var i = 0; i < cells.Count; i++)
                json[headers.Count > i ? headers[i] : $"col{i + 1}"] = cells[i];
            items.Add(new Item(json));
        }
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }

    private static List<string> ReadRow(Row? row, SharedStringTable? sharedStrings)
    {
        if (row is null) return [];
        var values = new List<string>();
        foreach (var cell in row.Descendants<Cell>())
        {
            var value = cell.DataType == CellValues.SharedString && sharedStrings is not null
                ? sharedStrings.ChildElements[int.Parse(cell.CellValue!.Text)].InnerText
                : cell.CellValue?.Text ?? "";
            values.Add(value);
        }
        return values;
    }
}

/// <summary>DOC-07 ExcelWrite: items → xlsx (§4.13, OpenXML; колонки — из первого item или config.columns).</summary>
[Block("DOC.ExcelWrite", "1.0.0", Category = "DOC", DisplayName = "ExcelWrite (запись xlsx)")]
public sealed class ExcelWriteBlock : IBlock
{
    public string TypeId => "DOC.ExcelWrite";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "columns": { "type": "array",
              "items": { "type": "object",
                "properties": { "name": { "type": "string" }, "field": { "type": "string" } },
                "required": ["name", "field"] },
              "title": "Колонки (по умолчанию — все поля первого item)" },
            "targetField": { "type": "string", "default": "xlsxRef" }
          }
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var targetField = ctx.Config.Get<string>("targetField") ?? "xlsxRef";
        var columns = (ctx.Config.Get<JsonArray?>("columns") ?? [])
            .Select(c => c!.AsObject()).Select(c =>
                ((string?)c["name"] ?? "", (string?)c["field"] ?? "")).ToList();
        if (columns.Count == 0)
        {
            columns = (ctx.Input.Items.FirstOrDefault()?.Json ?? [])
                .Select(property => (property.Key, property.Key)).ToList();
        }
        if (columns.Count == 0)
            throw new InvalidOperationException("DOC.ExcelWrite: нет ни items, ни config.columns");

        using var buffer = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(buffer, SpreadsheetDocumentType.Workbook))
        {
            var workbookPart = document.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            var sheetPart = workbookPart.AddNewPart<WorksheetPart>();
            var sheetData = new SheetData();
            sheetPart.Worksheet = new Worksheet(sheetData);
            workbookPart.Workbook.Sheets = new Sheets(
                new Sheet { Id = workbookPart.GetIdOfPart(sheetPart), SheetId = 1, Name = "Данные" });

            var header = new Row();
            foreach (var (name, _) in columns)
                header.Append(new Cell
                {
                    DataType = CellValues.String,
                    CellValue = new CellValue(name),
                });
            sheetData.Append(header);

            foreach (var item in ctx.Input.Items)
            {
                ct.ThrowIfCancellationRequested();
                var row = new Row();
                foreach (var (_, field) in columns)
                    row.Append(new Cell
                    {
                        DataType = CellValues.String,
                        CellValue = new CellValue(item.Json[field]?.ToString() ?? ""),
                    });
                sheetData.Append(row);
            }
        }
        buffer.Position = 0;
        var fileRef = await ctx.Binary.PutAsync(buffer,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ct);

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var json = item.Json.DeepClone().AsObject();
            json[targetField] = fileRef;
            items.Add(new Item(json));
        }
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}

/// <summary>DOC-08 DocxTemplate: mail-merge {{поле}} по шаблону .docx (§4.13, OpenXML).</summary>
[Block("DOC.DocxTemplate", "1.0.0", Category = "DOC", DisplayName = "DocxTemplate (mail-merge)")]
public sealed class DocxTemplateBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "DOC.DocxTemplate";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "file": { "type": "string", "title": "Шаблон .docx fileRef (выражение)" },
            "values": { "type": "object", "title": "Поле → значение (выражения)" },
            "targetField": { "type": "string", "default": "docxRef" }
          },
          "required": ["file", "values"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var fileRef = Engine.Interpolate(ctx.Config.Get<string>("file")
            ?? throw new InvalidOperationException("DOC.DocxTemplate: config.file обязателен"), ectx);
        var values = ctx.Config.Get<JsonObject?>("values")
            ?? throw new InvalidOperationException("DOC.DocxTemplate: config.values обязателен");
        var targetField = ctx.Config.Get<string>("targetField") ?? "docxRef";

        await using var stream = await ctx.Binary.GetAsync(fileRef, ct);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        buffer.Position = 0;
        using (var document = WordprocessingDocument.Open(buffer, isEditable: true))
        {
            foreach (var (key, template) in values)
            {
                var value = Engine.Interpolate(template?.ToString() ?? "", ectx);
                foreach (var run in document.MainDocumentPart!.Document
                    .Descendants<Text>()
                    .Where(t => t.Text.Contains($"{{{{{key}}}}}", StringComparison.Ordinal)))
                {
                    run.Text = run.Text.Replace($"{{{{{key}}}}}", value);
                }
            }
        }
        buffer.Position = 0;
        var newRef = await ctx.Binary.PutAsync(buffer,
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document", ct);

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var json = item.Json.DeepClone().AsObject();
            json[targetField] = newRef;
            items.Add(new Item(json));
        }
        if (items.Count == 0)   // действие с квитанцией
            items.Add(new Item(new JsonObject { [targetField] = newRef }));
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}

/// <summary>DOC-09 ImageConvert: resize/смена формата (§4.13, ImageSharp).</summary>
[Block("DOC.ImageConvert", "1.0.0", Category = "DOC", DisplayName = "ImageConvert (изображение)")]
public sealed class ImageConvertBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "DOC.ImageConvert";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "file": { "type": "string", "title": "fileRef (выражение)" },
            "width": { "type": "integer", "minimum": 1 },
            "height": { "type": "integer", "minimum": 1 },
            "format": { "type": "string", "enum": ["png", "jpeg"], "default": "png" },
            "targetField": { "type": "string", "default": "imageRef" }
          },
          "required": ["file"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var fileRef = Engine.Interpolate(ctx.Config.Get<string>("file")
            ?? throw new InvalidOperationException("DOC.ImageConvert: config.file обязателен"), ectx);
        var format = ctx.Config.Get<string>("format") ?? "png";
        var targetField = ctx.Config.Get<string>("targetField") ?? "imageRef";

        await using var stream = await ctx.Binary.GetAsync(fileRef, ct);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        buffer.Position = 0;
        using var image = Image.Load(buffer.ToArray());
        if (ctx.Config.Get<int?>("width") is { } width && ctx.Config.Get<int?>("height") is { } height)
            image.Mutate(x => x.Resize(width, height));
        else if (ctx.Config.Get<int?>("width") is { } onlyWidth)
            image.Mutate(x => x.Resize(onlyWidth, 0));   // пропорции
        else if (ctx.Config.Get<int?>("height") is { } onlyHeight)
            image.Mutate(x => x.Resize(0, onlyHeight));

        using var output = new MemoryStream();
        if (format == "jpeg") await image.SaveAsJpegAsync(output, ct);
        else await image.SaveAsPngAsync(output, ct);
        output.Position = 0;
        var newRef = await ctx.Binary.PutAsync(output, $"image/{format}", ct);

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var json = item.Json.DeepClone().AsObject();
            json[targetField] = newRef;
            json["width"] = image.Width;
            json["height"] = image.Height;
            items.Add(new Item(json));
        }
        if (items.Count == 0)   // действие с квитанцией
            items.Add(new Item(new JsonObject
            {
                [targetField] = newRef,
                ["width"] = image.Width,
                ["height"] = image.Height,
            }));
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}

/// <summary>DOC-10 Watermark: текст-водяной знак на изображение (§4.13, ImageSharp+Drawing).</summary>
[Block("DOC.Watermark", "1.0.0", Category = "DOC", DisplayName = "Watermark (водяной знак)")]
public sealed class WatermarkBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "DOC.Watermark";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "file": { "type": "string", "title": "fileRef (выражение)" },
            "text": { "type": "string", "title": "Текст (выражение)" },
            "opacity": { "type": "number", "default": 0.35, "title": "Прозрачность 0..1" },
            "targetField": { "type": "string", "default": "imageRef" }
          },
          "required": ["file", "text"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var fileRef = Engine.Interpolate(ctx.Config.Get<string>("file")
            ?? throw new InvalidOperationException("DOC.Watermark: config.file обязателен"), ectx);
        var text = Engine.Interpolate(ctx.Config.Get<string>("text")
            ?? throw new InvalidOperationException("DOC.Watermark: config.text обязателен"), ectx);
        var opacity = Math.Clamp((float)(ctx.Config.Get<double?>("opacity") ?? 0.35), 0, 1);
        var targetField = ctx.Config.Get<string>("targetField") ?? "imageRef";

        await using var stream = await ctx.Binary.GetAsync(fileRef, ct);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        buffer.Position = 0;
        using var image = Image.Load(buffer.ToArray());
        var font = SystemFonts.CreateFont(DocFontSupport.ResolveFamilyName(), Math.Max(14, image.Width / 14));
        var brush = SixLabors.ImageSharp.Color.Black.WithAlpha(opacity);
        image.Mutate(x => x.DrawText(text, font, brush, new SixLabors.ImageSharp.PointF(16, image.Height - font.Size * 2)));

        using var output = new MemoryStream();
        await image.SaveAsPngAsync(output, ct);
        output.Position = 0;
        var newRef = await ctx.Binary.PutAsync(output, "image/png", ct);

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var json = item.Json.DeepClone().AsObject();
            json[targetField] = newRef;
            items.Add(new Item(json));
        }
        if (items.Count == 0)   // действие с квитанцией
            items.Add(new Item(new JsonObject { [targetField] = newRef }));
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}

/// <summary>DOC-11 QrGenerate: QR → PNG (§4.13, QRCoder).</summary>
[Block("DOC.QrGenerate", "1.0.0", Category = "DOC", DisplayName = "QrGenerate (QR-код)")]
public sealed class QrGenerateBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "DOC.QrGenerate";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "text": { "type": "string", "title": "Содержимое (выражение)" },
            "scale": { "type": "integer", "default": 4, "minimum": 1 },
            "targetField": { "type": "string", "default": "qrRef" }
          },
          "required": ["text"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var text = Engine.Interpolate(ctx.Config.Get<string>("text")
            ?? throw new InvalidOperationException("DOC.QrGenerate: config.text обязателен"), ectx);
        var scale = Math.Max(1, ctx.Config.Get<int?>("scale") ?? 4);
        var targetField = ctx.Config.Get<string>("targetField") ?? "qrRef";

        using var generator = new QRCoder.QRCodeGenerator();
        var code = generator.CreateQrCode(text, QRCoder.QRCodeGenerator.ECCLevel.M);
        var png = new QRCoder.PngByteQRCode(code).GetGraphic(scale);
        var fileRef = await ctx.Binary.PutAsync(new MemoryStream(png), "image/png", ct);

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var json = item.Json.DeepClone().AsObject();
            json[targetField] = fileRef;
            json["text"] = text;
            items.Add(new Item(json));
        }
        if (items.Count == 0)   // действие с квитанцией
            items.Add(new Item(new JsonObject { [targetField] = fileRef, ["text"] = text }));
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}

/// <summary>DOC-12 QrDecode: распознавание QR из PNG (§4.13, ZXing).</summary>
[Block("DOC.QrDecode", "1.0.0", Category = "DOC", DisplayName = "QrDecode (чтение QR)")]
public sealed class QrDecodeBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "DOC.QrDecode";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "file": { "type": "string", "title": "PNG fileRef (выражение)" },
            "targetField": { "type": "string", "default": "qrText" }
          },
          "required": ["file"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var fileRef = Engine.Interpolate(ctx.Config.Get<string>("file")
            ?? throw new InvalidOperationException("DOC.QrDecode: config.file обязателен"), ectx);
        var targetField = ctx.Config.Get<string>("targetField") ?? "qrText";

        await using var stream = await ctx.Binary.GetAsync(fileRef, ct);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        buffer.Position = 0;
        using var image = Image.Load(buffer.ToArray());
        using var pixelScope = image.CloneAs<SixLabors.ImageSharp.PixelFormats.Rgba32>();
        var pixels = new byte[image.Width * image.Height * 3];
        for (var y = 0; y < image.Height; y++)
            for (var x = 0; x < image.Width; x++)
            {
                var pixel = pixelScope[x, y];
                var index = (y * image.Width + x) * 3;
                pixels[index] = pixel.R;
                pixels[index + 1] = pixel.G;
                pixels[index + 2] = pixel.B;
            }

        var source = new ZXing.RGBLuminanceSource(pixels, image.Width, image.Height);
        var bitmap = new ZXing.Common.HybridBinarizer(source);
        var reader = new ZXing.QrCode.QRCodeReader();
        var result = reader.decode(new ZXing.BinaryBitmap(bitmap))
            ?? throw new InvalidOperationException("DOC.QrDecode: QR не найден на изображении");

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var json = item.Json.DeepClone().AsObject();
            json[targetField] = result.Text;
            items.Add(new Item(json));
        }
        if (items.Count == 0)   // действие с квитанцией
            items.Add(new Item(new JsonObject { [targetField] = result.Text }));
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}
