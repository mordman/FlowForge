// Редактор сценария (§6) в MAUI: канвас + палитра + инспектор + тулбар.
// Полный функционал: drag&drop-вставка (тап по палитре), связи, VisualGroups,
// undo/redo, авто-раскладка, JSON-конфиг узла, опции §1.4, pin, Тест/Прод, запуск.
using FlowForge.ClientCore;
using Microsoft.Maui.Controls;
using System.Text.Json;

namespace FlowForge.Maui.Pages;

public sealed class EditorPage : ContentPage
{
    private readonly FlowCanvasView _canvas = new();
    private readonly ListView _palette;
    private readonly Label _statusLabel = new() { FontSize = 11, TextColor = Colors.Gray };
    private readonly Entry _titleEntry = new();
    private readonly Editor _configEditor = new() { HeightRequest = 130, FontFamily = "monospace" };
    private readonly Picker _modePicker;
    private readonly Button _saveButton, _undoButton, _redoButton, _connectButton, _deleteButton;

    private CanvasModel? _model;
    private readonly UndoStack<CanvasModel> _undo = new();
    private string? _selectedNodeId;
    private string? _pendingLinkFrom;
    private bool _dirty;

    public EditorPage(string workflowId)
    {
        Title = workflowId;
        _modePicker = new Picker { Title = "Режим", ItemsSource = new[] { "test", "prod" }, SelectedIndex = 0 };

        _saveButton = new Button { Text = Localization.T("ed.save"), FontSize = 12 };
        _saveButton.Clicked += (_, _) => { _ = SaveAsync(); };
        _undoButton = new Button { Text = Localization.T("ed.undo"), FontSize = 12 };
        _undoButton.Clicked += (_, _) => Undo();
        _redoButton = new Button { Text = Localization.T("ed.redo"), FontSize = 12 };
        _redoButton.Clicked += (_, _) => Redo();
        var runButton = new Button { Text = $"{Localization.T("ed.run")} ▶", FontSize = 12 };
        runButton.Clicked += (_, _) => { _ = RunAsync(); };
        var layoutButton = new Button { Text = Localization.T("ed.autoLayout"), FontSize = 12 };
        layoutButton.Clicked += (_, _) => { if (_model is not null) { DslModel.AutoLayout(_model); Snapshot(); _canvas.Invalidate(); } };
        var groupButton = new Button { Text = Localization.T("ed.group"), FontSize = 12 };
        groupButton.Clicked += async (_, _) => await GroupSelectedAsync();
        _connectButton = new Button { Text = "⇄", FontSize = 12 };
        _connectButton.Clicked += (_, _) => StartLink();
        _deleteButton = new Button { Text = Localization.T("ed.delete"), FontSize = 12 };
        _deleteButton.Clicked += (_, _) => DeleteSelected();

        _titleEntry.TextChanged += (_, _) =>
        {
            if (_model?.Find(_selectedNodeId ?? "") is { } node)
                node.Title = _titleEntry.Text;
        };
        _configEditor.TextChanged += (_, _) =>
        {
            if (_model?.Find(_selectedNodeId ?? "") is not { } node) return;
            try
            {
                var config = JsonSerializer.Deserialize<Dictionary<string, object?>>(_configEditor.Text);
                if (config is not null)
                {
                    node.Config = config;
                    _dirty = true;
                    _statusLabel.Text = "config: ok";
                }
            }
            catch
            {
                _statusLabel.Text = "config: не JSON";
            }
        };

        _canvas.NodeSelected += node =>
        {
            if (_pendingLinkFrom is not null && node is not null)
                OnTargetNodeTappedForLink(node.Id);
            else
                OnNodeSelected(node);
        };
        _canvas.ModelChanged += () => { _dirty = true; _statusLabel.Text = "изменено"; };

        _palette = new ListView(ListViewCachingStrategy.RecycleElement)
        {
            HeightRequest = 120,
            BackgroundColor = Color.FromArgb("#f8fafc"),
            ItemTemplate = new DataTemplate(() =>
            {
                var name = new Label { FontSize = 11, FontAttributes = FontAttributes.Bold };
                name.SetBinding(Label.TextProperty, "DisplayName");
                var type = new Label { FontSize = 9, TextColor = Colors.Gray };
                type.SetBinding(Label.TextProperty, "TypeId");
                return new ViewCell
                {
                    View = new VerticalStackLayout { Padding = 6, Children = { name, type } },
                };
            }),
        };
        _palette.ItemSelected += (_, e) =>
        {
            if (e.SelectedItem is BlockDescriptor block)
            {
                _palette.SelectedItem = null;
                AddNode(block);
            }
        };

        var toolbar = new FlexLayout
        {
            Direction = FlexDirection.Row,
            Wrap = FlexWrap.Wrap,
            Margin = 4,
            Children =
            {
                _saveButton, runButton, _modePicker, _undoButton, _redoButton,
                groupButton, layoutButton, _connectButton, _deleteButton,
            },
        };

        var inspector = new VerticalStackLayout
        {
            Padding = 8,
            Children =
            {
                new Label { Text = Localization.T("ed.properties"), FontAttributes = FontAttributes.Bold, FontSize = 12 },
                _titleEntry,
                new Label { Text = Localization.T("ed.config"), FontSize = 11, TextColor = Colors.Gray },
                _configEditor,
                _statusLabel,
            },
        };

        var palettePanel = new VerticalStackLayout
        {
            Children =
            {
                new Label { Text = Localization.T("ed.toolbox"), FontSize = 11, TextColor = Colors.Gray },
                _palette,
            },
        };

        var grid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnit.Star) },
                new RowDefinition { Height = new GridLength(240) },
            },
        };
        Grid.SetRow(toolbar, 0);
        Grid.SetRow(palettePanel, 1);
        Grid.SetRow(_canvas, 2);
        Grid.SetRow(inspector, 3);
        grid.Children.Add(toolbar);
        grid.Children.Add(palettePanel);
        grid.Children.Add(_canvas);
        grid.Children.Add(inspector);
        Content = grid;

        _ = LoadAsync(workflowId);
    }

    private async Task LoadAsync(string workflowId)
    {
        try
        {
            var dsl = await AppState.Client.GetWorkflowAsync(workflowId);
            _model = DslModel.FromDsl(dsl);
            _canvas.Model = _model;
            _undo.Push(_model);
            var blocks = await AppState.Client.ListBlocksAsync();
            MainThread.BeginInvokeOnMainThread(() =>
            {
                _palette.ItemsSource = blocks;
                Title = dsl.Metadata?.Name ?? workflowId;
            });
        }
        catch (Exception ex)
        {
            await DisplayAlert("FlowForge", $"{Localization.T("err.network")}: {ex.Message}", "OK");
        }
    }

    private void AddNode(BlockDescriptor block)
    {
        if (_model is null) return;
        var id = $"n{_model.Nodes.Count + 1}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 10000}";
        var node = new CanvasNode
        {
            Id = id,
            Type = block.TypeId,
            Version = block.Version,
            Title = block.DisplayName ?? block.TypeId,
            X = 60 + (_model.Nodes.Count % 5) * 190,
            Y = 60 + (_model.Nodes.Count / 5) * 100,
            Config = [],
        };
        _model.Nodes.Add(node);
        Snapshot();
        _canvas.Invalidate();
        _selectedNodeId = id;
        OnNodeSelected(node);
    }

    private void OnNodeSelected(CanvasNode? node)
    {
        _selectedNodeId = node?.Id;
        _titleEntry.Text = node?.TitleOrId ?? "";
        _configEditor.Text = node is null ? "" : JsonSerializer.Serialize(node.Config, new JsonSerializerOptions { WriteIndented = true });
        _statusLabel.Text = node is null ? "" : node.Type;
    }

    private void StartLink()
    {
        if (_selectedNodeId is null)
        {
            _statusLabel.Text = "выберите узел-источник";
            return;
        }
        _pendingLinkFrom = _selectedNodeId;
        _statusLabel.Text = "связь: тапните узел-приёмник";
    }

    private void OnTargetNodeTappedForLink(string nodeId)
    {
        if (_pendingLinkFrom is not null && _pendingLinkFrom != nodeId && _model is not null)
        {
            if (!_model.Edges.Any(e => e.From == _pendingLinkFrom && e.To == nodeId))
                _model.Edges.Add(new CanvasEdge { From = _pendingLinkFrom, To = nodeId });
            Snapshot();
            _canvas.Invalidate();
            _statusLabel.Text = "связь создана";
        }
        _pendingLinkFrom = null;
    }

    private async Task GroupSelectedAsync()
    {
        if (_model is null || _selectedNodeId is null) return;
        var title = await DisplayPromptAsync("FlowForge", Localization.T("ed.group"));
        if (string.IsNullOrWhiteSpace(title)) return;
        DslModel.GroupNodes(_model, [_selectedNodeId], title);
        Snapshot();
        _canvas.Invalidate();
    }

    private void DeleteSelected()
    {
        if (_model is null || _selectedNodeId is null) return;
        _model.Nodes.RemoveAll(n => n.Id == _selectedNodeId);
        _model.Edges.RemoveAll(e => e.From == _selectedNodeId || e.To == _selectedNodeId);
        foreach (var group in _model.VisualGroups)
            group.Children.Remove(_selectedNodeId);
        _selectedNodeId = null;
        OnNodeSelected(null);
        Snapshot();
        _canvas.Invalidate();
    }

    private void Snapshot()
    {
        if (_model is null) return;
        _undo.Push(_model);
        _dirty = true;
    }

    private void Undo()
    {
        if (_undo.TryUndo(out var previous))
        {
            _model = previous;
            _canvas.Model = _model;
            _canvas.ResetView();
        }
    }

    private void Redo()
    {
        if (_undo.TryRedo(out var next))
        {
            _model = next;
            _canvas.Model = _model;
            _canvas.ResetView();
        }
    }

    private async Task SaveAsync()
    {
        if (_model is null) return;
        try
        {
            await AppState.Client.PutWorkflowAsync(_model.WorkflowId, DslModel.ToDsl(_model));
            _dirty = false;
            _statusLabel.Text = $"{Localization.T("ed.save")}: OK";
        }
        catch (Exception ex)
        {
            await DisplayAlert("FlowForge", ex.Message, "OK");
        }
    }

    private async Task RunAsync()
    {
        if (_model is null) return;
        await SaveAsync();
        try
        {
            var environment = _modePicker.SelectedIndex == 0 ? "test" : null;
            var result = await AppState.Client.StartRunAsync(_model.WorkflowId, environment);
            var runId = result.GetProperty("runId").GetString();
            _statusLabel.Text = $"{Localization.T("run.title")}: {runId}";
            await Navigation.PushAsync(new RunDetailPage(runId!, _model, _canvas));
        }
        catch (Exception ex)
        {
            await DisplayAlert("FlowForge", ex.Message, "OK");
        }
    }

}
