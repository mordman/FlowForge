// FlowForge.CredentialHub — учётные данные: шифрование AES-256-GCM, мастер-ключ в Vault/KMS,
// ротация без простоя, OAuth2-брокер (PKCE, refresh-lock), write-only API (GET — только маска).
// M0: каркас хоста; базовые типы auth — M1, OAuth2-брокер — M2.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();

var app = builder.Build();
app.MapGet("/healthz", () => "healthy");
app.MapGet("/info", () => new { service = "FlowForge.CredentialHub", stage = "M0", version = "0.1.0" });
app.Run();
