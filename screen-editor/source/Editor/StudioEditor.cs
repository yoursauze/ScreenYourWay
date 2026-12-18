using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SceneEngine.LiveScenes;
using static JungleScreen.StudioEditorUi;
using static JungleScreen.StudioLayersMenu;

namespace JungleScreen;

internal sealed class StudioEditor : UserControl
{
    private readonly JungleController controller;
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly ScrollViewer scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
    };
    private readonly TextBlock profile = Label("", 13, Muted);
    private readonly TextBlock notice = Label("", 13, Accent);
    private readonly StackPanel resetPanel = new();
    private readonly StackPanel details = new() { Margin = new Thickness(1, 0, 1, 6) };
    private readonly StackPanel range = new();
    private readonly StackPanel waves = new();
    private readonly ComboBox property = Select("Свойство слоя", "key");
    private readonly ComboBox source = Select("Источник значения", "source");
    private readonly ComboBox weather = Select("Погода в обоих режимах", "weather");
    private readonly ComboBox effect = Select("Явление в обоих режимах", "effect");
    private readonly TextBox min = Number("Нижняя граница", "min");
    private readonly TextBox max = Number("Верхняя граница", "max");
    private readonly TextBlock minUnit = Label("", 12, Muted);
    private readonly TextBlock maxUnit = Label("", 12, Muted);
    private readonly Border mapping = new()
    {
        Background = Inset, BorderBrush = Line, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 7, 10, 8), Margin = new Thickness(0, 7, 0, 0)
    };
    private readonly StackPanel waveSection = new();
    private readonly StackPanel presetSection = new();
    private readonly CheckBox invert = Named(new CheckBox
    {
        Template = StudioEditorTemplates.SwitchFace,
        Height = 24, Cursor = Cursors.Hand, FocusVisualStyle = null,
        ToolTip = "На нижней границе получится 100 %, на верхней — 0 %."
    }, "Инвертировать зависимость", "invert");
    private readonly TextBlock output = Named(Label("", 18, Ink), "Результат", "output");
    private readonly ScaleTransform level = new();
    private readonly TextBlock strength = Label("");
    private readonly StackPanel valuePanel = new();
    private readonly Slider amount = Scale("Сила слоя", "amount", 100);
    private readonly TextBlock percent = Label("", 14);
    private readonly TextBlock dependency = Label("", 13, Accent);
    private readonly TextBlock help = Label("", 12, Muted);
    private readonly TextBlock common = Label("Оба режима", 12, Muted);
    private readonly TextBlock inputError = Label("", 13, Accent);
    private readonly List<(Slider Slider, TextBlock Value, Func<SceneOptions, int> Get)> waveRows = new();
    private readonly Dictionary<Group, (Border Host, TextBlock Note, FrameworkElement Arrow, CheckBox? Switch)> rows = new();
    // Shell recreates the control each time the inspector opens. Remember a muted
    // master for this controller session only, without holding the controller alive.
    private sealed class MutedLayers : Dictionary<(string Mode, string Key), (double Value, StudioBinding? Binding)> { }
    private static readonly ConditionalWeakTable<JungleController, MutedLayers> MutedByController = new();
    private readonly MutedLayers muted;

    private StudioDocument snapshot;
    private string mode;
    private SceneOptions options;
    private Group? open;
    private string key = "water";
    private bool syncing, attached;
    private int pending;
    private StudioLayout Current => snapshot.For(mode);
    private StudioBinding? Binding => Current.Bindings.GetValueOrDefault(key);
    private bool WaterInput => key is "waterLevel" or "waterActivity";
    private bool Automatic => WaterInput && Binding == null && !Current.Values.ContainsKey(key);
    private static readonly int[] Levels = [1, 2, 0, 3];
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    internal StudioEditor(JungleController controller)
    {
        this.controller = controller;
        muted = MutedByController.GetOrCreateValue(controller);
        snapshot = controller.Document;
        mode = controller.ActiveMode;
        options = controller.Options;
        Style = null;
        StudioEditorTemplates.Install(Resources);
        Template = StudioEditorTemplates.InspectorFace;
        Background = Brushes.Transparent;
        Foreground = Ink;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;
        FontWeight = FontWeights.Normal;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        UseLayoutRounding = true;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Focusable = false;
        AutomationProperties.SetName(this, "Настройки сцены");
        var panel = new StackPanel { Margin = new Thickness(12, 8, 10, 8) };
        // Host padding leaves 278 DIP available in the 300 DIP sidebar.
        SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) panel.Margin = e.NewSize.Width < 300
                ? new Thickness(9, 8, 6, 8) : new Thickness(12, 8, 10, 8);
        };
        scroll.Content = panel;
        Content = scroll;
        AddTitle(panel);
        BuildDetails();
        foreach (var group in Groups) AddGroup(panel, group);
        Expand(Groups[0]);
        timer.Tick += (_, _) => CheckUpdates();
        Loaded += (_, _) =>
        {
            if (attached) return;
            attached = true;
            controller.DocumentChanged += OnDocumentChanged;
            Sync();
            if (IsVisible) timer.Start();
        };
        Unloaded += (_, _) =>
        {
            attached = false;
            controller.DocumentChanged -= OnDocumentChanged;
            timer.Stop();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && attached) { CheckUpdates(); timer.Start(); }
            else timer.Stop();
        };
    }

    private void AddTitle(StackPanel panel)
    {
        var title = Label("Слои сцены", 18);
        title.FontWeight = FontWeights.SemiBold;
        title.Margin = new Thickness(7, 0, 0, 0);
        var single = ActionButton("Сбросить выбранное свойство", "resetOne", "Свойство", () =>
        {
            var target = (mode, key);
            if (open != null && Apply(WithoutOverride())) muted.Remove(target);
            resetPanel.Show(false);
        });
        var reset = ActionButton("Сбросить слои текущего режима", "reset",
            Icon("Reset", 17, Muted), () =>
            {
                single.IsEnabled = open != null;
                single.ToolTip = property.SelectedItem?.ToString();
                resetPanel.Show(resetPanel.Visibility != Visibility.Visible);
            });
        panel.Children.Add(Row((Icon("Layers", 19), 22), (title, -1), (reset, 32)));
        profile.Margin = new Thickness(3, 2, 0, 12);
        panel.Children.Add(profile);
        resetPanel.Show(false);
        resetPanel.Children.Add(Label("Что сбросить в текущем режиме? Виджеты и общие настройки сохранятся.", 13, Muted));
        var all = ActionButton("Сбросить все слои режима", "confirm", "Все слои", Reset);
        single.Background = all.Background = Raised;
        all.Margin = new Thickness(4, 0, 0, 0);
        var actions = Row((single, -1), (all, -1),
            (ActionButton("Отменить сброс", "cancel", "Отмена", () => resetPanel.Show(false)), -1));
        actions.Margin = new Thickness(0, 8, 0, 9);
        resetPanel.Children.Add(actions);
        panel.Children.Add(resetPanel);
        AutomationProperties.SetLiveSetting(notice, AutomationLiveSetting.Polite);
        notice.Show(false);
        panel.Children.Add(notice);
    }

    private void AddGroup(StackPanel panel, Group group)
    {
        var host = new Border();
        var note = Label("", 13, Muted);
        note.FontWeight = FontWeights.Normal;
        note.TextWrapping = TextWrapping.NoWrap;
        note.TextTrimming = TextTrimming.CharacterEllipsis;
        note.HorizontalAlignment = HorizontalAlignment.Right;
        var title = Label(group.Title, 15);
        title.FontWeight = FontWeights.SemiBold;
        title.Margin = new Thickness(7, 0, 6, 0);
        var arrow = Icon("ChevronRight", 13, Muted);
        arrow.RenderTransformOrigin = new Point(.5, .5);
        var header = Row((arrow, 18), (Icon(group.Icon), 27), (title, 0), (note, -1));
        note.Margin = new Thickness(0, 0, 5, 0);
        var button = ActionButton(group.Title, "group." + (group.Master ?? group.Items[0].Key), header, () => Expand(group));
        button.Padding = new Thickness(0);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.MinHeight = 41;
        button.ToolTip = null;
        CheckBox? toggle = group.Master is string master
            ? Switch(group.Title, master, () => { if (!syncing) Toggle(master); }) : null;
        var row = toggle == null ? (UIElement)button : Row((button, -1), (toggle, 40));
        panel.Children.Add(new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0), Child = row });
        panel.Children.Add(host);
        rows.Add(group, (host, note, arrow, toggle));
    }

    private void Expand(Group group)
    {
        resetPanel.Show(false);
        if (open != null)
        {
            rows[open].Host.Child = null;
            rows[open].Arrow.RenderTransform = Transform.Identity;
        }
        open = open == group ? null : group;
        if (open == null) return;
        var row = rows[open];
        row.Arrow.RenderTransform = new RotateTransform(90);
        row.Host.Child = details;
        key = group.Items[0].Key;
        if (key == "spark" && group.Items.Any(i => i.Key == controller.Options.Effect))
            key = controller.Options.Effect;
        Sync(true);
        if (IsLoaded)
        {
            // Keep the new heading and first controls together on a short inspector.
            Dispatcher.InvokeAsync(() =>
            {
                if (row.Host.Child != null)
                    row.Host.BringIntoView(new Rect(0, -46, 1, Math.Min(330, row.Host.ActualHeight + 46)));
            }, DispatcherPriority.Loaded);
        }
    }

    private void BuildDetails()
    {
        presetSection.Children.Add(common);
        presetSection.Children.Add(weather);
        presetSection.Children.Add(effect);
        presetSection.Margin = new Thickness(0, 0, 0, 3);
        common.Margin = new Thickness(0, 0, 0, 4);
        details.Children.Add(presetSection);
        effect.ItemsSource = Effects;
        weather.SelectionChanged += (_, _) =>
        {
            if (!syncing && weather.SelectedValue is string preset)
                ApplyOptions(controller.Options with { Weather = preset });
        };
        effect.SelectionChanged += (_, _) =>
        {
            if (syncing || effect.SelectedValue is not string choice) return;
            bool pickLayer = choice is "beetle" or "dew" or "spark";
            if (pickLayer) key = choice;
            ApplyOptions(controller.Options with { Effect = choice }, changedKey: pickLayer);
        };

        source.ItemsSource = Sources;
        property.SelectionChanged += (_, _) =>
        {
            if (syncing || property.SelectedValue is not string next) return;
            key = next;
            Sync(true);
        };
        source.SelectionChanged += (_, _) =>
        {
            if (syncing || source.SelectedValue is not string signal) return;
            var next = signal == "auto" ? WithoutOverride() : Current.WithBinding(key, DefaultBinding(signal));
            if (WaterInput && !next.Values.ContainsKey(key) && signal == "")
                next = next.WithValue(key, WaterTarget(Reading()));
            Apply(next);
        };
        var propertyLine = Row((Label("Свойство", 14, Muted), 83), (property, -1));
        var sourceLine = Row((Label("Источник", 14, Muted), 83), (source, -1));
        propertyLine.Margin = new Thickness(0, 3, 0, 6);
        details.Children.Add(propertyLine);
        details.Children.Add(sourceLine);
        BuildRange();
        percent.TextAlignment = TextAlignment.Right;
        strength.Foreground = Muted;
        var slider = Row((strength, 83), (amount, -1), (percent, 46));
        slider.Margin = new Thickness(0, 5, 0, 2);
        valuePanel.Children.Add(slider);
        details.Children.Add(valuePanel);
        amount.ValueChanged += (_, _) =>
        {
            if (!syncing) Apply(Current.WithValue(key, amount.Value / 100));
        };
        help.Margin = new Thickness(0, 0, 0, 3);
        details.Children.Add(dependency);
        details.Children.Add(help);
        BuildWaves();
    }

    private void BuildRange()
    {
        details.Children.Add(mapping);
        mapping.Child = range;
        var mark = Icon("Check", 11, Base);
        mark.Show(false);
        var box = new Border
        {
            Width = 14, Height = 14, CornerRadius = new CornerRadius(4), Child = mark,
            BorderThickness = new Thickness(1), BorderBrush = Muted, Background = PanelFill
        };
        invert.Content = Row((box, 22), (Label("Инверсия", 12.5, Muted), 0));
        range.Children.Add(Row((Label("Диапазон", 12.5, Muted), -1), (invert, 89)));
        void ChangeDirection(object sender, RoutedEventArgs e)
        {
            bool on = invert.IsChecked == true;
            mark.Show(on);
            box.Background = on ? Accent : PanelFill;
            box.BorderBrush = on ? Accent : Muted;
            if (!syncing && Binding is { } binding)
                Apply(Current.WithBinding(key, binding with { Invert = on }));
        }
        invert.Checked += ChangeDirection;
        invert.Unchecked += ChangeDirection;
        var dash = Label("–", 14, Muted);
        dash.TextAlignment = TextAlignment.Center;
        var save = ActionButton("Применить диапазон", "accept", Icon("Check", 16, Base), CommitRange);
        save.Background = Accent;
        save.Margin = new Thickness(8, 0, 0, 0);
        var fields = Row((NumberFrame(min, minUnit), -1), (dash, 19), (NumberFrame(max, maxUnit), -1), (save, 39));
        fields.Margin = new Thickness(0, 4, 0, 2);
        range.Children.Add(fields);
        foreach (var field in new[] { min, max })
        {
            field.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) CommitRange();
                else if (e.Key == Key.Escape) ReadRange();
                else return;
                e.Handled = true;
            };
            field.TextChanged += (_, _) =>
            {
                if (syncing || Binding is not { } link) return;
                bool dirty = min.Text != link.Min.ToString("R", Russian) || max.Text != link.Max.ToString("R", Russian);
                inputError.Text = "До подтверждения действует " + RangeText(link);
                inputError.Show(dirty);
            };
        }
        AutomationProperties.SetLiveSetting(inputError, AutomationLiveSetting.Polite);
        range.Children.Add(inputError);
        var bar = new Grid { Height = 5, Margin = new Thickness(0, 9, 0, 5) };
        bar.Children.Add(new Border { Background = Rail, CornerRadius = new CornerRadius(3) });
        bar.Children.Add(new Border { Background = Accent, CornerRadius = new CornerRadius(2), RenderTransform = level });
        range.Children.Add(bar);
        output.FontWeight = FontWeights.SemiBold;
        output.TextAlignment = TextAlignment.Center;
        range.Children.Add(output);
    }

    private void BuildWaves()
    {
        var arrow = Icon("ChevronRight", 12, Muted);
        arrow.RenderTransformOrigin = new Point(.5, .5);
        var name = Label("Волны", 14);
        name.Margin = new Thickness(5, 0, 0, 0);
        var header = Row((arrow, 19), (Icon("Waves", 16, Muted), 25), (name, -1), (Label("Оба режима", 12, Muted), 0));
        var button = ActionButton("Настройки волн в обоих режимах", "waves", header, () =>
        {
            bool expand = waves.Visibility != Visibility.Visible;
            waves.Show(expand);
            arrow.RenderTransform = expand ? new RotateTransform(90) : Transform.Identity;
            if (expand && IsLoaded)
                Dispatcher.InvokeAsync(() => waves.BringIntoView(), DispatcherPriority.Loaded);
        });
        button.Padding = new Thickness(0, 0, 6, 0);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.MinHeight = 34;
        waves.Show(false);
        waveSection.Children.Add(button);
        waveSection.Children.Add(waves);
        details.Children.Add(new Border { Child = waveSection, Margin = new Thickness(0, 3, 0, 0) });
        AddWave("Основная", "direct", o => o.Direct, (o, n) => o with { Direct = n });
        AddWave("Отражённая", "reflected", o => o.Reflected, (o, n) => o with { Reflected = n });
        AddWave("Поперечная", "cross", o => o.CrossSea, (o, n) => o with { CrossSea = n });
        AddWave("Рябь", "chop", o => o.Chop, (o, n) => o with { Chop = n });
    }

    private void AddWave(string title, string id, Func<SceneOptions, int> get, Func<SceneOptions, int, SceneOptions> set)
    {
        var slider = Scale(title + " · оба режима", id, 3);
        var value = Label("");
        value.TextAlignment = TextAlignment.Right;
        slider.ValueChanged += (_, _) =>
        {
            if (!syncing) ApplyOptions(set(controller.Options, Levels[(int)slider.Value]));
        };
        waves.Children.Add(Row((Label(title), 88), (slider, -1), (value, 52)));
        waveRows.Add((slider, value, get));
    }

    private void OnDocumentChanged()
    {
        if (Interlocked.Exchange(ref pending, 1) != 0) return;
        Dispatcher.InvokeAsync(() =>
        {
            Interlocked.Exchange(ref pending, 0);
            if (attached) CheckUpdates();
        });
    }

    private void CheckUpdates()
    {
        if (controller.Document != snapshot || controller.ActiveMode != mode || options != controller.Options)
            Sync();
        else if (open != null && Current.Bindings.Count > 0)
            UpdateReading();
    }

    private void Sync(bool changedKey = false)
    {
        syncing = true;
        try
        {
            var previous = Binding;
            var oldMode = mode;
            var oldDocument = snapshot;
            snapshot = controller.Document;
            mode = controller.ActiveMode;
            options = controller.Options;
            if (mode != oldMode || oldDocument != snapshot || changedKey) resetPanel.Show(false);
            if (oldMode != mode && amount.IsMouseCaptureWithin) Mouse.Capture(null);
            var active = mode == "game" ? "Игровой" : "Обычный";
            var origin = options.LiveCpu ? "Датчики" : "Демо";
            profile.Text = (snapshot.Mode == "auto" ? "Авто → " : "") + $"{active}   ·   {origin} CPU";
            foreach (var (group, row) in rows)
            {
                if (group.Master is { } master && row.Switch != null)
                {
                    bool enabled = Current.Value(master, 1) > 0 || Current.Bindings.ContainsKey(master);
                    row.Switch.IsChecked = enabled;
                    row.Switch.ToolTip = enabled ? "Выключить слой" : "Включить слой";
                    if (enabled) muted.Remove((mode, master));
                    row.Note.Text = master == "weatherEffects" && group != open
                        ? Weather.First(w => w.Key == options.Weather).Name
                        : Current.Bindings.ContainsKey(master) ? "CPU"
                        : enabled && Current.Value(master, 1) != 1 && group != open ? Percent(Current.Value(master, 1)) : "";
                }
                else if (group.Items[0].Key == "spark")
                    row.Note.Text = Effects.First(e => e.Key == options.Effect).Name;
                else row.Note.Text = "";
            }
            if (open == null) return;
            bool showWeather = open.Master == "weatherEffects";
            bool showEvents = open.Items[0].Key == "spark";
            presetSection.Show(showWeather || showEvents);
            common.Text = (showEvents ? "Явление" : "Погода") + " · оба режима";
            weather.Show(showWeather);
            effect.Show(showEvents);
            waveSection.Show(open.Master == "water");
            if (showWeather)
            {
                bool auto = !controller.IsDemo && options.Latitude != null && options.Longitude != null;
                if (weather.ItemsSource == null || (weather.Items.Count == Weather.Length) != auto)
                    weather.ItemsSource = auto ? Weather : Weather[..^1];
                weather.SelectedValue = options.Weather;
            }
            effect.SelectedValue = options.Effect;
            property.ItemsSource = open.Items;
            property.SelectedValue = key;
            property.IsEnabled = open.Items.Length > 1;
            source.ItemsSource = WaterInput ? WaterSources : Sources;
            source.SelectedValue = Automatic ? "auto" : Binding?.Source ?? "";
            mapping.Show(Binding != null);
            valuePanel.Show(!Automatic);
            if (changedKey || oldMode != mode || Binding?.Source != previous?.Source
                || Binding?.Min != previous?.Min || Binding?.Max != previous?.Max) ReadRange();
            if (Binding != null) invert.IsChecked = Binding.Invert;
            strength.Text = Binding == null ? "Значение" : "Без сигнала";
            strength.ToolTip = Binding == null ? null : "Это значение используется, пока датчик недоступен.";
            var item = open.Items.First(i => i.Key == key);
            AutomationProperties.SetName(amount, item.Name + (Binding == null ? "" : " при отсутствии данных"));
            var fixedValue = Current.Value(key, WaterInput ? WaterTarget(Reading()) : 1);
            amount.Value = Math.Round(fixedValue * 100);
            percent.Text = WaterInput && !Current.Values.ContainsKey(key) ? "Авто" : Percent(fixedValue);
            help.Margin = new Thickness(0, Automatic ? 7 : 1, 0, 3);
            help.Text = WaterInput && !Automatic ? "" : Hint(key);
            help.Show(help.Text.Length > 0);
            foreach (var row in waveRows)
            {
                int n = row.Get(options);
                row.Slider.Value = Array.IndexOf(Levels, n);
                row.Value.Text = JungleWaveLevels.PercentageFor(n) + " %";
            }
            UpdateReading();
        }
        finally { syncing = false; }
    }

    private static string Percent(double value) => (value * 100).ToString("0.#", Russian) + " %";

    private JungleReading Reading()
    {
        if (!options.LiveCpu) return new(options.DemoTemperature, 5400f, options.DemoLoad, "Демо");
        var sample = controller.Cpu.Reading;
        return new((float?)sample.TemperatureC, (float?)sample.FrequencyMhz, (float?)sample.LoadPercent, "CPU");
    }

    private double WaterTarget(JungleReading sample) => key == "waterLevel"
        ? JungleSceneTuning.Thermal(sample.Celsius ?? float.NaN).Heat
        : JungleSceneTuning.Activity(sample.LoadPercent);

    private void UpdateReading()
    {
        var reading = Reading();
        var actual = Current.Resolve(reading);
        if (Binding is { } link)
        {
            double? input = StudioCatalog.Signal(link.Source, reading);
            var format = link.Source == "cpu.freq" ? "0.00" : "0.#";
            string value = input.HasValue ? input.Value.ToString(format, Russian) + " " + Unit(link.Source) : "Нет данных";
            level.ScaleX = actual.Value(key, WaterInput ? 0 : 1);
            output.Text = value + "   →   " + (WaterInput && !actual.Values.ContainsKey(key) ? "Авто" : Percent(level.ScaleX));
            AutomationProperties.SetName(output, output.Text);
        }
        bool wave = key is "waveDirect" or "waveReflected" or "waveCrossSea" or "waveChop";
        dependency.Text = open?.Master switch
        {
            "weatherEffects" when options.Weather == "off" => "Выберите погоду, чтобы увидеть эффект.",
            _ when key is "spark" or "beetle" or "dew" && options.Effect != "auto" && options.Effect != key =>
                "Чтобы увидеть эффект, выберите это явление или «Авто».",
            string parent when parent != key && actual.Value(parent, 1) == 0 =>
                $"Слой «{open.Title}» сейчас на нуле. Параметр сохранится.",
            "water" when wave && actual.Value("waves", 1) == 0 => "Высота волн сейчас на нуле.",
            _ => ""
        };
        dependency.Show(dependency.Text.Length != 0);
    }

    private static string RangeText(StudioBinding link) =>
        link.Min.ToString("R", Russian) + "–" + link.Max.ToString("R", Russian) + " " + Unit(link.Source) + ".";

    private void ReadRange()
    {
        inputError.Show(false);
        if (Binding is not { } link) return;
        var unit = Unit(link.Source);
        minUnit.Text = maxUnit.Text = unit;
        AutomationProperties.SetName(min, "Нижняя граница, " + unit);
        AutomationProperties.SetName(max, "Верхняя граница, " + unit);
        min.Text = link.Min.ToString("R", Russian);
        max.Text = link.Max.ToString("R", Russian);
    }

    private void CommitRange()
    {
        if (Binding is not { } link) return;
        static bool Parse(TextBox field, out double value) =>
            double.TryParse(field.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
        if (!Parse(min, out var a) || !Parse(max, out var b) || !(a < b) || !double.IsFinite(b - a))
        {
            inputError.Text = "Нужны два числа по возрастанию. Действует " + RangeText(link);
            inputError.Show(true);
            return;
        }
        if (Apply(Current.WithBinding(key, link with { Min = a, Max = b }))) ReadRange();
    }

    private void Toggle(string master)
    {
        var slot = (mode, master);
        var value = Current.Value(master, 1);
        var binding = Current.Bindings.GetValueOrDefault(master);
        if (value > 0 || binding != null)
        {
            if (Apply(Current.WithBinding(master, null).WithValue(master, 0)))
                muted[slot] = (value, binding);
        }
        else
        {
            var restore = muted.GetValueOrDefault(slot, (1d, (StudioBinding?)null));
            if (Apply(Current.WithValue(master, restore.Item1).WithBinding(master, restore.Item2)))
                muted.Remove(slot);
        }
    }

    private StudioLayout WithoutOverride()
    {
        var values = new Dictionary<string, double>(Current.Values);
        values.Remove(key);
        return Current.WithBinding(key, null) with { Values = values };
    }

    private void Reset()
    {
        var target = mode;
        if (Apply(Current with { Values = new(), Bindings = new() }))
            foreach (var group in Groups)
                if (group.Master is { } master) muted.Remove((target, master));
        resetPanel.Show(false);
    }

    private void ApplyOptions(SceneOptions updated, bool changedKey = false)
    {
        controller.ApplyOptions(updated);
        Sync(changedKey);
    }

    private bool Apply(StudioLayout next)
    {
        string? error = "Режим сменился. Повторите изменение в нужном режиме.";
        bool ok = mode == controller.ActiveMode &&
            controller.TryApply(snapshot.WithLayout(mode, next), snapshot.Revision, false, out error);
        notice.Text = error ?? "";
        notice.Show(!ok);
        Sync();
        return ok;
    }
}
