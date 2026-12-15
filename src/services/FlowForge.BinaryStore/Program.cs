// FlowForge.BinaryStore — BinaryRef в S3/FS: дедупликация по sha256 в рамках тенанта,
// refCount, GC после TTL, шифрование at-rest, signed-URL ≤ 15 мин, стриминг 1 ГБ при ≤ 256 МБ памяти.
// M0: каркас хоста; basic-реализация (upload/download/refs/TTL) — M1.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();

var app = builder.Build();
app.MapGet("/healthz", () => "healthy");
app.MapGet("/info", () => new { service = "FlowForge.BinaryStore", stage = "M0", version = "0.1.0" });
app.Run();
