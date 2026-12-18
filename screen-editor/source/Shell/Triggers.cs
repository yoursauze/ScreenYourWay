using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Item = JungleScreen.StudioLayersMenu.Item;

namespace JungleScreen;

internal partial class AtlasWindow
{
    private static readonly Item[] TriggerEvents =
    [
        new("app","Запущена программа"), new("game","Обнаружена игра"), new("music","Играет музыка"),
        new("temp","Температура CPU не ниже"), new("tempBelow","Температура CPU ниже"),
        new("load","Загрузка CPU не ниже"), new("loadBelow","Загрузка CPU ниже"), new("time","Время суток")
    ];
    private static readonly Item[] TriggerActions =
    [
        new("mode","Сменить режим"), new("show","Показать виджет"),
        new("hide","Скрыть виджет"), new("layer","Изменить параметр сцены")
    ];
    private static readonly Item[] TriggerModes = [new("game","Игровой"), new("work","Обычный")];
    private static readonly Item[] TriggerKinds = StudioCatalog.Kinds.Select(k => new Item(k, WidgetName(k))).ToArray();
    private static Item[]? triggerParameters;
    private static Item[] TriggerParameters => triggerParameters ??= Parameters.Select(item =>
        item.Key == "waterActivity" ? new Item(item.Key, "Движение воды") : item).ToArray();
    private static readonly StudioTrigger CsExample = new("cs2", "app", "mode", "game", ProcessName: "cs2.exe");
    private static readonly StudioTrigger HeatExample = new("heat", "temp", "layer", "waterActivity", Threshold: 75);
    private static readonly StudioTrigger MusicExample = new("music", "music", "show", "music");
    private static readonly StudioTrigger NightExample = new("night", "time", "layer", "lighting", Percent: 30);
    private static readonly Brush Mint = Paint("#79E5CE");
    private static readonly Brush Lilac = Paint("#C4B6FF");

    private bool TriggersOpen => TriggerScroll.Visibility == Visibility.Visible;
    private bool TriggerEditing => TriggerForm.Visibility == Visibility.Visible;
    private bool fillingTrigger, confirmRemove;
    private StudioTrigger[]? triggerDraftBase;
    private string? editingId;
    private StudioTrigger[]? rowsFor, activeRows;
    private StudioWidget[]? rowWidgets;
    private string? rowSimulation;
    private string ChosenEvent => TriggerEvent.SelectedValue as string ?? "app";
    private string ChosenAction => TriggerAction.SelectedValue as string ?? "mode";

    private void SetupTriggers()
    {
        CloseTriggers.Content = Glyph("X");
        TriggerEvent.ItemsSource = TriggerEvents;
        TriggerAction.ItemsSource = TriggerActions;
        TriggerEvent.SelectionChanged += (_, _) => { if (!fillingTrigger) DescribeTrigger(); };
        TriggerAction.SelectionChanged += (_, _) =>
        {
            if (fillingTrigger) return;
            SetTriggerTargets(null);
            DescribeTrigger();
        };
        TriggerTarget.SelectionChanged += (_, _) => { if (!fillingTrigger) DescribeTrigger(); };
        TriggerValue.ValueChanged += (_, _) => { if (!fillingTrigger) DescribeTrigger(); };
        foreach (var field in new[] { TriggerExe, TriggerThreshold, TriggerFrom, TriggerUntil })
            field.TextChanged += (_, _) => { if (!fillingTrigger) DescribeTrigger(); };

        AddTemplate(CsExample, "CS2", "Игровой режим", "Zap", "#463960");
        AddTemplate(MusicExample, "Музыка", "Показать трек", "Play", "#47364E");
        AddTemplate(HeatExample, "CPU ≥ 75 °C", "Бурление воды", "Waves", "#25434D");
        AddTemplate(NightExample, "22:00 – 07:00", "Приглушить свет", "Moon", "#2B3657");
    }

