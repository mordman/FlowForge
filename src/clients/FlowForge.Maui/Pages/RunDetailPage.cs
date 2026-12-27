// Детали запуска (§6): статусы узлов (на канвасе редактора при наличии), события,
// cancel/resume; live через SignalR /hubs/runs + поллинг-fallback.
using FlowForge.ClientCore;
using Microsoft.Maui.Controls;

namespace FlowForge.Maui.Pages;

public sealed class RunDetailPage : ContentPage
{
    private readonly string _runId;
    private readonly FlowCanvasView? _canvas;      // редактор: бейджи статусов на узлах
    private readonly CanvasModel? _model;
    private readonly Label _statusLabel = new() { FontAttributes = FontAttributes.Bold };
    private readonly Label _errorLabel = new() { FontSize = 11, TextColor = Color.FromArgb("#dc2626"), IsVisible = false };
    private readonly ListView _nodesList;
    private readonly ListView _eventsList;
    private RunResponse? _state;
    private Action<RunEventSignalr>? _hubListener;
    private CancellationTokenSource _polling = new();
    private bool _subscribed;

    public RunDetailPage(string runId, CanvasModel? model, FlowCanvasView? canvas)
    {
        _runId = runId;
        _model = model;
        _canvas = canvas;
        Title = $"{Localization.T("run.title")} {runId[..Math.Min(10, runId.Length)]}";

        _nodesList = new ListView(ListViewCachingStrategy.RecycleElement)
        {
            HasUnevenRows = true,
            ItemTemplate = new DataTemplate(() =>
            {
                var line = new Label { FontSize = 11 };
                line.SetBinding(Label.TextProperty, ".");
                return new ViewCell { View = new VerticalStackLayout { Padding = 4, Children = { line } } };
            }),
        };
        _eventsList = new ListView(ListViewCachingStrategy.RecycleElement)
        {
            HasUnevenRows = true,
            ItemTemplate = new DataTemplate(() =>
            {
                var line = new Label { FontSize = 10, TextColor = Colors.Gray };
                line.SetBinding(Label.TextProperty, ".");
                return new ViewCell { View = new VerticalStackLayout { Padding = 4, Children = { line } } };
            }),
        };

        var cancel = new Button { Text = Localization.T("run.cancel"), FontSize = 12 };
        cancel.Clicked += async (_, _) => await SafeAsync(() => AppState.Client.CancelRunAsync(_runId));
        var resume = new Button { Text = Localization.T("run.resume"), FontSize = 12 };
        resume.Clicked += async (_, _) => await SafeAsync(() => AppState.Client.ResumeRunAsync(_runId));

        Content = new VerticalStackLayout
        {
            Padding = 8,
            Children =
            {
                _statusLabel,
                _errorLabel,
                new HorizontalStackLayout { Spacing = 8, Margin = new Thickness(0, 6), Children = { cancel, resume } },
                new Label { Text = Localization.T("run.nodes"), FontAttributes = FontAttributes.Bold, FontSize = 12 },
                _nodesList,
                new Label { Text = Localization.T("run.events"), FontAttributes = FontAttributes.Bold, FontSize = 12, Margin = new Thickness(0, 10, 0, 0) },
                _eventsList,
            },
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _polling = new CancellationTokenSource();   // повторное появление страницы: поллинг жив снова
        await RefreshAsync();
        _ = SubscribeHubAsync();
        _ = PollLoopAsync();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _polling.Cancel();
        _subscribed = false;   // при повторном появлении страницы подписка восстановится
        if (_hubListener is not null)
            AppState.Hub.Unsubscribe(_runId, _hubListener);
    }

    private async Task PollLoopAsync()
    {
        try
        {
            while (!_polling.IsCancellationRequested
                && _state?.Status is null or "Pending" or "Running" or "Paused")
            {
                await Task.Delay(1500, _polling.Token);
                await RefreshAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // страница закрыта
        }
    }

    private async Task SubscribeHubAsync()
    {
        if (_subscribed) return;
        _subscribed = true;
        _hubListener = ev => { _ = RefreshAsync(); };
        try
        {
            await AppState.Hub.SubscribeAsync(_runId, _hubListener);
        }
        catch
        {
            // SignalR недоступен — остаётся поллинг
        }
    }

    private async Task RefreshAsync()
    {
        try
        {
            _state = await AppState.Client.GetRunAsync(_runId);
            var state = _state;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                _errorLabel.IsVisible = false;   // успешный опрос снимает ошибку
                _statusLabel.Text = $"{state.Status} · {state.Nodes.Count(n => n.Status == "Succeeded")}/{state.Nodes.Count}";
                _statusLabel.TextColor = state.Status switch
                {
                    "Succeeded" => Color.FromArgb("#16a34a"),
                    "Failed" => Color.FromArgb("#dc2626"),
                    "Running" => Color.FromArgb("#0284c7"),
                    _ => Colors.Gray,
                };
                _nodesList.ItemsSource = state.Nodes.Select(n =>
                {
                    var ports = n.Ports is { Count: > 0 }
                        ? " · ports " + string.Join(",", n.Ports.Select(kv => kv.Key + ":" + kv.Value))
                        : "";
                    var error = string.IsNullOrEmpty(n.Error) ? "" : " · " + n.Error;
                    return n.NodeId + ": " + n.Status + " (attempt " + n.Attempt + ")" + ports + error;
                }).ToList();
                _eventsList.ItemsSource = state.Events
                    .Select(e => $"{e.At.LocalDateTime:HH:mm:ss} {e.Type} {e.NodeId ?? ""} — {e.Message}").ToList();

                if (_canvas is not null && _model is not null)
                {
                    foreach (var node in state.Nodes)
                        _canvas.SetStatus(node.NodeId, node.Status);
                }
            });
        }
        catch (Exception ex)
        {
            // ошибка фонового опроса — строчная подпись вместо лавины алертов (алерт только для действий)
            MainThread.BeginInvokeOnMainThread(() =>
            {
                _errorLabel.Text = ex.Message;
                _errorLabel.IsVisible = true;
            });
        }
    }

    private async Task SafeAsync(Func<Task> action)
    {
        try
        {
            await action();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlert("FlowForge", ex.Message, "OK");
        }
    }
}
