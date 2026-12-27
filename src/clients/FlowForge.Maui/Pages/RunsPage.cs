// История запусков (§6): фильтр по статусу/сценарию, пагинация; тап → детали.
using FlowForge.ClientCore;
using Microsoft.Maui.Controls;

namespace FlowForge.Maui.Pages;

public sealed class RunsPage : ContentPage
{
    private readonly ListView _list;
    private readonly Picker _statusPicker;
    private readonly Label _totalLabel = new() { FontSize = 11, TextColor = Colors.Gray };
    private int _page = 1;
    private bool _loading;

    public RunsPage()
    {
        Title = Localization.T("run.history");
        _statusPicker = new Picker
        {
            Title = Localization.T("run.status"),
            ItemsSource = new[] { Localization.T("run.filter.all") ?? "Все", "Succeeded", "Failed", "Running", "Cancelled", "Paused" },
            SelectedIndex = 0,
        };
        _statusPicker.SelectedIndexChanged += (_, _) => { _page = 1; _ = LoadAsync(); };

        _list = new ListView(ListViewCachingStrategy.RecycleElement)
        {
            HasUnevenRows = true,
            ItemTemplate = new DataTemplate(() => BuildItemTemplate()),
        };
        _list.ItemSelected += async (_, e) =>
        {
            if (e.SelectedItem is RunSummary run)
            {
                _list.SelectedItem = null;
                await Navigation.PushAsync(new RunDetailPage(run.RunId, model: null, canvas: null));
            }
        };

        var prev = new Button { Text = "◀", FontSize = 12 };
        prev.Clicked += (_, _) => { if (_page > 1) { _page--; _ = LoadAsync(); } };
        var next = new Button { Text = "▶", FontSize = 12 };
        next.Clicked += (_, _) => { _page++; _ = LoadAsync(); };

        Content = new VerticalStackLayout
        {
            Children =
            {
                new HorizontalStackLayout { Padding = 6, Spacing = 8, Children = { _statusPicker, _totalLabel } },
                _list,
                new HorizontalStackLayout { Padding = 6, Spacing = 8, Children = { prev, next } },
            },
        };
    }

    private static View BuildItemTemplate()
    {
        var runId = new Label { FontSize = 11, FontAttributes = FontAttributes.Bold };
        runId.SetBinding(Label.TextProperty, "RunId");
        var wf = new Label { FontSize = 11, TextColor = Colors.Gray };
        wf.SetBinding(Label.TextProperty, "WorkflowName");
        var status = new Label { FontSize = 11 };
        status.SetBinding(Label.TextProperty, "Status");
        status.SetBinding(Label.TextColorProperty, "StatusColor");
        var info = new Label { FontSize = 10, TextColor = Colors.Gray };
        info.SetBinding(Label.TextProperty, "Summary");
        return new ViewCell
        {
            View = new VerticalStackLayout { Padding = 8, Children = { runId, wf, status, info } },
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var status = _statusPicker.SelectedIndex > 0
                ? (string?)_statusPicker.Items[_statusPicker.SelectedIndex]
                : null;
            var data = await AppState.Client.ListRunsAsync(status: status, page: _page, pageSize: 30);
            MainThread.BeginInvokeOnMainThread(() =>
            {
                _list.ItemsSource = data.Items.Select(RowSummary.From).ToList();
                _totalLabel.Text = $"total: {data.Total} · стр. {_page}";
            });
        }
        catch (Exception ex)
        {
            MainThread.BeginInvokeOnMainThread(() =>
                DisplayAlert("FlowForge", $"{Localization.T("err.network")}: {ex.Message}", "OK"));
        }
        finally
        {
            _loading = false;
        }
    }

    // ViewModel строки (цвет статуса для байндинга)
    private sealed record RowSummary(
        string RunId, string WorkflowName, string Status, string Summary, Color StatusColor)
    {
        public static RowSummary From(RunSummary r) => new(
            r.RunId, r.WorkflowName, r.Status,
            $"{r.StartedAt.LocalDateTime:yyyy-MM-dd HH:mm} · {r.NodesSucceeded}/{r.NodesTotal}" +
            (r.NodesFailed > 0 ? $" ⚠{r.NodesFailed}" : "") +
            (string.IsNullOrEmpty(r.Error) ? "" : $" · {r.Error}"),
            r.Status switch
            {
                "Succeeded" => Color.FromArgb("#16a34a"),
                "Failed" => Color.FromArgb("#dc2626"),
                "Running" => Color.FromArgb("#0284c7"),
                _ => Colors.Gray,
            });
    }
}
