using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using SixLabors.ImageSharp;
using DocumentFormat.OpenXml.Wordprocessing;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Blocks.Std.Tests;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M5.1d — DOC 12/12 (§4.13). Бинарные артефакты — in-memory IBinaryStore.</summary>
public sealed class DocBlocksTests
{
    private sealed class MemoryBinary : IBinaryStore
    {
        private readonly Dictionary<string, byte[]> _files = [];
        private int _counter;

        public Task<string> PutAsync(Stream stream, string? contentType, CancellationToken ct)
        {
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var reference = $"bin-{++_counter}";
            _files[reference] = buffer.ToArray();
            return Task.FromResult(reference);
        }

        public Task<Stream> GetAsync(string reference, CancellationToken ct)
            => Task.FromResult<Stream>(new MemoryStream(_files[reference]));

        public Task DeleteAsync(string reference, CancellationToken ct)
        {
            _files.Remove(reference);
            return Task.CompletedTask;
        }

        public byte[] Bytes(string reference) => _files[reference];
    }

    private static BlockContext Ctx(JsonObject config, IBinaryStore binary,
        IReadOnlyList<Item>? items = null) =>
        TestBlocks.Ctx(config, items: items, binary: binary);

    private static string PutText(IBinaryStore binary, string content, string contentType = "text/plain")
    {
        return binary.PutAsync(new MemoryStream(Encoding.UTF8.GetBytes(content)), contentType, CancellationToken.None)
            .GetAwaiter().GetResult();
    }

    [Fact]
    public async Task HtmlToPdf_renders_lines_and_ExtractText_reads_them()
    {
        var binary = new MemoryBinary();
        var html = "<h1>Отчёт</h1><p>Строка один</p><p>Строка <b>два</b></p>";
        var pdf = await new HtmlToPdfBlock().ExecuteAsync(Ctx(new JsonObject { ["html"] = html }, binary),
            CancellationToken.None);
        var pdfRef = (string?)pdf.Ports["main"].Single().Json["pdfRef"]!;
        Assert.True(binary.Bytes(pdfRef).Length > 500);   // настоящий PDF

        var extracted = await new PdfExtractTextBlock().ExecuteAsync(Ctx(new JsonObject
        { ["file"] = pdfRef, ["asItems"] = true }, binary), CancellationToken.None);
        var pages = extracted.Ports["main"];
        Assert.NotEmpty(pages);
        var text = string.Join("\n", pages.Select(p => (string?)p.Json["text"]!));
        Assert.Contains("Отчёт", text);
        Assert.Contains("Строка один", text);
        Assert.Contains("два", text);
    }

    [Fact]
    public async Task PdfMergeSplit_merges_two_pdfs_and_splits_pages()
    {
        var binary = new MemoryBinary();
        var refs = new List<string>();
        foreach (var title in new[] { "Первый", "Второй" })
        {
            var pdf = await new HtmlToPdfBlock().ExecuteAsync(Ctx(new JsonObject
            { ["html"] = $"<h1>{title}</h1><p>тело {title}</p>" }, binary), CancellationToken.None);
            refs.Add((string?)pdf.Ports["main"].Single().Json["pdfRef"]!);
        }

        var merged = await new PdfMergeSplitBlock().ExecuteAsync(Ctx(new JsonObject
        { ["mode"] = "merge", ["files"] = new JsonArray([.. refs.Select(r => (JsonNode?)r)]) }, binary),
            CancellationToken.None);
        Assert.Equal(2, (int)merged.Ports["main"].Single().Json["pages"]!);

        var split = await new PdfMergeSplitBlock().ExecuteAsync(Ctx(new JsonObject
        { ["mode"] = "split", ["file"] = refs[0], ["pages"] = "1" }, binary), CancellationToken.None);
        Assert.Equal(1, (int)split.Ports["main"].Single().Json["pages"]!);

        Assert.Equal([1], DocPages("1-1"));
        Assert.Equal([1, 2, 3, 5], DocPages("1-3,5"));
        return;

        static List<int> DocPages(string spec) => [.. PdfMergeSplitBlock.ParsePages(spec)];
    }

    [Fact]
    public async Task PdfSign_signs_bytes_verifiable_by_rsa()
    {
        var binary = new MemoryBinary();
        var pdf = await new HtmlToPdfBlock().ExecuteAsync(Ctx(new JsonObject
        { ["html"] = "<p>Договор №9</p>" }, binary), CancellationToken.None);
        var pdfRef = (string?)pdf.Ports["main"].Single().Json["pdfRef"]!;

        using var rsa = RSA.Create(2048);
        var signed = await new PdfSignBlock().ExecuteAsync(Ctx(new JsonObject
        { ["file"] = pdfRef, ["privateKeyField"] = "pem" }, binary,
            items:
            [
                new Item(new JsonObject
                {
                    ["pem"] = rsa.ExportPkcs8PrivateKeyPem(),
                    ["rsaPublicPem"] = rsa.ExportSubjectPublicKeyInfoPem(),
                }),
            ]), CancellationToken.None);
        var signature = (string?)signed.Ports["main"].Single().Json["signature"]!;
        Assert.NotEmpty(signature);

        var verified = await new RsaVerifyBlock().ExecuteAsync(TestBlocks.Ctx(new JsonObject
        { ["data"] = Convert.ToBase64String(binary.Bytes(pdfRef)), ["signatureField"] = "signature" },
            items: [new Item(signed.Ports["main"].Single().Json.DeepClone().AsObject())]),
            CancellationToken.None);
        Assert.True((bool)verified.Ports["main"].Single().Json["signatureValid"]!);
    }

