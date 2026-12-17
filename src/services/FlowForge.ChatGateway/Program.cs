// FlowForge.ChatGateway — 13/13. Чаты/формы/согласования: SignalR, токены single-use.
// M2.4b: чаты ко-хостятся в FlowForge.Gateway (§8 допускает co-hosting при сохранении
// контрактов): /hubs/chat + /api/v1/chats/* + /widget. Контракты (IChatSessionStore,
// IChatNotifier, IFormTicketStore) живут в SDK — вынос в отдельный сервис (M3) подменяет
// DI-регистрации, не меняя блоки INT.*. М1-план слоёв Domain→Application→Infrastructure→Api
// выполняется при выносе.

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHealthChecks();
var app = builder.Build();

app.MapGet("/healthz", () => Results.Ok(new {
    service = "FlowForge.ChatGateway",
    stage = "M0-skeleton",
}));

await app.RunAsync();
