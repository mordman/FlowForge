// Канвас MAUI (§6): GraphicsView + ICanvas — узлы/рёбра/группы, статусы запуска,
// pan/pinch/tap-жесты, выбор и перетаскивание узлов. Логика модели — ClientCore.
using FlowForge.ClientCore;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace FlowForge.Maui.Canvas;

public sealed class NodeStatusInfo
{
    public string? Status { get; init; }
}

public sealed class CanvasHit
{
    public CanvasNode? Node { get; init; }
    public VisualGroup? Group { get; init; }
}

public sealed class FlowCanvasView : ContentView
{
    private readonly CanvasDrawable _drawable = new();
    private readonly GraphicsView _graphics;

    // Жесты
    private double _startX, _startY;
    private string? _dragNodeId;
    private bool _panningCanvas;

    public event Action<CanvasNode?>? NodeSelected;
    public event Action? ModelChanged;

    public CanvasModel Model
    {
        get => _drawable.Model;
        set
        {
            _drawable.Model = value;
            _drawable.Statuses.Clear();
            ResetView();
            _graphics.Invalidate();
        }
    }

    public FlowCanvasView()
    {
        _graphics = new GraphicsView { Drawable = _drawable };
        Content = _graphics;

        var tap = new TapGestureRecognizer();
        tap.Tapped += OnTap;
        var pan = new PanGestureRecognizer();
        pan.PanUpdated += OnPan;
        var pinch = new PinchGestureRecognizer();
        pinch.PinchUpdated += OnPinch;
        GestureRecognizers.Add(tap);
        GestureRecognizers.Add(pan);
        GestureRecognizers.Add(pinch);
    }

    public void SetStatus(string nodeId, string? status)
    {
        _drawable.Statuses[nodeId] = new NodeStatusInfo { Status = status };
        _graphics.Invalidate();
    }

    public void Invalidate() => _graphics.Invalidate();

    public void ResetView()
    {
        _drawable.OffsetX = 0;
        _drawable.OffsetY = 0;
        _drawable.Scale = 1;
    }

    // ── жесты ──────────────────────────────────────────────────────────────
    private void OnTap(object? sender, TappedEventArgs e)
    {
        var position = e.Position;
        if (position is null) return;
        var hit = HitTest(position.Value.X, position.Value.Y);
        if (hit?.Node is not null)
        {
            _drawable.SelectedId = hit.Node.Id;
            NodeSelected?.Invoke(hit.Node);
        }
        else
        {
            _drawable.SelectedId = null;
            NodeSelected?.Invoke(null);
        }
        _graphics.Invalidate();
    }

    private void OnPan(object? sender, PanUpdatedEventArgs e)
    {
        switch (e.StatusType)
        {
            case GestureStatus.Started:
            {
                // точка старта в мировых координатах недоступна в событии —
                // тянем выбранный узел, иначе панорамируем канвас
                _dragNodeId = _drawable.SelectedId;
                _panningCanvas = _dragNodeId is null;
                _startX = _drawable.OffsetX;
                _startY = _drawable.OffsetY;
                if (_drawable.Model?.Find(_dragNodeId ?? "") is { } node)
                {
                    _dragStartNodeX = node.X;
                    _dragStartNodeY = node.Y;
                }
                break;
            }
            case GestureStatus.Running:
            {
                if (_dragNodeId is not null && _drawable.Model?.Find(_dragNodeId) is { } node)
                {
                    node.X = Math.Max(0, _dragStartNodeX + e.TotalX / _drawable.Scale);
                    node.Y = Math.Max(0, _dragStartNodeY + e.TotalY / _drawable.Scale);
                    _graphics.Invalidate();
                }
                else
                {
                    _drawable.OffsetX = _startX + e.TotalX;
                    _drawable.OffsetY = _startY + e.TotalY;
                    _graphics.Invalidate();
                }
                break;
            }
            case GestureStatus.Completed:
            {
                if (_dragNodeId is not null)
                    ModelChanged?.Invoke();   // конец перетаскивания узла
                _dragNodeId = null;
                break;
            }
        }
    }

    private double _dragStartNodeX, _dragStartNodeY;

    private void OnPinch(object? sender, PinchGestureUpdatedEventArgs e)
    {
        _drawable.Scale = Math.Clamp(_drawable.Scale * e.Scale, 0.25, 2.5);
        _graphics.Invalidate();
    }

    private CanvasHit? HitTest(double screenX, double screenY)
    {
        var model = _drawable.Model;
        if (model is null) return null;
        var worldX = (screenX - _drawable.OffsetX) / _drawable.Scale;
        var worldY = (screenY - _drawable.OffsetY) / _drawable.Scale;
        foreach (var node in model.Nodes)
        {
            if (worldX >= node.X && worldX <= node.X + DslModel.NodeW
                && worldY >= node.Y && worldY <= node.Y + DslModel.NodeH)
                return new CanvasHit { Node = node };
        }
        foreach (var group in model.VisualGroups)
        {
            var (gx, gy, gw, gh) = DslModel.GroupBounds(model, group);
            if (worldX >= gx && worldX <= gx + gw && worldY >= gy && worldY <= gy + gh)
                return new CanvasHit { Group = group };
        }
        return null;
    }

