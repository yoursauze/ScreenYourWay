using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static JungleScreen.StudioLayersMenu;

namespace JungleScreen;

internal partial class AtlasWindow
{
    private static readonly CultureInfo ScenarioCulture = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly Item[] Parameters = Groups.SelectMany(group => group.Items).ToArray();
    private readonly DispatcherTimer scenarioTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(42) };
    private (string Source, int Original, long Start, double Low, double High)? sweep;
    private WidgetContext? scenarioContext;
    private bool editingRule;
    private bool sourceChosen;
    private bool ScenarioOpen => ScenarioScroll.Visibility == Visibility.Visible;
    private string RuleKey => ScenarioTarget.SelectedValue as string ?? "waterLevel";
    private string SignalKey => ScenarioSource.SelectedValue as string ?? "cpu.temp";
    private StudioBinding? ActiveRule => scenarioContext?.Layout.Bindings.GetValueOrDefault(RuleKey);
    private static string NumberText(double value) => value.ToString("R", ScenarioCulture);

    private void SetupScenario()
    {
        SignalIcon.Source = Pic("Cpu");
        ScenarioPlayIcon.Source = Pic("Play");
        ScenarioSource.ItemsSource = StudioLayersMenu.Sources[1..];
        ScenarioTarget.ItemsSource = Parameters;
        ScenarioTarget.SelectedValue = "waterLevel";
        ScenarioTarget.SelectionChanged += (_, _) =>
        {
            if (!editingRule && ScenarioOpen) ReadScenario(sourceChosen && ActiveRule == null ? Draft() ?? Suggest(SignalKey) : null);
        };
        ScenarioSource.SelectionChanged += (_, _) =>
        {
            if (editingRule || !ScenarioOpen) return;
            StopScenarioTest();
            sourceChosen = true;
            FillRange(ActiveRule is { } current && current.Source == SignalKey ? current : Suggest(SignalKey));
        };
        ScenarioMin.TextChanged += (_, _) => DraftChanged();
        ScenarioMax.TextChanged += (_, _) => DraftChanged();
        ScenarioInvert.Checked += (_, _) => DraftChanged();
        ScenarioInvert.Unchecked += (_, _) => DraftChanged();
        ScenarioPlot.SizeChanged += (_, _) => { if (ScenarioOpen) RefreshScenarioReading(); };
        ScenarioInput.ValueChanged += (_, _) =>
        {
            if (editingRule || !ScenarioOpen || Options.LiveCpu || SignalKey == "cpu.freq") return;
            int value = (int)Math.Round(ScenarioInput.Value);
            StopScenarioTest();
            if (paused) SetPaused(false);
            SetExampleValue(SignalKey, value);
        };
        scenarioTimer.Tick += (_, _) => AdvanceTest();
    }

    private void DraftChanged()
    {
        if (editingRule || !ScenarioOpen) return;
        StopScenarioTest();
        UpdateDraft();
    }

    internal void StartScenarioExample()
    {
        if (!controller.IsDemo) throw new InvalidOperationException("Пример доступен в демо.");
        OpenScenario();
        CommitScenario();
    }

    private void ScenarioClick(object sender, RoutedEventArgs e) => OpenScenario();

    private void OpenScenario()
    {
        if (TriggersOpen) ShowGallery(true);
        if (ScenarioOpen) return;
        if (paused) SetPaused(false);
        if (selectedId != null) SelectWidget(null);
        EndHover();
        LayerHost.Content = null;
        if (editorKey != null) ShowEditor(null);
        StoryScroll.Visibility = LayerHost.Visibility = Visibility.Collapsed;
        ScenarioScroll.Visibility = Visibility.Visible;
        Pick(BackFromLayers, false);
        Pick(LayersTab, false);
        Pick(ScenarioTab, true);
        ScenarioButton.Background = Paint("#423A62");
        ScenarioScroll.ScrollToTop();
        ReadScenario();
        Reveal(ScenarioScroll);
    }

    private void HideScenario()
    {
        Pick(ScenarioTab, false);
        if (!ScenarioOpen) return;
        StopScenarioTest();
        scenarioContext = null;
        ScenarioScroll.Visibility = Visibility.Collapsed;
        ScenarioButton.Background = Brushes.Transparent;
        CpuControls();
    }

    private static StudioBinding Suggest(string signal) => signal == "cpu.temp"
        ? new StudioBinding(signal, 40, 80) : DefaultBinding(signal)!;

    private void ReadScenario(StudioBinding? preferred = null)
    {
        StopScenarioTest();
        scenarioContext = shown;
        string mode = shown.Mode == "work" ? "Обычный" : "Игровой";
        ScenarioProfile.Text = mode + (Options.LiveCpu ? "  ·  Датчики" : "  ·  Демо");
        var group = Groups.First(g => g.Items.Any(i => i.Key == RuleKey));
        EffectIcon.Source = Pic(group.Icon switch
        {
            "Board" => "Cpu", "Heat" => "Zap", "Base" or "Leaf" => "Sun", _ => group.Icon
        });
        string initial = RuleKey is "waterActivity" or "waves" or "bubbles" or "pulses" ? "cpu.load" : "cpu.temp";
        sourceChosen = preferred != null;
        FillRange(ActiveRule ?? preferred ?? Suggest(initial));
        ScenarioRules.Children.Clear();
        var others = shown.Layout.Bindings.Where(x => x.Key != RuleKey).ToArray();
        if (others.Length == 0) return;
        ScenarioRules.Children.Add(Label("Другие связи", 13, Muted));
        foreach (var (key, rule) in others)
        {
            var name = Parameters.First(t => t.Key == key).Name;
            string source = rule.Source switch { "cpu.temp" => "°C", "cpu.load" => "%", _ => "ГГц" };
            var button = MakeButton(source + "   →   " + name, () =>
            {
                ScenarioTarget.SelectedValue = key;
                ScenarioScroll.ScrollToTop();
            });
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            ScenarioRules.Children.Add(button);
        }
    }

    private void FillRange(StudioBinding rule)
    {
        editingRule = true;
        ScenarioSource.SelectedValue = rule.Source;
        ScenarioMin.Text = NumberText(rule.Min);
        ScenarioMax.Text = NumberText(rule.Max);
        ScenarioInvert.IsChecked = rule.Invert;
        ScenarioRange.Text = "Диапазон, " + Unit(rule.Source);
        ScenarioInput.Minimum = rule.Source == "cpu.temp" ? 20 : 0;
        editingRule = false;
        UpdateDraft();
    }

    private StudioBinding? Draft()
    {
        static double Parse(string text) => double.TryParse(text.Replace(',', '.'), NumberStyles.Float,
            CultureInfo.InvariantCulture, out double result) ? result : double.NaN;
        double lo = Parse(ScenarioMin.Text), hi = Parse(ScenarioMax.Text);
        return lo < hi && double.IsFinite(hi - lo) ? new(SignalKey, lo, hi, ScenarioInvert.IsChecked == true) : null;
    }

    private void UpdateDraft()
    {
        var rule = Draft();
        bool active = rule != null && rule == ActiveRule;
        ScenarioStatus.Text = active ? "Связано" : "Черновик";
        ScenarioStatus.Foreground = active ? Paint("#79E5CE") : Rust;
        ScenarioApply.Content = active ? "Отключить связь" : ActiveRule == null ? "Связать со сценой" : "Применить изменения";
        ScenarioApply.IsEnabled = rule != null;
        ScenarioApply.Foreground = active ? Ink : Dark;
        ScenarioApply.Background = active ? Paint("#353843") : Rust;
        ScenarioNote.Foreground = rule == null ? Danger : Muted;
        ScenarioNote.Text = rule == null ? "Укажите два числа. Второе должно быть больше первого."
            : !active ? "График показывает будущую связь. Сцена изменится после применения." : "";
        ScenarioTest.Visibility = active && !Options.LiveCpu && SignalKey != "cpu.freq" ? Visibility.Visible : Visibility.Collapsed;
        ScenarioPlay.Visibility = controller.IsDemo ? Visibility.Visible : Visibility.Collapsed;
        RefreshScenarioReading();
    }

    private void ScenarioApplyClick(object sender, RoutedEventArgs e) => CommitScenario();

    private void CommitScenario()
    {
        if (!ScenarioOpen || scenarioContext is not { } context || Draft() is not { } rule) return;
        StopScenarioTest();
        if (paused) SetPaused(false);
        var next = context.Layout.WithBinding(RuleKey, rule == ActiveRule ? null : rule);
        CommitLayout(context, next, null);
    }

    private void RefreshScenarioReading()
    {
        var sample = controller.Cpu.Reading;
        JungleReading current = Options.LiveCpu
            ? new((float?)sample.TemperatureC, (float?)sample.FrequencyMhz, (float?)sample.LoadPercent, "CPU")
            : new(Options.DemoTemperature, 5400f, Options.DemoLoad, "Демо");
        var input = StudioCatalog.Signal(SignalKey, current);
        var rule = Draft();
        if (rule != null && rule == ActiveRule && scenarioContext != null)
        {
            var group = Groups.First(g => g.Items.Any(i => i.Key == RuleKey));
            var actual = scenarioContext.Layout.Resolve(current);
            ScenarioStatus.Text = input.HasValue ? "Связано" : "Нет данных";
            ScenarioNote.Text = group.Master switch
            {
                _ when !input.HasValue => "Нет показаний. Сцена использует запасное значение.",
                "weatherEffects" when Options.Weather == "off" => "Выберите погоду, чтобы увидеть эффект.",
                string parent when parent != RuleKey && actual.Value(parent, 1) == 0 =>
                    $"Слой «{group.Title}» скрыт. Включите его в разделе «Слои».",
                _ when RuleKey == "waterLevel" => "Процент задаёт высоту воды между нижней и верхней отметками.",
                _ => Hint(RuleKey) is { Length: > 0 } hint ? hint : "Действует в выбранном режиме."
            };
        }
        ScenarioReading.Text = input.HasValue ? input.Value.ToString("0.##", ScenarioCulture) + " " + Unit(SignalKey) : "—";
        ScenarioResult.Text = input.HasValue && rule != null
            ? (100 * rule.Map(input.Value)).ToString("0.#", ScenarioCulture) + " %" : "—";
        if (ScenarioTest.Visibility == Visibility.Visible && input.HasValue)
        {
            editingRule = true;
            DemoValue.Text = ScenarioReading.Text;
            ScenarioInput.Value = input.Value;
            editingRule = false;
        }
        DrawResponse(rule, input);
    }

    private (StudioBinding? Link, double? Input, double Width)? lastPlot;

    private void DrawResponse(StudioBinding? rule, double? input)
    {
        double width = ScenarioPlot.ActualWidth;
        if (width < 30 || lastPlot == (rule, input, width)) return;
        lastPlot = (rule, input, width);
        ScenarioPlot.Background = null;
        CurveMin.Text = CurveMax.Text = "";
        if (rule == null) return;
        // The horizontal axis always covers the demo signal and both response thresholds.
        double low = Math.Min(rule.Source == "cpu.temp" ? 20 : 0, rule.Min);
        double high = Math.Max(rule.Source == "cpu.freq" ? 6 : 100, rule.Max);
        if (input.HasValue) { low = Math.Min(low, input.Value); high = Math.Max(high, input.Value); }
        string unit = Unit(rule.Source);
        CurveMin.Text = low.ToString("G5", ScenarioCulture) + " " + unit;
        CurveMax.Text = high.ToString("G5", ScenarioCulture) + " " + unit;
        double X(double n) => 8 + (width - 16) * ((n - low) / (high - low));
        Point At(double n) => new(X(n), 86 - rule.Map(n) * 76);
        var draw = new DrawingGroup();
        using (var dc = draw.Open())
        {
            var grid = new Pen(Paint("#314E5268"), 1);
            for (int i = 0; i <= 4; i++)
            {
                var y = 10 + i * 19;
                dc.DrawLine(grid, new Point(8, y), new Point(width - 8, y));
            }
            var tint = new LinearGradientBrush(Color.FromArgb(78, 118, 231, 210), Color.FromArgb(6, 166, 137, 255), 90);
            var path = new StreamGeometry();
            using (var g = path.Open())
            {
                g.BeginFigure(new Point(8, 86), true, true);
                g.LineTo(At(low), false, false);
                foreach (double n in new[] { rule.Min, rule.Max, high }) g.LineTo(At(n), true, true);
                g.LineTo(new Point(width - 8, 86), false, false);
            }
            var gradient = new LinearGradientBrush(Color.FromRgb(180, 161, 255), Color.FromRgb(112, 235, 206), 0);
            dc.DrawGeometry(tint, new Pen(gradient, 2.5) { LineJoin = PenLineJoin.Round }, path);
            foreach (double n in new[] { rule.Min, rule.Max }) dc.DrawEllipse(Paint("#1E2030"), new Pen(Ink, 1.5), At(n), 3, 3);
            if (input.HasValue)
            {
                var dot = At(input.Value);
                var mint = Paint("#87F7DE");
                dc.DrawLine(new Pen(mint, 1) { DashStyle = DashStyles.Dash }, dot, new Point(dot.X, 89));
                dc.DrawEllipse(Paint("#427BEFD9"), null, dot, 9, 9);
                dc.DrawEllipse(mint, new Pen(Ink, 1.5), dot, 4.5, 4.5);
            }
        }
        draw.Freeze();
        ScenarioPlot.Background = new DrawingBrush(draw) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0,0,width,96) };
    }

    private void SetExampleValue(string signal, int value)
    {
        if (Options.LiveCpu) return;
        controller.ApplyOptions(signal == "cpu.temp" ? Options with { DemoTemperature = value } : Options with { DemoLoad = value });
        RefreshScenarioReading();
    }

    private void ScenarioPlayClick(object sender, RoutedEventArgs e)
    {
        if (sweep != null) { StopScenarioTest(); return; }
        if (!controller.IsDemo || !ScenarioOpen || ActiveRule is not { } rule || rule != Draft() || rule.Source == "cpu.freq") return;
        if (paused) SetPaused(false);
        int original = rule.Source == "cpu.temp" ? Options.DemoTemperature : Options.DemoLoad;
        double low = Math.Clamp(rule.Min, ScenarioInput.Minimum, 100);
        double high = Math.Clamp(rule.Max, ScenarioInput.Minimum, 100);
        if (high - low < 1) { low = ScenarioInput.Minimum; high = 100; }
        sweep = (rule.Source, original, Environment.TickCount64, low, high);
        ScenarioPlayText.Text = "Остановить";
        ScenarioPlayIcon.Source = Pic("CircleStop");
        scenarioTimer.Start();
    }

    private void AdvanceTest()
    {
        if (sweep is not { } run) return;
        double t = (Environment.TickCount64 - run.Start) / 7000d;
        if (t >= 1 || scenarioContext != Current || !ScenarioOpen || paused || closed || WindowState == WindowState.Minimized)
        {
            StopScenarioTest();
            return;
        }
        double value = run.Low + (run.High - run.Low) * (.5 - .5 * Math.Cos(Math.Tau * t));
        SetExampleValue(run.Source, (int)Math.Round(value));
    }

    private void StopScenarioTest()
    {
        if (sweep is not { } run) return;
        scenarioTimer.Stop();
        sweep = null;
        ScenarioPlayText.Text = "Показать в движении";
        ScenarioPlayIcon.Source = Pic("Play");
        SetExampleValue(run.Source, run.Original);
    }
}
