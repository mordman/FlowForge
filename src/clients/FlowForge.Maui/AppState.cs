// Состояние приложения: настройки (Preferences), клиент API, hub, pin-store, локализация.
using FlowForge.ClientCore;

namespace FlowForge.Maui;

public static class AppState
{
    public const string ServerUrlKey = "ff:server";
    public const string TokenKey = "ff:token";
    public const string LangKey = "ff:lang";

    public static string ServerUrl { get; private set; } = "http://localhost:5000";
    public static string Token { get; private set; } = "";
    public static Lang Language { get; private set; } = Lang.Ru;

    public static FlowForgeClient Client { get; private set; } = CreateClient();
    public static RunsHubClient Hub { get; private set; } = new(ServerUrl);
    public static IPinStore Pins { get; private set; } = new InMemoryPinStore();

    public static event Action? SettingsChanged;

    static AppState()
    {
        Load();
    }

    public static void Load()
    {
        ServerUrl = Preferences.Get(ServerUrlKey, "http://localhost:5000");
        Token = Preferences.Get(TokenKey, "");
        Language = Preferences.Get(LangKey, "ru") == "en" ? Lang.En : Lang.Ru;
        Localization.Current = Language;
    }

    public static void Save(string serverUrl, string token, Lang lang)
    {
        ServerUrl = serverUrl;
        Token = token;
        Language = lang;
        Localization.Current = lang;
        Preferences.Set(ServerUrlKey, serverUrl);
        Preferences.Set(TokenKey, token);
        Preferences.Set(LangKey, lang == Lang.En ? "en" : "ru");
        var previousClient = Client;
        var previousHub = Hub;
        Client = CreateClient();
        Hub = new RunsHubClient(serverUrl);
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
