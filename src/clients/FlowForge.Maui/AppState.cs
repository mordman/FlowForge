// Состояние приложения: настройки (Preferences; токен — SecureStorage), клиент API, hub, pin-store, локализация.
using FlowForge.ClientCore;

namespace FlowForge.Maui;

public static class AppState
{
    public const string ServerUrlKey = "ff:server";
    public const string TokenKey = "ff:token";   // B10: SecureStorage (Keychain/Keystore), не plaintext-Preferences
    public const string LangKey = "ff:lang";

    public static string ServerUrl { get; private set; } = "http://localhost:5000";
    public static string Token { get; private set; } = "";
    public static Lang Language { get; private set; } = Lang.Ru;

    public static FlowForgeClient Client { get; private set; } = CreateClient();
    public static RunsHubClient Hub { get; private set; } = new(ServerUrl, () => Token);
    public static IPinStore Pins { get; private set; } = new InMemoryPinStore();

    public static event Action? SettingsChanged;

    static AppState()
    {
        Load();
    }

    public static void Load()
    {
        ServerUrl = Preferences.Get(ServerUrlKey, "http://localhost:5000");
        Language = Preferences.Get(LangKey, "ru") == "en" ? Lang.En : Lang.Ru;
        Localization.Current = Language;

        // B10 (аудит 2026-12-29): токен — в SecureStorage (шифрование ОС), а не в Preferences
        // (plaintext в SharedPreferences/NSUserDefaults). Миграция: старый plaintext-токен
        // выносим в SecureStorage и удаляем из Preferences. Task.Run — прочитать вне UI-потока.
        try
        {
            Token = Task.Run(() => SecureStorage.GetAsync(TokenKey)).GetAwaiter().GetResult() ?? "";
            var legacy = Preferences.Get(TokenKey, "");
            if (!string.IsNullOrEmpty(legacy))
            {
                Token = legacy;
                Task.Run(() => SecureStorage.SetAsync(TokenKey, legacy)).GetAwaiter().GetResult();
                Preferences.Remove(TokenKey);
            }
        }
        catch
        {
            Token = "";   // хранилище недоступно — живём без токена
        }
    }

    public static void Save(string serverUrl, string token, Lang lang)
    {
        ServerUrl = serverUrl;
        Token = token;
        Language = lang;
        Localization.Current = lang;
        Preferences.Set(ServerUrlKey, serverUrl);
        Preferences.Set(LangKey, lang == Lang.En ? "en" : "ru");
        try
        {
            if (!string.IsNullOrEmpty(token))
                Task.Run(() => SecureStorage.SetAsync(TokenKey, token)).GetAwaiter().GetResult();
            else
                SecureStorage.Remove(TokenKey);
        }
        catch
        {
            // хранилище недоступно — токен остаётся только в памяти процесса
        }
        var previousClient = Client;
        var previousHub = Hub;
        Client = CreateClient();
        Hub = new RunsHubClient(serverUrl, () => Token);
        SettingsChanged?.Invoke();
        previousClient.Dispose();   // прежний HttpClient не переживает смену адреса
        _ = previousHub.DisposeAsync();   // и hub-соединение тоже (не должен остаться жить параллельно)
    }

    private static FlowForgeClient CreateClient()
    {
        var http = new HttpClient { BaseAddress = new Uri(ServerUrl) };
        return new FlowForgeClient(http, Token);
    }
}
