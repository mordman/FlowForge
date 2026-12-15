// FlowForge.DeviceAgent — on-prem Windows-агент HW-блоков: печать (winspool/RAW),
// USB (VID/PID allow-list), HID, COM/RS-232, TWAIN/WIA; gRPC duplex, device-affinity,
// failover, офлайн-буфер задач с досылкой и дедупликацией.
// M0: каркас хоста; на M4 — переход на Worker-шаблон Windows-сервиса + симулятор оборудования.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();

var app = builder.Build();
app.MapGet("/healthz", () => "healthy");
app.MapGet("/info", () => new { service = "FlowForge.DeviceAgent", stage = "M0", version = "0.1.0" });
app.Run();
