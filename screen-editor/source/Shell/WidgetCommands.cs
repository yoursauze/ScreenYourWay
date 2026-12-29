using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PathShape = System.Windows.Shapes.Path;

namespace JungleScreen;

internal partial class AtlasWindow
{
    // Commands target the same snapshot used for hit testing, including the resolved auto mode.
    private sealed record WidgetContext(StudioDocument Document, string Mode)
    {
        public StudioLayout Layout => Document.For(Mode);
        public StudioWidget[] Widgets => Layout.Widgets;
    }

    private WidgetContext Current => new(controller.Document, controller.ActiveMode);
    private WidgetContext shown = null!;
    private StudioTrigger[] shownTriggers = [];
    private string? selectedId;
    private sealed record HistoryEntry(StudioLayout Layout, string? SelectionId);
    private readonly List<HistoryEntry> history = new(), redoHistory = new();
    private WidgetContext? historyContext;
    private bool historyStep;
    private bool shownWidgets;
    private StudioWidget[] VisibleWidgets => controller.SceneState.ShowWidgets ? controller.Layout.Widgets : [];
    private StudioWidget? Selection => shown.Widgets.FirstOrDefault(w => w.Id == selectedId && VisibleWidgets.Contains(w));
    private Button previousLayer = null!, nextLayer = null!;
    private string feedback = "";
    private long feedbackUntil;

    private void Feedback(string text)
    {
        feedback = text;
        feedbackUntil = Environment.TickCount64 + 3400;
        UpdateCaption();
    }

    private static void DisableForDemo(Button b, string name)
    {
        b.IsEnabled = false;
        b.ToolTip = name + " · только при обычном запуске без --demo.";
        ToolTipService.SetShowOnDisabled(b, true);
        AutomationProperties.SetHelpText(b, (string)b.ToolTip);
    }

    private void SetupWidgets()
    {
        if (controller.IsDemo) DisableForDemo(Sensors, "Датчики");
        foreach (string kind in StudioCatalog.Kinds) WidgetCards.Children.Add(MakeCard(kind));
        if (controller.IsDemo) selectedId = VisibleWidgets.FirstOrDefault(w => w.Kind == "music")?.Id;
        Button Tool(string name, string geometry, Action command)
        {
            var icon = new PathShape { Data = Geometry.Parse(geometry), Stroke = Ink,
                StrokeThickness = 1.65, StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Width = 22, Height = 22, IsHitTestVisible = false };
            var button = MakeButton(name, command, icon);
            button.Width = 34;
            button.Padding = new Thickness(0);
            button.ToolTip = name;
            WidgetTools.Children.Add(button);
            return button;
        }
        previousLayer = Tool("На слой назад · Page Down", "M4,18 H18 M5,9 L11,15 17,9 M11,15 V3", () => ShiftLayer(-1));
        nextLayer = Tool("На слой вперёд · Page Up", "M4,4 H18 M5,13 L11,7 17,13 M11,7 V19", () => ShiftLayer(1));
        LibraryTitle.SizeChanged += (_, _) => RefreshShelfHint();
        WireStage();
        ShowGallery(true);
        controller.DocumentChanged += QueueDocumentRefresh;
        RefreshDocument();
    }

    private void QueueDocumentRefresh() => Dispatcher.InvokeAsync(() =>
    {
        if (!closed && (shown != Current || !ReferenceEquals(shownTriggers, controller.ActiveTriggers)))
            RefreshDocument();
    });

    private void ModeClick(object sender, RoutedEventArgs e)
    {
        if (paused) SetPaused(false);
        controller.SetMode((string)((Button)sender).Tag);
        RefreshDocument();
        if (controller.ActiveActions.Any(t => t.Action == "mode"))
            Feedback("Базовый режим выбран. Сейчас режим задаёт триггер.");
    }

