// Настройки (§6 RU/EN): адрес сервера, токен, язык.
using FlowForge.ClientCore;
using Microsoft.Maui.Controls;

namespace FlowForge.Maui.Pages;

public sealed class SettingsPage : ContentPage
{
    private readonly Entry _serverEntry;
    private readonly Entry _tokenEntry;
    private readonly Picker _langPicker;
    private readonly Label _status = new() { FontSize = 12, TextColor = Color.FromArgb("#0284c7") };

    public SettingsPage()
    {
        Title = Localization.T("nav.settings");
        _serverEntry = new Entry { Text = AppState.ServerUrl, Placeholder = "http://localhost:5000" };
        _tokenEntry = new Entry { Text = AppState.Token, IsPassword = true, Placeholder = "Bearer" };
        _langPicker = new Picker
        {
            Title = Localization.T("set.lang"),
            ItemsSource = new[] { "ru", "en" },
            SelectedIndex = AppState.Language == Lang.En ? 1 : 0,
        };

        var save = new Button { Text = Localization.T("set.save") };
        save.Clicked += (_, _) => Save();

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 14,
                Spacing = 10,
                Children =
                {
                    new Label { Text = Localization.T("set.server") },
                    _serverEntry,
                    new Label { Text = Localization.T("set.token") },
                    _tokenEntry,
                    new Label { Text = Localization.T("set.lang") },
                    _langPicker,
                    save,
                    _status,
                },
            },
        };
    }

    private void Save()
    {
        var lang = _langPicker.SelectedIndex == 1 ? Lang.En : Lang.Ru;
        AppState.Save(
            string.IsNullOrWhiteSpace(_serverEntry.Text) ? "http://localhost:5000" : _serverEntry.Text.Trim(),
            _tokenEntry.Text ?? "",
            lang);
        _status.Text = Localization.T("set.saved");
    }
}