    private void AddTemplate(StudioTrigger rule, string name, string detail, string icon, string color)
    {
        var card = new DockPanel();
        var glyph = Glyph(icon, 22);
        glyph.Margin = new Thickness(0,0,13,0);
        card.Children.Add(glyph);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = name, FontSize = 16, FontWeight = FontWeights.SemiBold });
        text.Children.Add(new TextBlock { Text = detail, FontSize = 13, Margin = new Thickness(0,3,0,0),
            Foreground = Paint("#D0CFDC"), FontWeight = FontWeights.Normal });
        card.Children.Add(text);
        var box = new Viewbox { Child = card, StretchDirection = System.Windows.Controls.StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center };
        var b = MakeButton("Шаблон · " + name, () =>
        {
            var match = controller.Document.Triggers.FirstOrDefault(r =>
                (r with { Id = rule.Id, Enabled = true, AdditionalActions = null }) == rule);
            EditTrigger(match ?? rule, match?.Id);
        }, box);
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.VerticalContentAlignment = VerticalAlignment.Center;
        b.Background = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(color),
            Color.FromRgb(25,27,34), 62);
        b.BorderBrush = Paint("#4C4D60");
        b.BorderThickness = new Thickness(1);
        b.Margin = new Thickness(4,1,4,1);
        b.Padding = new Thickness(7,4,7,4);
        b.ToolTip = $"{name} → {detail}";
        TriggerTemplates.Children.Add(b);
    }

    private static string TimeText(int n) => $"{n / 60:00}:{n % 60:00}";
    private static string When(StudioTrigger r) => r.Event switch
    {
        "app" => TriggerRules.ProcessKey(r.ProcessName) + ".exe",
        "game" => "Обнаружена игра",
        "music" => "Играет музыка",
        "time" => TimeText(r.From) + " – " + TimeText(r.Until),
        _ => (r.Event.StartsWith("temp", StringComparison.Ordinal) ? "CPU " : "Загрузка CPU ") +
            (r.Event.EndsWith("Below", StringComparison.Ordinal) ? "< " : "≥ ") + r.Threshold +
            (r.Event.StartsWith("temp", StringComparison.Ordinal) ? " °C" : " %")
    };
    private static string Then(StudioTrigger r) => ActionLabel(new(r.Action, r.Target, r.Percent));

    private static string ActionLabel(StudioTriggerAction r) => r.Action switch
    {
        "mode" => r.Target == "game" ? "Игровой режим" : "Обычный режим",
        "layer" => TriggerParameters.First(t => t.Key == r.Target).Name + " · " + r.Percent + " %",
        _ => (r.Action == "show" ? "Показать" : "Скрыть") + " «" + WidgetName(r.Target) + "»"
    };
    private static string TriggerIcon(StudioTrigger r) => r.Event switch
    {
        "app" => "Zap", "time" => "Moon", "game" => "Monitor", "music" => "Play", _ => "Cpu"
    };

    internal void StartTriggerExample()
    {
        if (!controller.IsDemo) throw new InvalidOperationException("Пример доступен в демо.");
        var doc = controller.Document;
        var cs = CsExample with { AdditionalActions = [new("hide", "load"), new("layer", "waterLevel", 80)] };
        if (!controller.TryApply(doc with { Triggers = [cs, HeatExample, NightExample] },
            doc.Revision, false, out var error)) throw new InvalidOperationException(error);
        RefreshDocument();
        OpenTriggers();
    }

    private void TriggersClick(object sender, RoutedEventArgs e) => OpenTriggers();
    private void CloseTriggersClick(object sender, RoutedEventArgs e) => ShowGallery(true);
    private void AddTriggerClick(object sender, RoutedEventArgs e) => EditTrigger(CsExample, null);
    private void CancelTriggerClick(object sender, RoutedEventArgs e) => ListTriggers();
    private void BackFromTrigger()
    {
        if (TriggerEditing) ListTriggers();
        else ShowGallery(true);
    }

    private void OpenTriggers()
    {
        if (TriggersOpen) return;
        if (paused) SetPaused(false);
        SelectWidget(null);
        CloseLayers();
        EndHover();
        foreach (Button b in new[] { WidgetsTab, WeatherTab })
        {
            b.Foreground = Muted;
            ((TextBlock)b.Content).TextDecorations = null;
            b.FontWeight = FontWeights.Normal;
            AutomationProperties.SetItemStatus(b,"");
        }
        TriggerScroll.Visibility = TriggerTemplates.Visibility = ShelfHint.Visibility = Visibility.Visible;
        ScenePanel.Visibility = WidgetCards.Visibility = Cards.Visibility = WidgetList.Visibility =
            AllWeather.Visibility = Visibility.Collapsed;
        TriggersTitle.TextDecorations = new TextDecorationCollection {
            new TextDecoration(TextDecorationLocation.Underline, new Pen(Rust, 2), 3,
                TextDecorationUnit.Pixel, TextDecorationUnit.Pixel) };
        TriggersTab.FontWeight = FontWeights.Bold;
        AutomationProperties.SetItemStatus(TriggersTab, "Выбрано");
        RefreshShelfHint();
        ListTriggers();
        Reveal(TriggerScroll);
        Reveal(TriggerTemplates);
    }

    private void DismissTriggers()
    {
        TriggerScroll.Visibility = TriggerTemplates.Visibility = TriggerForm.Visibility = Visibility.Collapsed;
        WidgetList.Visibility = ScenePanel.Visibility = Visibility.Visible;
        TriggersTitle.TextDecorations = null;
        TriggersTab.FontWeight = FontWeights.Normal;
        AutomationProperties.SetItemStatus(TriggersTab, "");
        triggerDraftBase = null;
        RefreshTriggers();
    }

    private void ListTriggers()
    {
        TriggerProblem.Text = "";
        triggerDraftBase = null;
        TriggerForm.Visibility = Visibility.Collapsed;
        TriggerListPanel.Visibility = Visibility.Visible;
        TriggerScroll.ScrollToTop();
        rowsFor = null;
        RefreshTriggers();
    }

    private enum ActionState { Waiting, Applied, Overridden, NoSpace }

    private static string StatusText(ActionState state) => state switch
    {
        ActionState.Applied => "Действует", ActionState.Overridden => "Уступает первому",
        ActionState.NoSpace => "Нет места", _ => "Ожидает"
    };

    private void RefreshTriggers()
    {
        var active = controller.ActiveActions;
        var rules = controller.Document.Triggers;
        var states = new Dictionary<(string Id, string Target), ActionState>();
        var claimed = new HashSet<string>();
        var visible = VisibleWidgets;
        foreach (var action in active)
        {
            string key = ActionKey(action);
            states[(action.Id, key)] = !claimed.Add(key) ? ActionState.Overridden :
                action.Action == "show" && !visible.Any(w => w.Kind == action.Target) ? ActionState.NoSpace : ActionState.Applied;
        }
        int live = states.Where(p => p.Value == ActionState.Applied).Select(p => p.Key.Id).Distinct().Count();
        TriggersTitle.Text = live == 0 ? "Триггеры" : $"Триггеры · {live}";
        TriggersTab.Foreground = live != 0 ? Mint : TriggersOpen ? Ink : Muted;
        if (!TriggersOpen) return;
        string mode = controller.ActiveMode == "game" ? "Игровой" : "Обычный";
        string demo = controller.IsDemo ? "Демо  ·  " : "";
        TriggerSummary.Text = $"{demo}{mode}  ·  Активно {live} из {rules.Length}";
        if (TriggerEditing)
        {
            if (!ReferenceEquals(rules, triggerDraftBase))
            {
                TriggerProblem.Text = "Список изменился. Вернитесь к списку и откройте правило заново.";
                SaveTrigger.IsEnabled = RemoveTrigger.IsEnabled = false;
            }
            return;
        }
        if (ReferenceEquals(rowsFor, rules) && ReferenceEquals(active, activeRows) &&
            ReferenceEquals(rowWidgets, VisibleWidgets) && rowSimulation == controller.DemoProcess) return;
        rowWidgets = VisibleWidgets;
        rowsFor = rules;
        activeRows = active;
        rowSimulation = controller.DemoProcess;
        AddTrigger.IsEnabled = rules.Length < 32;
        TriggerRows.Children.Clear();
        for (int i = 0; i < rules.Length; i++) AddRuleCard(rules, i, states);
        TriggerHelp.Text = rules.Length == 0
            ? "Выберите шаблон внизу. Например, пока запущена CS2, на экране будет игровой режим."
            : "В одной карточке можно задать несколько действий. Если правила меняют одно и то же, приоритет у верхнего.";
        if (!controller.IsDemo && !Options.LiveCpu && rules.Any(r => r.Enabled && r.Event is "temp" or "tempBelow" or "load" or "loadBelow"))
            TriggerHelp.Text += " Сейчас CPU в демо. Для реальных значений выберите «Сцена → Данные CPU → Датчики».";
    }

    private static string ActionKey(StudioTrigger action) => action.Action switch
    {
        "mode" => "mode", "layer" => "layer/" + action.Target, _ => "widget/" + action.Target
    };

    private void AddRuleCard(StudioTrigger[] rules, int index, Dictionary<(string Id, string Target), ActionState> states)
    {
        var rule = rules[index];
        var actions = TriggerRules.Expand(rule).ToArray();
        ActionState Status(StudioTrigger action) => states.GetValueOrDefault((rule.Id, ActionKey(action)));
        int applied = actions.Count(a => Status(a) == ActionState.Applied);
        bool live = applied != 0;
        var body = new StackPanel();
        var row = new DockPanel();
        var toggle = new CheckBox { Style = (Style)FindResource("CoverSwitch"), IsChecked = rule.Enabled,
            Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6,0,1,0) };
        AutomationProperties.SetName(toggle, "Включить · " + When(rule));
        DockPanel.SetDock(toggle, Dock.Right);
        toggle.Click += (_, _) => ChangeRules(rules, rules.Select(r => r == rule
            ? rule with { Enabled = toggle.IsChecked == true } : r).ToArray());
        row.Children.Add(toggle);
        var summary = new DockPanel();
        summary.Children.Add(new Border { Background = live ? Paint("#24504C") : Paint("#39354F"),
            CornerRadius = new CornerRadius(10), Width = 36, Height = 36, Child = Glyph(TriggerIcon(rule), 18),
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0,0,10,0) });
        var labels = new StackPanel();
        labels.Children.Add(new TextBlock { Text = When(rule), FontSize = 15, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis });
        foreach (var action in actions)
        {
            var state = Status(action);
            bool skipped = state is ActionState.Overridden or ActionState.NoSpace;
            string message = Then(action) + (skipped && actions.Length > 1 ? $" · {StatusText(state)}" : "");
            labels.Children.Add(new TextBlock { Text = message, FontSize = 13, FontWeight = FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap, Foreground = skipped ? Muted : live ? Mint : Lilac, Margin = new Thickness(0,3,0,0) });
        }
        summary.Children.Add(labels);
        var edit = MakeButton("Изменить · " + When(rule), () => EditTrigger(rule, rule.Id), summary);
        edit.Padding = new Thickness(0,3,0,3);
        edit.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        edit.ToolTip = When(rule) + " → " + string.Join(", ", actions.Select(Then));
        row.Children.Add(edit);
        body.Children.Add(row);
        var footer = new DockPanel { Margin = new Thickness(0,7,0,0) };
        if (index != 0)
        {
            var up = MakeButton("Поднять · " + When(rule), () =>
            {
                StudioTrigger[] next = [.. rules];
                (next[index], next[index-1]) = (next[index-1], next[index]);
                ChangeRules(rules, next);
            }, "↑  Выше");
            up.FontSize = 12;
            up.Foreground = Muted;
            up.Padding = new Thickness(6,1,6,1);
            up.MinHeight = 24;
            DockPanel.SetDock(up, Dock.Right);
            footer.Children.Add(up);
        }
        string status = !rule.Enabled ? "Выключен" : actions.Length == 1 || Status(rule) == ActionState.Waiting
            ? StatusText(Status(rule)) : $"Действует {applied} из {actions.Length}";
        var line = Label($"#{index+1}   ·   {status}", 12, live ? Mint : Muted);
        footer.Children.Add(line);
        body.Children.Add(footer);
        if (controller.IsDemo && rule.Event == "app" && rule.Enabled)
        {
            string key = TriggerRules.ProcessKey(rule.ProcessName);
            bool running = string.Equals(controller.DemoProcess, key, StringComparison.OrdinalIgnoreCase);
            var test = MakeButton(running ? "Завершить проверку" : "Имитировать запуск", () =>
            {
                if (paused) SetPaused(false);
                controller.SimulateProcess(running ? null : key);
                RefreshTriggers();
            });
            test.Background = live ? Paint("#224744") : Paint("#39364B");
            test.Foreground = live ? Mint : Lilac;
            test.Margin = new Thickness(0,10,0,0);
            test.ToolTip = "Только в демо. Программа не запускается.";
            body.Children.Add(test);
        }
        TriggerRows.Children.Add(new Border { Child = body, Background = live ? Paint("#1B2B2E") : Paint("#191C22"),
            BorderBrush = live ? Paint("#458378") : Paint("#393E49"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13), Padding = new Thickness(12,10,11,10), Margin = new Thickness(0,0,0,9) });
    }

    private void SetTriggerTargets(string? target)
    {
        bool wasFilling = fillingTrigger;
        fillingTrigger = true;
        TriggerTarget.ItemsSource = ChosenAction switch
        {
            "mode" => TriggerModes, "layer" => TriggerParameters, _ => TriggerKinds
        };
        TriggerTarget.SelectedValue = target ?? ChosenAction switch
        {
            "mode" => "game", "layer" => "waterLevel", "show" => "fps", _ => "clock"
        };
        fillingTrigger = wasFilling;
    }

    private void EditTrigger(StudioTrigger rule, string? id)
    {
        if (id == null && controller.Document.Triggers.Length >= 32)
        {
            TriggerProblem.Text = "Достигнут предел в 32 триггера.";
            return;
        }
        triggerDraftBase = controller.Document.Triggers;
        editingId = id;
        confirmRemove = false;
        fillingTrigger = true;
        TriggerEvent.SelectedValue = rule.Event;
        TriggerExe.Text = rule.Event == "app" ? rule.ProcessName : "cs2.exe";
        TriggerThreshold.Text = rule.Threshold.ToString(CultureInfo.InvariantCulture);
        TriggerFrom.Text = TimeText(rule.From);
        TriggerUntil.Text = TimeText(rule.Until);
        draftActions.Clear();
        draftActions.AddRange(TriggerRules.Expand(rule).Select(a => new StudioTriggerAction(a.Action, a.Target, a.Percent)));
        TriggerEnabled.IsChecked = rule.Enabled;
        RemoveTrigger.Content = "Удалить триггер";
        RemoveTrigger.IsEnabled = true;
        RemoveTrigger.Visibility = id == null ? Visibility.Collapsed : Visibility.Visible;
        SaveTrigger.Content = id == null ? "Создать" : "Сохранить";
        TriggerListPanel.Visibility = Visibility.Collapsed;
        TriggerForm.Visibility = Visibility.Visible;
        TriggerScroll.ScrollToTop();
        ActionScroll.ScrollToTop();
        SelectTriggerAction(0);
        fillingTrigger = false;
        DescribeTrigger();
        Reveal(TriggerForm);
    }

    private static int Minute(string text) => TimeOnly.TryParseExact(text.Trim(), ["H:mm","HH:mm"],
        CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time.Hour * 60 + time.Minute : -1;

    private StudioTrigger TriggerDraft()
    {
        string evt = ChosenEvent;
        bool threshold = evt is "temp" or "tempBelow" or "load" or "loadBelow";
        int value = !threshold ? 75 : int.TryParse(TriggerThreshold.Text, out int n) ? n : -1;
        var first = draftActions[0];
        return new StudioTrigger(editingId ?? "new", evt, first.Action, first.Target,
            TriggerEnabled.IsChecked == true, evt == "app" ? TriggerExe.Text.Trim() : "", value,
            evt == "time" ? Minute(TriggerFrom.Text) : 1320, evt == "time" ? Minute(TriggerUntil.Text) : 420,
            first.Percent, draftActions.Count > 1 ? draftActions.Skip(1).ToArray() : null);
    }

    private void DescribeTrigger()
    {
        if (draftActions.Count == 0) return;
        ReadAction();
        var draft = TriggerDraft();
        var evt = draft.Event;
        TriggerAppFields.Visibility = evt == "app" ? Visibility.Visible : Visibility.Collapsed;
        TriggerTimeFields.Visibility = evt == "time" ? Visibility.Visible : Visibility.Collapsed;
        TriggerThresholdFields.Visibility = evt is "temp" or "load" or "tempBelow" or "loadBelow" ? Visibility.Visible : Visibility.Collapsed;
        TriggerUnit.Text = evt.StartsWith("temp", StringComparison.Ordinal) ? "°C" : "%";
        TriggerStrength.Visibility = ChosenAction == "layer" ? Visibility.Visible : Visibility.Collapsed;
        TriggerValueLabel.Text = $"{(int)TriggerValue.Value} %";
        var problem = TriggerTarget.SelectedValue == null ? "Выберите цель действия." : TriggerRules.Validate([draft]);
        if (problem != null && draftActions.Count > 1)
        {
            var targets = new Dictionary<string, int>();
            foreach (var action in TriggerRules.Expand(draft))
            {
                string key = ActionKey(action);
                if (!targets.TryAdd(key, targets.Count + 1))
                {
                    problem = $"Действия {targets[key]} и {targets.Count + 1} меняют одно и то же. Выберите другую цель или удалите одну строку.";
                    break;
                }
            }
        }
        int count = draftActions.Count;
        string then = count == 1 ? Then(draft) : $"{count} " + (count is 2 or 3 or 4 ? "действия" : "действий");
        TriggerSentence.Text = problem ?? ((evt == "app" ? "Запущен " : "") + When(draft) + "   →   " + then);
        TriggerSentence.Foreground = problem != null ? Danger : Lilac;
        SaveTrigger.IsEnabled = problem == null;
        if (confirmRemove)
        {
            confirmRemove = false;
            RemoveTrigger.Content = "Удалить триггер";
        }
        TriggerProblem.Text = "";
        if (TriggerEditing) RefreshTriggers();
    }

    private void ChooseExeClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Выберите исполняемый файл",
            Filter = "Приложения (*.exe)|*.exe", CheckFileExists = true, AddToRecent = false
        };
        if (dialog.ShowDialog(this) == true)
        {
            if (dialog.SafeFileName.Length > TriggerExe.MaxLength)
            {
                TriggerProblem.Text = "Имя файла длиннее 100 символов.";
                return;
            }
            TriggerExe.Text = dialog.SafeFileName;
        }
    }

    private void SaveTriggerClick(object sender, RoutedEventArgs e)
    {
        if (triggerDraftBase is not { } rules) return;
        var draft = TriggerDraft();
        if (editingId != null && ReferenceEquals(controller.Document.Triggers, rules) &&
            rules.FirstOrDefault(r => r.Id == editingId) is { } existing &&
            TriggerRules.Expand(existing).SequenceEqual(TriggerRules.Expand(draft)))
        {
            ListTriggers();
            return;
        }
        StudioTrigger[] next = editingId == null
            ? [.. rules, draft with { Id = Guid.NewGuid().ToString("N") }]
            : rules.Select(r => r.Id == editingId ? draft : r).ToArray();
        if (ChangeRules(rules, next)) ListTriggers();
    }

    private void RemoveTriggerClick(object sender, RoutedEventArgs e)
    {
        if (triggerDraftBase is not { } rules || editingId == null) return;
        if (!confirmRemove)
        {
            confirmRemove = true;
            RemoveTrigger.Content = "Нажмите ещё раз для удаления";
            return;
        }
        if (ChangeRules(rules, rules.Where(r => r.Id != editingId).ToArray())) ListTriggers();
    }

    private bool ChangeRules(StudioTrigger[] previous, StudioTrigger[] rules)
    {
        var doc = controller.Document;
        string? error = null;
        if (!ReferenceEquals(doc.Triggers, previous) ||
            !controller.TryApply(doc with { Triggers = rules }, doc.Revision, false, out error))
        {
            TriggerProblem.Text = error ?? "Список изменился. Откройте правило заново.";
            return false;
        }
        TriggerProblem.Text = "";
        if (paused) SetPaused(false);
        RefreshDocument();
        return true;
    }
}
