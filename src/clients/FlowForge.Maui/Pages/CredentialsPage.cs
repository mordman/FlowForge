// Креды (§7 write-only): список метаданных + upsert (PUT /credentials/{id}).
using FlowForge.ClientCore;
using Microsoft.Maui.Controls;
using System.Text.Json;

namespace FlowForge.Maui.Pages;

public sealed class CredentialsPage : ContentPage
{
    private readonly ListView _list;
    private readonly Entry _idEntry = new() { Placeholder = "id" };
    private readonly Picker _kindPicker;
    private readonly Editor _fieldsEditor = new() { HeightRequest = 120, FontFamily = "monospace" };
    private readonly Label _status = new() { FontSize = 11, TextColor = Colors.Gray };

    public CredentialsPage()
    {
        Title = Localization.T("creds.title");
        var kinds = new[] { "basic", "header", "apiKey", "oauth2-client-credentials", "oauth2-auth-code", "jwt", "certificate" };
        _kindPicker = new Picker { Title = "kind", ItemsSource = kinds, SelectedIndex = 0 };

        _list = new ListView(ListViewCachingStrategy.RecycleElement)
        {
            ItemTemplate = new DataTemplate(() =>
            {
                var id = new Label { FontSize = 12, FontAttributes = FontAttributes.Bold };
                id.SetBinding(Label.TextProperty, "Id");
                var kind = new Label { FontSize = 11, TextColor = Colors.Gray };
                kind.SetBinding(Label.TextProperty, "Kind");
                return new ViewCell { View = new VerticalStackLayout { Padding = 8, Children = { id, kind } } };
            }),
        };

        var save = new Button { Text = Localization.T("creds.upsert") };
        save.Clicked += async (_, _) => await UpsertAsync();
        _fieldsEditor.Text = "{\n  \"username\": \"\",\n  \"password\": \"\"\n}";

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 10,
                Children =
                {
                    new Label { Text = "write-only §7", FontSize = 10, TextColor = Colors.Gray },
                    _list,
                    new Label { Text = "новая/обновление:", FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 12, 0, 0) },
                    _idEntry,
                    _kindPicker,
                    _fieldsEditor,
                    save,
                    _status,
                },
            },
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var credentials = await AppState.Client.ListCredentialsAsync();
            MainThread.BeginInvokeOnMainThread(() => _list.ItemsSource = credentials);
        }
        catch (Exception ex)
        {
            MainThread.BeginInvokeOnMainThread(() =>
                DisplayAlert("FlowForge", $"{Localization.T("err.network")}: {ex.Message}", "OK"));
        }
    }

    private async Task UpsertAsync()
    {
        var id = _idEntry.Text?.Trim();
        if (string.IsNullOrEmpty(id))
        {
            _status.Text = "укажите идентификатор";
            return;
        }
        try
        {
            var fields = JsonSerializer.Deserialize<Dictionary<string, string>>(_fieldsEditor.Text);
            if (fields is null) throw new JsonException("не JSON");
            var kind = (string)_kindPicker.Items[_kindPicker.SelectedIndex];
            await AppState.Client.UpsertCredentialAsync(id, kind, fields);
            _status.Text = $"{Localization.T("set.saved")}";
            _idEntry.Text = "";
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _status.Text = $"{ex.Message}";
        }
    }
}
