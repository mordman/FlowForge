// FlowForge.Workers — пулы исполнения блоков: io/cpu/etl/db/llm/messaging/внешние пакеты.
// Конвейер 10 middleware (sdk/FlowForge.Sdk/Pipeline.cs) оборачивает IBlock.ExecuteAsync.
// M0: каркас хоста; консьюмеры Wolverine + пулы — M1.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();

var app = builder.Build();
app.MapGet("/healthz", () => "healthy");
app.MapGet("/info", () => new { service = "FlowForge.Workers", stage = "M0", version = "0.1.0" });
app.Run();
