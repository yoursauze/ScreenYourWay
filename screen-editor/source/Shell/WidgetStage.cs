using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace JungleScreen;

internal partial class AtlasWindow
{
    private enum Handle { Move, TopLeft, TopRight, BottomLeft, BottomRight, Insert }
    private sealed record Gesture(WidgetContext Source, StudioWidget Widget, Point Anchor, Handle Action);
    private Gesture? gesture;
    private readonly Border outline = new()
    {
        BorderBrush = Paint("#B5A5FF"), BorderThickness = new Thickness(1.5),
        CornerRadius = new CornerRadius(5), IsHitTestVisible = false
    };
    private readonly Border[] grips = Enumerable.Range(0, 4).Select(_ => new Border
    {
        Background = Brushes.White, BorderBrush = Rust, BorderThickness = new Thickness(1),
        Width = 9, Height = 9, CornerRadius = new CornerRadius(2), IsHitTestVisible = false
    }).ToArray();

    private void WireStage()
    {
        Handles.Children.Add(outline);
        foreach (var grip in grips) Handles.Children.Add(grip);
        Handles.SizeChanged += (_, _) => CancelGesture();
        Handles.LostMouseCapture += (_, _) => CancelGesture();
        Handles.MouseLeave += (_, _) => { if (gesture == null) DrawSelection(Selection); };
        Handles.MouseLeftButtonDown += (_, e) =>
        {
            if (paused || gesture != null) return;
            Point point = e.GetPosition(Handles);
            var (widget, handle) = HitWidget(point);
            if (widget != null && !shown.Widgets.Contains(widget))
            {
                OpenTriggers();
                Feedback("Этот виджет появился по триггеру.");
                e.Handled = true;
                return;
            }
            SelectWidget(widget?.Id);
            e.Handled = true;
            if (e.ClickCount == 2)
            {
                if (widget == null) ToggleFullscreen();
                else EditWidget();
                return;
            }
            if (widget != null && Handles.CaptureMouse())
                gesture = new(shown, widget, point, handle);
        };
        Handles.MouseMove += (_, e) =>
        {
            Point point = e.GetPosition(Handles);
            if (gesture != null)
            {
                if (e.LeftButton != MouseButtonState.Pressed) { CancelGesture(); return; }
                var ghost = Project(gesture, point);
                DrawSelection(ghost, moving: true);
                Handles.Cursor = ghost == null ? Cursors.No : CursorFor(gesture.Action);
                return;
            }
            var (widget, handle) = HitWidget(point);
            Handles.Cursor = widget == null ? Cursors.Arrow : CursorFor(handle);
            if (Selection == null) DrawSelection(widget, hover: true);
        };
        Handles.MouseLeftButtonUp += (_, e) =>
        {
            if (gesture == null) return;
            FinishGesture(e.GetPosition(Handles));
            e.Handled = true;
        };
    }

    private void BeginInsertion(string kind)
    {
        if (gesture != null || !WidgetCards.IsEnabled || !Handles.CaptureMouse()) return;
        gesture = new(shown, StudioCatalog.Create(kind, shown.Layout), default, Handle.Insert);
        Handles.Focus();
        Handles.Cursor = Cursors.No;
    }

    private void CancelGesture()
    {
        gesture = null;
        if (Handles.IsMouseCaptured) Handles.ReleaseMouseCapture();
        Handles.Cursor = Cursors.Arrow;
        if (shown != null) UpdateSelection();
    }

    private void FinishGesture(Point at)
    {
        if (gesture is not { } drag) return;
        var placed = Project(drag, at);
        CancelGesture();
        if (placed == null || paused) return;
        if (drag.Source != Current)
        {
            Feedback("Раскладка изменилась. Перенос отменён.");
            RefreshDocument();
            return;
        }
        if (drag.Action == Handle.Insert) PlaceWidget(drag.Source, placed);
        else if (placed != drag.Widget) StoreWidget(drag.Source, placed, false);
    }

    private static Cursor CursorFor(Handle handle) => handle switch
    {
        Handle.TopLeft or Handle.BottomRight => Cursors.SizeNWSE,
        Handle.TopRight or Handle.BottomLeft => Cursors.SizeNESW,
        Handle.Insert => Cursors.Cross,
        _ => Cursors.SizeAll
    };

