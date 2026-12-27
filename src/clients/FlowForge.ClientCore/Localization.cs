// Локализация клиентов (§6 RU/EN) — тот же словарь, что в веб-клиенте.
namespace FlowForge.ClientCore;

public enum Lang { Ru, En }

public static class Localization
{
    public static Lang Current { get; set; } = Lang.Ru;

    private static readonly Dictionary<string, string> Ru = new()
    {
        ["app.title"] = "FlowForge",
        ["nav.workflows"] = "Сценарии",
        ["nav.runs"] = "Запуски",
        ["nav.credentials"] = "Учётные данные",
        ["nav.webhooks"] = "Вебхуки",
        ["nav.settings"] = "Настройки",
        ["wf.new"] = "Новый сценарий",
        ["wf.none"] = "Нет сценариев",
        ["ed.save"] = "Сохранить",
        ["ed.run"] = "Запустить",
        ["ed.runTest"] = "Тест",
        ["ed.runProd"] = "Прод",
        ["ed.undo"] = "Отменить",
        ["ed.redo"] = "Повторить",
        ["ed.group"] = "Группа",
        ["ed.autoLayout"] = "Раскладка",
        ["ed.delete"] = "Удалить узел",
        ["ed.toolbox"] = "Блоки",
        ["ed.properties"] = "Параметры",
        ["ed.config"] = "Конфигурация (JSON)",
        ["ed.pin"] = "Закреплённые данные",
        ["ed.node.title"] = "Заголовок узла",
        ["run.title"] = "Запуск",
        ["run.status"] = "Статус",
        ["run.nodes"] = "Узлы",
        ["run.events"] = "События",
        ["run.cancel"] = "Отменить",
        ["run.resume"] = "Возобновить",
        ["run.empty"] = "Запусков нет",
        ["run.history"] = "История запусков",
        ["creds.title"] = "Учётные данные (write-only)",
        ["creds.upsert"] = "Сохранить",
        ["set.server"] = "Адрес сервера",
        ["set.lang"] = "Язык",
        ["set.token"] = "Bearer-токен",
        ["set.save"] = "Сохранить",
        ["set.saved"] = "Сохранено",
        ["login.connect"] = "Подключиться",
        ["st.succeeded"] = "Успех",
        ["st.failed"] = "Ошибка",
        ["st.running"] = "Идёт",
        ["st.pending"] = "Ожидает",
        ["st.cancelled"] = "Отменён",
        ["st.paused"] = "Пауза",
        ["err.network"] = "Сервер недоступен",
    };

    private static readonly Dictionary<string, string> En = new()
    {
        ["app.title"] = "FlowForge",
        ["nav.workflows"] = "Workflows",
        ["nav.runs"] = "Runs",
        ["nav.credentials"] = "Credentials",
        ["nav.webhooks"] = "Webhooks",
        ["nav.settings"] = "Settings",
        ["wf.new"] = "New workflow",
        ["wf.none"] = "No workflows",
        ["ed.save"] = "Save",
        ["ed.run"] = "Run",
        ["ed.runTest"] = "Test",
        ["ed.runProd"] = "Prod",
        ["ed.undo"] = "Undo",
        ["ed.redo"] = "Redo",
        ["ed.group"] = "Group",
        ["ed.autoLayout"] = "Layout",
        ["ed.delete"] = "Delete node",
        ["ed.toolbox"] = "Blocks",
        ["ed.properties"] = "Properties",
        ["ed.config"] = "Config (JSON)",
        ["ed.pin"] = "Pinned data",
        ["ed.node.title"] = "Node title",
        ["run.title"] = "Run",
        ["run.status"] = "Status",
        ["run.nodes"] = "Nodes",
        ["run.events"] = "Events",
        ["run.cancel"] = "Cancel",
        ["run.resume"] = "Resume",
        ["run.empty"] = "No runs",
        ["run.history"] = "Run history",
        ["creds.title"] = "Credentials (write-only)",
        ["creds.upsert"] = "Save",
        ["set.server"] = "Server URL",
        ["set.lang"] = "Language",
        ["set.token"] = "Bearer token",
        ["set.save"] = "Save",
        ["set.saved"] = "Saved",
        ["login.connect"] = "Connect",
        ["st.succeeded"] = "Success",
        ["st.failed"] = "Failed",
        ["st.running"] = "Running",
        ["st.pending"] = "Pending",
        ["st.cancelled"] = "Cancelled",
        ["st.paused"] = "Paused",
        ["err.network"] = "Server unreachable",
    };

    public static string T(string key)
    {
        var dict = Current == Lang.Ru ? Ru : En;
        return dict.TryGetValue(key, out var value) ? value : key;
    }
}