    private sealed class OcrHttp : FlowForge.Blocks.IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new OcrHandler());

        private sealed class OcrHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                var body = new JsonObject
                {
                    ["text"] = "ТЕКСТ С КАРТИНКИ",
                    ["provider"] = "vision-fake",
                };
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
                });
            }
        }
    }

    [Fact]
    public async Task Ocr_calls_provider_and_puts_text()
    {
        var binary = new MemoryBinary();
        var imageRef = PutText(binary, "fake-image-bytes", "image/png");
        var result = await new OcrBlock().ExecuteAsync(
            TestBlocks.Ctx(new JsonObject { ["file"] = imageRef, ["url"] = "http://ocr" },
                binary: binary, http: new OcrHttp()),
            CancellationToken.None);
        Assert.Equal("ТЕКСТ С КАРТИНКИ", (string?)result.Ports["main"].Single().Json["ocrText"]!);
    }

    [Fact]
    public async Task Excel_roundtrip()
    {
        var binary = new MemoryBinary();
        var written = await new ExcelWriteBlock().ExecuteAsync(Ctx(new JsonObject
        {
            ["columns"] = new JsonArray(
                new JsonObject { ["name"] = "Товар", ["field"] = "item" },
                new JsonObject { ["name"] = "Кол-во", ["field"] = "qty" }),
        }, binary,
            items:
            [
                new Item(new JsonObject { ["item"] = "Винт", ["qty"] = "10" }),
                new Item(new JsonObject { ["item"] = "Гайка", ["qty"] = "25" }),
            ]), CancellationToken.None);
        var xlsxRef = (string?)written.Ports["main"][0].Json["xlsxRef"]!;
        Assert.True(binary.Bytes(xlsxRef).Length > 500);

        var read = await new ExcelReadBlock().ExecuteAsync(Ctx(new JsonObject
        { ["file"] = xlsxRef }, binary), CancellationToken.None);
        var rows = read.Ports["main"];
        Assert.Equal(2, rows.Count);
        Assert.Equal("Винт", (string?)rows[0].Json["Товар"]!);
        Assert.Equal("25", (string?)rows[1].Json["Кол-во"]!);
    }

    [Fact]
    public async Task DocxTemplate_replaces_placeholders()
    {
        // шаблон: создаём минимальный .docx с {{name}} через OpenXML
        using var template = new MemoryStream();
        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(new Paragraph(new Run(
                new Text("Уважаемый {{name}}, счёт №{{number}}")))));
            main.Document.Save();
        }
        template.Position = 0;
        var binary = new MemoryBinary();
        var templateRef = await binary.PutAsync(template,
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document", CancellationToken.None);

        var result = await new DocxTemplateBlock().ExecuteAsync(Ctx(new JsonObject
        {
            ["file"] = templateRef,
            ["values"] = new JsonObject { ["name"] = "Иван", ["number"] = "42" },
        }, binary), CancellationToken.None);
        var docxRef = (string?)result.Ports["main"].Single().Json["docxRef"]!;

        using var output = WordprocessingDocument.Open(new MemoryStream(binary.Bytes(docxRef)), true);
        var text = string.Concat(output.MainDocumentPart!.Document.Descendants<Text>().Select(t => t.Text));
        Assert.Equal("Уважаемый Иван, счёт №42", text);
    }

    [Fact]
    public async Task Image_convert_resize_and_watermark()
    {
        var binary = new MemoryBinary();
        using var source = new SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(100, 60);
        using var png = new MemoryStream();
        source.SaveAsPng(png);
        var imageRef = await binary.PutAsync(new MemoryStream(png.ToArray()), "image/png", CancellationToken.None);

        var resized = await new ImageConvertBlock().ExecuteAsync(Ctx(new JsonObject
        { ["file"] = imageRef, ["width"] = 50, ["height"] = 30 }, binary), CancellationToken.None);
        Assert.Equal(50, (int)resized.Ports["main"].Single().Json["width"]!);
        Assert.Equal(30, (int)resized.Ports["main"].Single().Json["height"]!);

        var watermarked = await new WatermarkBlock().ExecuteAsync(Ctx(new JsonObject
        { ["file"] = imageRef, ["text"] = "© FlowForge" }, binary), CancellationToken.None);
        Assert.NotEqual(imageRef, (string?)watermarked.Ports["main"].Single().Json["imageRef"]!);
        Assert.True(binary.Bytes((string?)watermarked.Ports["main"].Single().Json["imageRef"]!).Length
            > png.ToArray().Length);
    }

    [Fact]
    public async Task Qr_roundtrip_generate_then_decode()
    {
        var binary = new MemoryBinary();
        var generated = await new QrGenerateBlock().ExecuteAsync(Ctx(new JsonObject
        { ["text"] = "https://flowforge.local/doc/42", ["scale"] = 6 }, binary), CancellationToken.None);
        var qrRef = (string?)generated.Ports["main"].Single().Json["qrRef"]!;
        Assert.True(binary.Bytes(qrRef).Length > 100);

        var decoded = await new QrDecodeBlock().ExecuteAsync(Ctx(new JsonObject
        { ["file"] = qrRef }, binary), CancellationToken.None);
        Assert.Equal("https://flowforge.local/doc/42",
            (string?)decoded.Ports["main"].Single().Json["qrText"]!);
    }
}