    // ── отрисовка ──────────────────────────────────────────────────────────
    private sealed class CanvasDrawable : IDrawable
    {
        public CanvasModel? Model { get; set; }
        public Dictionary<string, NodeStatusInfo> Statuses { get; } = [];
        public string? SelectedId { get; set; }
        public double OffsetX { get; set; }
        public double OffsetY { get; set; }
        public double Scale { get; set; } = 1;

        public void Draw(ICanvas canvas, RectF dirtyRect)
        {
            canvas.FillColor = Colors.White;
            canvas.FillRectangle(dirtyRect);

            if (Model is null) return;

            canvas.SaveState();
            canvas.Translate((float)OffsetX, (float)OffsetY);
            canvas.Scale((float)Scale, (float)Scale);

            // VisualGroups
            foreach (var group in Model.VisualGroups)
            {
                var (gx, gy, gw, gh) = DslModel.GroupBounds(Model, group);
                canvas.StrokeColor = Color.FromArgb("#94a3b8");
                canvas.StrokeDashPattern = [6f, 4f];
                canvas.FillColor = Color.FromArgb(group.Color ?? "#e8f0fe");
                canvas.FillRoundedRectangle((float)gx, (float)gy, (float)gw, (float)gh, 10);
                canvas.DrawRoundedRectangle((float)gx, (float)gy, (float)gw, (float)gh, 10);
                canvas.FontColor = Color.FromArgb("#475569");
                canvas.FontSize = 13;
                canvas.DrawString(group.Title, (float)gx + 10, (float)gy + 8, (float)gw - 20, 20,
                    HorizontalAlignment.Left, VerticalAlignment.Top);
            }

            // Рёбра
            foreach (var edge in Model.Edges)
            {
                var from = Model.Find(edge.From);
                var to = Model.Find(edge.To);
                if (from is null || to is null) continue;
                var x1 = (float)(from.X + DslModel.NodeW);
                var y1 = (float)(from.Y + DslModel.NodeH / 2);
                var x2 = (float)to.X;
                var y2 = (float)(to.Y + DslModel.NodeH / 2);
                canvas.StrokeColor = edge.Type == "control"
                    ? Color.FromArgb("#f97316")
                    : Color.FromArgb("#0ea5e9");
                canvas.StrokeSize = edge.Type == "control" ? 2.5f : 2;
                var mid = (x1 + x2) / 2;
                var path = new PathF();
                path.MoveTo(x1, y1);
                path.CurveTo(new PointF(mid, y1), new PointF(mid, y2), x2, y2);
                canvas.DrawPath(path);
                if (!string.IsNullOrEmpty(edge.Condition) && edge.Condition != "onSuccess")
                {
                    canvas.FontColor = Color.FromArgb("#b45309");
                    canvas.FontSize = 11;
                    canvas.DrawString(edge.Condition!, mid, (y1 + y2) / 2 - 6,
                        HorizontalAlignment.Center);
                }
            }

            // Узлы
            foreach (var node in Model.Nodes)
            {
                var x = (float)node.X;
                var y = (float)node.Y;
                var w = (float)DslModel.NodeW;
                var h = (float)DslModel.NodeH;
                var color = Color.FromArgb(DslModel.CategoryColor(node.Type));
                var selected = node.Id == SelectedId;

                canvas.FillColor = Colors.White;
                canvas.StrokeColor = selected
                    ? Color.FromArgb("#0284c7")
                    : Statuses.TryGetValue(node.Id, out var st) && st.Status is not null
                        ? StatusColor(st.Status)
                        : Color.FromArgb("#e2e8f0");
                canvas.StrokeSize = selected ? 2.5f : 1.5f;
                canvas.FillRoundedRectangle(x, y, w, h, 8);
                canvas.DrawRoundedRectangle(x, y, w, h, 8);
                canvas.FillColor = color;
                canvas.FillRoundedRectangle(x, y, w, 4, 2);

                canvas.FontColor = Colors.Black;
                canvas.FontSize = 12;
                canvas.DrawString(node.TitleOrId, x + 10, y + 6, w - 16, 20,
                    HorizontalAlignment.Left, VerticalAlignment.Top, TextTruncation.CharacterWrap);
                canvas.FontColor = Color.FromArgb("#64748b");
                canvas.FontSize = 10;
                canvas.DrawString(node.Type, x + 10, y + 34, w - 16, 16,
                    HorizontalAlignment.Left, VerticalAlignment.Top, TextTruncation.CharacterWrap);

                if (Statuses.TryGetValue(node.Id, out var st2) && st2.Status is { } status)
                {
                    canvas.FontColor = StatusColor(status);
                    canvas.FontSize = 9;
                    canvas.DrawString(status, x + w - 58, y + 8, 50, 14,
                        HorizontalAlignment.Right, VerticalAlignment.Top);
                }
            }

            canvas.RestoreState();
        }

        private static Color StatusColor(string status) => status switch
        {
            "Succeeded" => Color.FromArgb("#16a34a"),
            "Failed" => Color.FromArgb("#dc2626"),
            "Running" => Color.FromArgb("#0284c7"),
            _ => Color.FromArgb("#64748b"),
        };
    }
}