    private void RefreshDocument()
    {
        var current = Current;
        shownWidgets = controller.SceneState.ShowWidgets;
        if (gesture != null && (!shownWidgets || gesture.Source != current ||
            (gesture.Action != Handle.Insert && !VisibleWidgets.Contains(gesture.Widget))))
        {
            CancelGesture();
            Feedback("Раскладка изменилась. Перенос отменён.");
        }
        bool game = current.Mode == "game";
        string name = game ? "Игровой" : "Обычный";
        if (shown != null && shown.Mode != current.Mode) selectedId = null;
        shown = current;
        shownTriggers = controller.ActiveTriggers;
        if (historyContext != shown)
        {
            history.Clear();
            redoHistory.Clear();
        }
        Undo.IsEnabled = CanStepHistory(history);
        Redo.IsEnabled = CanStepHistory(redoHistory);
        if (Selection == null) selectedId = null;
        bool forced = controller.ActiveActions.Any(t => t.Action == "mode");
        foreach (var b in new[] { WorkMode, GameMode, AutoMode })
            PickMix(b, (forced ? current.Mode : current.Document.Mode) == (string)b.Tag);
        if (current.Document.Mode == "auto" && !forced)
        {
            (game ? GameMode : WorkMode).Foreground = Rust;
            AutomationProperties.SetItemStatus(AutoMode, "Выбрано · " + name);
        }
        AutoMode.ToolTip = current.Document.Mode == "auto" ? "Сейчас · " + name : "Менять раскладку при запуске игры";
        WidgetCards.IsEnabled = !paused && shownWidgets && shown.Widgets.Length < 16;
        Handles.IsEnabled = !paused && shownWidgets;
        Handles.Visibility = shownWidgets ? Visibility.Visible : Visibility.Hidden;
        RefreshShelfHint();
        UpdateSelection();
        if (ScenarioOpen && scenarioContext != shown) ReadScenario();
        RefreshTriggers();
    }

    private void RefreshShelfHint()
    {
        if (shown == null) return;
        if (TriggersOpen)
        {
            ShelfHint.Text = LibraryTitle.ActualWidth >= 630 ? "Выберите шаблон или создайте свой" : "";
            return;
        }
        bool narrow = LibraryTitle.ActualWidth < 655;
        ShelfHint.Text = !shownWidgets ? "Виджеты скрыты · 3D" : paused ? "Пауза" : shown.Widgets.Length >= 16
            ? (narrow ? "Лимит 16" : "Лимит 16 виджетов. Удалите один.")
            : narrow ? "" : "Нажмите или перетащите на экран";
    }

    private void SelectWidget(string? id)
    {
        selectedId = id;
        UpdateSelection();
        Handles.Focus();
    }

    private void UpdateSelection()
    {
        StudioWidget? item = Selection;
        bool edit = item != null && !paused;
        int count = VisibleWidgets.Length;
        WidgetList.IsEnabled = !paused && count > 0;
        SelectionName.Text = $"На экране · {count}";
        AutomationProperties.SetName(WidgetList, SelectionName.Text + " · Выбрать виджет");
        ToolDivider.Visibility = WidgetTools.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        WidgetHint.Text = "960 × 480";
        WidgetHint.Visibility = Photo.Width < 280 && edit ? Visibility.Collapsed : Visibility.Visible;
        HighlightCard(edit ? item!.Kind : null);
        Inspect(edit ? item : null);
        if (item != null)
        {
            int index = Array.IndexOf(shown.Widgets, item);
            previousLayer.IsEnabled = index > 0;
            nextLayer.IsEnabled = index + 1 < shown.Widgets.Length;
        }
        AutomationProperties.SetItemStatus(Handles, WidgetHint.Text);
        DrawSelection(edit ? item : null);
    }

    private bool Commit(WidgetContext source, StudioWidget[] widgets, string? id, bool mergeDrag = false)
        => !paused && controller.SceneState.ShowWidgets &&
            CommitLayout(source, source.Layout with { Widgets = widgets }, id, mergeDrag);

    private bool CommitLayout(WidgetContext source, StudioLayout layout, string? id, bool mergeDrag = false)
    {
        string? error = null;
        var updated = source.Document.WithLayout(source.Mode, layout);
        if (source != Current || !controller.TryApply(updated, source.Document.Revision, false, out error))
        {
            Feedback(error ?? "Раскладка изменилась. Повторите действие.");
            RefreshDocument();
            return false;
        }
        if (!historyStep && !mergeDrag)
        {
            if (history.Count >= 48) history.RemoveAt(0);
            history.Add(new(source.Layout, selectedId));
            redoHistory.Clear();
        }
        var actual = Current;
        if (actual.Document.Revision == source.Document.Revision + 1 &&
            actual.Mode == source.Mode && ReferenceEquals(actual.Layout, layout))
            historyContext = actual;
        selectedId = id;
        RefreshDocument();
        return true;
    }

    private bool StoreWidget(WidgetContext source, StudioWidget widget, bool add, bool mergeDrag = false)
    {
        StudioWidget[] widgets = add ? [.. source.Widgets, widget] :
            source.Widgets.Select(w => w.Id == widget.Id ? widget : w).ToArray();
        return Commit(source, widgets, widget.Id, mergeDrag);
    }

