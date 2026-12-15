// FlowForge.Scheduler — расписание: cron/interval, timezone/DST, misfire/overlap
// + Polling Manager: персистентный курсор + lease + dedup (защита от дублей при рестарте).
// M0: каркас хоста; планировщик и outbox-активация триггеров — M1.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();

var app = builder.Build();
app.MapGet("/healthz", () => "healthy");
app.MapGet("/info", () => new { service = "FlowForge.Scheduler", stage = "M0", version = "0.1.0" });
app.Run();