    private Rect ScreenRect(StudioWidget w)
    {
        double sx = Handles.ActualWidth / 960, sy = Handles.ActualHeight / 480;
        return new Rect(w.X * sx, w.Y * sy, w.Width * sx, w.Height * sy);
    }

    private (StudioWidget? Widget, Handle Action) HitWidget(Point at)
    {
        if (Selection is { } selectedWidget)
        {
            var r = ScreenRect(selectedWidget);
            bool left = Math.Abs(at.X - r.Left) <= 8, right = Math.Abs(at.X - r.Right) <= 8;
            bool top = Math.Abs(at.Y - r.Top) <= Math.Min(8, r.Height / 3);
            bool bottom = Math.Abs(at.Y - r.Bottom) <= Math.Min(8, r.Height / 3);
            if (left && top) return (selectedWidget, Handle.TopLeft);
            if (left && bottom) return (selectedWidget, Handle.BottomLeft);
            if (right && top) return (selectedWidget, Handle.TopRight);
            if (right && bottom) return (selectedWidget, Handle.BottomRight);
            // The layer list can select a covered widget. Allow pulling it out again.
            if (r.Contains(at)) return (selectedWidget, Handle.Move);
        }
        return (VisibleWidgets.LastOrDefault(w => ScreenRect(w).Contains(at)), Handle.Move);
    }

    private StudioWidget? Project(Gesture drag, Point at)
    {
        if (Handles.ActualWidth < 1 || Handles.ActualHeight < 1) return null;
        StudioWidget w = drag.Widget;
        double sx = 960 / Handles.ActualWidth, sy = 480 / Handles.ActualHeight;
        if (drag.Action == Handle.Insert)
        {
            if (!new Rect(Handles.RenderSize).Contains(at)) return null;
            return Moved(w, (int)Math.Round(at.X * sx) - w.Width / 2, (int)Math.Round(at.Y * sy) - w.Height / 2);
        }
        int dx = (int)Math.Round((at.X - drag.Anchor.X) * sx);
        int dy = (int)Math.Round((at.Y - drag.Anchor.Y) * sy);
        if (drag.Action == Handle.Move) return Moved(w, w.X + dx, w.Y + dy);
        var min = StudioCatalog.Minimum(w.Kind);
        bool left = drag.Action is Handle.TopLeft or Handle.BottomLeft;
        bool top = drag.Action is Handle.TopLeft or Handle.TopRight;
        int x = left ? Math.Clamp(w.X + dx, 0, w.X + w.Width - min.Width) : w.X;
        int y = top ? Math.Clamp(w.Y + dy, 0, w.Y + w.Height - min.Height) : w.Y;
        return Resized(w with { X = x, Y = y }, left ? w.Width + w.X - x : w.Width + dx,
            top ? w.Height + w.Y - y : w.Height + dy);
    }

    private void DrawSelection(StudioWidget? widget, bool moving = false, bool hover = false)
    {
        bool visible = !paused && widget != null;
        outline.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        foreach (var grip in grips) grip.Visibility = visible && !hover ? Visibility.Visible : Visibility.Collapsed;
        if (!visible || widget == null) return;
        var r = ScreenRect(widget);
        outline.Width = r.Width;
        outline.Height = r.Height;
        outline.Opacity = hover ? .68 : 1;
        outline.Background = moving ? DragTint : null;
        Canvas.SetLeft(outline, r.X);
        Canvas.SetTop(outline, r.Y);
        for (int i = 0; i < grips.Length; i++)
        {
            Canvas.SetLeft(grips[i], Math.Clamp((i % 2 == 0 ? r.Left : r.Right) - 4.5, 0, Math.Max(0, Handles.ActualWidth - 9)));
            Canvas.SetTop(grips[i], Math.Clamp((i < 2 ? r.Top : r.Bottom) - 4.5, 0, Math.Max(0, Handles.ActualHeight - 9)));
        }
        if (moving) WidgetHint.Text = $"{widget.Width} × {widget.Height}";
    }

    private static readonly SolidColorBrush DragTint = Paint("#35B5A5FF");
}