    private void AddWidget(string kind)
    {
        if (!WidgetCards.IsEnabled || !controller.SceneState.ShowWidgets) return;
        PlaceWidget(shown, StudioCatalog.Create(kind, shown.Layout));
    }

    private void PlaceWidget(WidgetContext source, StudioWidget widget)
    {
        if (controller.ActiveActions.FirstOrDefault(r =>
            (r.Action is "hide" or "show") && r.Target == widget.Kind)?.Action == "hide")
        {
            Feedback("Виджет скрыт триггером. Отключите правило, чтобы добавить его.");
            return;
        }
        if (!StoreWidget(source, widget, true)) return;
        if (widget.Kind == "text") EditWidget();
        else Handles.Focus();
    }

    private void ShiftLayer(int step)
    {
        if (Selection is not { } item) return;
        int from = Array.IndexOf(shown.Widgets, item), to = from + step;
        if (to < 0 || to >= shown.Widgets.Length) return;
        StudioWidget[] widgets = [.. shown.Widgets];
        (widgets[from], widgets[to]) = (widgets[to], widgets[from]);
        if (Commit(shown, widgets, item.Id)) Handles.Focus();
    }

    private void RemoveWidget()
    {
        if (Selection is not { } item) return;
        if (Commit(shown, shown.Widgets.Where(w => w.Id != item.Id).ToArray(), null))
            Handles.Focus();
    }

    private void UndoClick(object sender, RoutedEventArgs e) => StepHistory(false);
    private void RedoClick(object sender, RoutedEventArgs e) => StepHistory(true);

    // Scenario edits share this history but do not change the widget array.
    private bool CanStepHistory(List<HistoryEntry> from) => !paused && from.Count > 0 &&
        (controller.SceneState.ShowWidgets || ReferenceEquals(from[^1].Layout.Widgets, shown.Widgets));

    private void StepHistory(bool redo)
    {
        if (gesture != null || historyContext != Current) return;
        var from = redo ? redoHistory : history;
        var to = redo ? history : redoHistory;
        if (!CanStepHistory(from)) return;
        var saved = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(new(shown.Layout, selectedId));
        historyStep = true;
        try
        {
            if (CommitLayout(shown, saved.Layout, saved.SelectionId)) Handles.Focus();
        }
        finally { historyStep = false; }
    }

    private static StudioWidget Resized(StudioWidget w, int width, int height)
    {
        var min = StudioCatalog.Minimum(w.Kind);
        return w with { Width = Math.Clamp(width, min.Width, 960 - w.X),
            Height = Math.Clamp(height, min.Height, 480 - w.Y) };
    }

    private static StudioWidget Moved(StudioWidget w, int x, int y) =>
        w with { X = Math.Clamp(x, 0, 960 - w.Width), Y = Math.Clamp(y, 0, 480 - w.Height) };

    private bool HandleWidgetKey(Key key, ModifierKeys modifiers)
    {
        if (paused || !controller.SceneState.ShowWidgets || gesture != null ||
            (modifiers & (ModifierKeys.Alt | ModifierKeys.Windows)) != 0) return false;
        if (key is Key.Z or Key.Y && modifiers == ModifierKeys.Control)
        {
            StepHistory(key == Key.Y);
            return true;
        }
        if (Selection is not { } item)
        {
            if (key is not (Key.Enter or Key.Space) || VisibleWidgets.Length == 0) return false;
            ShowWidgetList();
            return true;
        }
        int step = modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        switch (key)
        {
            case Key.Space: ShowWidgetList(); return true;
            case Key.Enter: EditWidget(); return true;
            case Key.Delete: RemoveWidget(); return true;
            case Key.PageUp: ShiftLayer(1); return true;
            case Key.PageDown: ShiftLayer(-1); return true;
            case Key.Left: case Key.Right: case Key.Up: case Key.Down:
                int dx = key == Key.Left ? -step : key == Key.Right ? step : 0;
                int dy = key == Key.Up ? -step : key == Key.Down ? step : 0;
                var next = modifiers.HasFlag(ModifierKeys.Control)
                    ? Resized(item, item.Width + dx, item.Height + dy)
                    : Moved(item, item.X + dx, item.Y + dy);
                if (next != item) StoreWidget(shown, next, false);
                return true;
            default: return false;
        }
    }
}
