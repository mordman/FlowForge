// FlowForge.DeviceAgent — on-prem агент (§8 ТЗ, M4.2): подключается к Gateway
// /hubs/agent (SignalR reverse-tunnel), регистрирует устройства, исполняет HW-команды
// через драйвер. Драйвер — плагин: SimulatedHardwareGateway по умолчанию;
// Windows-драйверы (winspool/LibUsbDotNet/TWAIN/WIA) — за IHardwareGateway (M5+).
// Оффлайн-буфер результатов с досылкой и дедупликацией — AgentCommandProcessor.

using FlowForge.Blocks;
using FlowForge.DeviceAgent;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<IHardwareGateway, SimulatedHardwareGateway>();   // драйвер-плагин
builder.Services.AddSingleton<AgentCommandProcessor>();
builder.Services.AddHostedService<AgentClientService>();

var app = builder.Build();

app.MapGet("/healthz", () => Results.Ok(new
{
    service = "FlowForge.DeviceAgent",
    stage = "M4.2",
    tunnel = "SignalR /hubs/agent (reverse)",
}));

await app.RunAsync();

public partial class Program { }
