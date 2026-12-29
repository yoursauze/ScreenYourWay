using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace JungleScreen.Scenes;

internal partial class StudioWindow : Window
{
    private readonly Dictionary<string, Slider> sliders = new();
    private readonly Dictionary<string, TextBlock> numbers = new();
    private readonly WindowsSignals sensors = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer animation = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch clock = new();
    private Scene scene;
    private Part? active;
    private bool syncing = true;
    private bool dirty;
    private sealed record Edit(Scene Snapshot, int Selected, int Revision);
    private readonly List<Edit> undo = [], redo = [];
    private int revision, savedRevision, nextRevision;
    private string? lastEdit;
    private long lastChange;
    private string caption = "Орбита";
    private Dictionary<string, double?> sample = new();
    private const string Filter = "Сцена ScreenEditor (*.screenscene)|*.screenscene";

    private readonly Action<Scene, bool, bool>? applyScene;
    internal StudioWindow(Scene initial, Action<Scene, bool, bool>? apply = null, bool demo = false, string sceneTitle = "Орбита")
    {
        scene = initial;
        applyScene = apply;
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        if (apply != null) Apply.Visibility = Visibility.Visible;
        if (demo)
        {
            Simulate.IsChecked = true;
            Simulate.IsEnabled = Hardware.IsEnabled = false;
            Test.IsEnabled = true;
        }
        ConfigureDisplay();
        BuildWorld();
        Shape.ItemsSource = Catalog.Shapes.Select(x => new Choice(x.Key, x.Value));
        Shape.SelectedIndex = 0;
        Target.ItemsSource = Catalog.Properties.Select(x => new Choice(x.Key, x.Value.Title));
        Source.ItemsSource = Catalog.Signals.Select(x => new Choice(x.Key, x.Value.Title));
        foreach (var (key, prop) in Catalog.Properties)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var title = new TextBlock { Text = prop.Title, Width = 110, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = prop.Title, VerticalAlignment = VerticalAlignment.Center };
            var value = new TextBlock { Width = 54, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            value.Cursor = Cursors.Hand;
            value.MouseLeftButtonDown += (_, _) =>
            {
                Advanced.IsExpanded = true;
                Target.SelectedValue = key;
                Target.Focus();
                Summary.BringIntoView();
                BindingTitle.BringIntoView();
            };
            var slider = new Slider
            {
                Minimum = prop.Min, Maximum = prop.Max, TickFrequency = prop.Step, SmallChange = prop.Step,
                LargeChange = prop.Step * 5, ToolTip = $"{prop.Min} … {prop.Max}"
            };
            AutomationProperties.SetName(slider, prop.Title);
            slider.ValueChanged += (_, _) =>
            {
                if (syncing || active is null) return;
                BeforeEdit(active.Id + "." + key);
                active.Values[key] = Math.Round(slider.Value, 4);
                Changed();
            };
            sliders.Add(key, slider);
            numbers.Add(key, value);
            DockPanel.SetDock(value, Dock.Right);
            row.Children.Add(title);
            row.Children.Add(value);
            row.Children.Add(slider);
            var group = key switch
            {
                "mass" or "drag" or "bounce" or "friction" => Physics,
                "red" or "green" or "blue" or "metal" or "rough" or "tiling" or "u" or "v" or "mix" or "speed" => MaterialSliders,
                _ => Controls
            };
            group.Children.Add(row);
        }
        foreach (string hex in new[] { "#38DAD0", "#78AFFF", "#AD99FF", "#F589C6", "#FFAE6B", "#EBF297", "#EBF0FF", "#47587A" })
        {
            var button = new Button
            {
                Background = (Brush)new BrushConverter().ConvertFromString(hex)!,
                ToolTip = hex, Margin = new Thickness(2), MinHeight = 24
            };
            AutomationProperties.SetName(button, "Цвет " + hex);
            button.Click += (_, _) => { if (active != null) Replace(active with { Color = hex }); };
            Palette.Children.Add(button);
        }
        Motion.IsChecked = SystemParameters.ClientAreaAnimation;
        LoadScene(initial, sceneTitle);
        timer.Tick += (_, _) => Sample();
        animation.Tick += (_, _) =>
        {
            double dt = Math.Min(.1, clock.Elapsed.TotalSeconds);
            clock.Restart();
            View.Update(scene, sample, dt);
            Rain.Draw(View.Environment, View.Time);
        };
        Loaded += (_, _) => { timer.Start(); Render(); };
        StateChanged += (_, _) => Render();
        Closed += (_, _) => { timer.Stop(); animation.Stop(); sensors.Dispose(); };
    }

    private void BeforeEdit(string? property = null)
    {
        long now = Environment.TickCount64;
        if (property == null || property != lastEdit || now - lastChange > 500 || redo.Count > 0)
        {
            undo.Add(new(scene.Snapshot(), Parts.SelectedIndex, revision));
            if (undo.Count > 40) undo.RemoveAt(0);
            // Shared meshes cost nothing per slider step, but replacements can retain large arrays.
            while (undo.Count > 1 && undo.SelectMany(x => x.Snapshot.Objects)
                .Select(p => p.Geometry).OfType<GeometryData>().Distinct()
                .Sum(g => (long)(g.Asset?.Bytes.Length ?? 0) + 4*(g.Positions.Length + g.Indices.Length) + 4L*(g.Asset?.Pixels ?? 0)) +
                undo.SelectMany(x=>x.Snapshot.Objects).Select(p=>p.Texture).OfType<byte[]>().Distinct().Sum(b=>(long)b.Length + 4L*Picture.Pixels(b)) > 64*1024*1024) undo.RemoveAt(0);
        }
        redo.Clear();
        revision = ++nextRevision;
        lastChange = now;
        lastEdit = property;
    }

    internal void UndoClick(object sender, RoutedEventArgs e) => Restore(undo, redo);
    internal void RedoClick(object sender, RoutedEventArgs e) => Restore(redo, undo);

    private void Restore(List<Edit> source, List<Edit> destination)
    {
        if (source.Count == 0) return;
        destination.Add(new(scene, Parts.SelectedIndex, revision));
        var edit = source[^1];
        source.RemoveAt(source.Count - 1);
        revision = edit.Revision;
        lastEdit = null;
        LoadScene(edit.Snapshot, caption, edit.Selected);
    }

    private record Choice(string Key, string Title)
    {
        public override string ToString() => Title;
    }

    internal void Resume(bool hardware, bool motion)
    {
        Motion.IsChecked = motion;
        Hardware.IsChecked = hardware && Hardware.IsEnabled;
        ModeChanged(this, new());
        caption = "Сцена на экране";
        Render();
    }

    internal void SendScene(object sender, RoutedEventArgs e)
    {
        if (applyScene == null) return;
        if (scene.Objects.Count == 0 && scene.Landscape=="none") { MessageBox.Show(this, "Сначала добавьте объект."); return; }
        try
        {
            scene.Validate();
            applyScene(scene.Snapshot(), Hardware.IsChecked == true && Simulate.IsChecked != true, Motion.IsChecked == true);
            Apply.Content = "Применено ✓";
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Не удалось применить сцену"); }
    }

    private void ImportModel(object sender, RoutedEventArgs e) => ReadModel(false);
    private void ReplaceModel(object sender, RoutedEventArgs e) => ReadModel(true);
    private async void ReadModel(bool replace)
    {
        var dialog = new OpenFileDialog { Filter = "Модель GLB (*.glb)|*.glb" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            Layout.IsEnabled = false;
            var geometry = await Task.Run(() => Glb.Read(dialog.FileName));
            if (!IsLoaded) return;
            if (replace && active != null)
            {
                var next = active with { Shape = "mesh", Geometry = geometry, Clip = 0 };
                ValidateReplacement(next);
                Replace(next);
                Inspect();
            }
            else AddModel(geometry);
        }
        catch (Exception ex)
        {
            if (IsLoaded) MessageBox.Show(this, ex.Message, "Не удалось импортировать GLB");
        }
        finally { Layout.IsEnabled = true; }
    }

    internal void AddModel(GeometryData geometry)
    {
        int n = 1;
        while (scene.Objects.Any(p => p.Id == $"mesh-{n}")) n++;
        var model = new Part($"mesh-{n}", "mesh", $"Модель {n}", geometry.Asset == null ? "#78AFFF" : "#FFFFFF") { Geometry = geometry };
        new Scene(scene.Version, [.. scene.Objects, model]).Validate();
        BeforeEdit();
        scene.Objects.Add(model);
        RefreshList(scene.Objects.Count - 1);
        RebuildParts();
    }

    private void LoadScene(Scene next, string name, int? restoredSelection = null)
    {
        if (!restoredSelection.HasValue)
        {
            undo.Clear();
            redo.Clear();
            revision = savedRevision = 0;
            lastEdit = null;
        }
        Apply.Content = "В редактор";
        syncing = true;
        scene = next;
        submitted=null;
        Accurate.IsChecked=scene.Landscape!="none";
        SyncWorld();
        if (scene.Landscape!="none") EnvironmentPanel.IsExpanded=true;
        caption = name;
        dirty = revision != savedRevision;
        Camera.Value = next.Camera;
        View.Aim(next.Camera);
        Parts.ItemsSource = next.Objects;
        Parts.SelectedIndex = restoredSelection ?? (next.Objects.Count > 0 ? 0 : -1);
        View.Build(next, reset: true);
        syncing = false;
        Inspect();
        Sample();
    }

    private void Replace(Part replacement)
    {
        BeforeEdit(active?.Name != replacement.Name ? replacement.Id + ".name" : null);
        int index = Parts.SelectedIndex;
        scene.Objects[index] = replacement;
        RefreshList(index);
        Changed(true);
    }

    private void RefreshList(int index)
    {
        syncing = true;
        Parts.Items.Refresh();
        Parts.SelectedIndex = index;
        active = Parts.SelectedItem as Part;
        if (active != null) Parts.ScrollIntoView(active);
        syncing = false;
    }

    internal void AddPart(object sender, RoutedEventArgs e)
    {
        if (scene.Objects.Count >= Catalog.Limit) return;
        var shape = (string)Shape.SelectedValue;
        int n = 1;
        while (scene.Objects.Any(p => p.Id == $"{shape}-{n}")) n++;
        var part = new Part($"{shape}-{n}", shape, $"{Catalog.Shapes[shape]} {n}", "#78AFFF");
        if (scene.Objects.Count > 0)
        {
            double[] offsets = [0, 1.3, -1.3, 2.6, -2.6];
            var positions = from y in offsets.Take(3) from x in offsets select (x, y);
            foreach (var (x, y) in positions)
            {
                if (scene.Objects.Any(p => Math.Abs(p.Base("x") - x) < .8 && Math.Abs(p.Base("y") - y) < .8)) continue;
                part.Values["x"] = x;
                part.Values["y"] = y;
                break;
            }
        }
        BeforeEdit();
        scene.Objects.Add(part);
        RefreshList(scene.Objects.Count - 1);
        RebuildParts();
    }

    internal void RemovePart(object sender, RoutedEventArgs e)
    {
        if (active is null) return;
        BeforeEdit();
        int index = Parts.SelectedIndex;
        scene.Nodes = scene.Nodes.Select(n => n.Target.StartsWith(active.Id+".",StringComparison.Ordinal)
            ? n with { Target = "" } : n).ToArray();
        scene.Objects.RemoveAt(index);
        for (int i = 0; i < scene.Objects.Count; i++)
            if (scene.Objects[i].Parent == active.Id) scene.Objects[i] = scene.Objects[i] with { Parent = null };
        RefreshList(Math.Min(index, scene.Objects.Count - 1));
        RebuildParts();
    }

    private void RebuildParts()
    {
        submitted=null;
        Apply.Content = "В редактор";
        dirty = true;
        View.Build(scene);
        Inspect();
    }

    private void SelectPart(object sender, SelectionChangedEventArgs e)
    {
        if (!syncing)
        {
            if (scene.Landscape!="none" && Parts.SelectedItem!=null) EnvironmentPanel.IsExpanded=false;
            Inspect();
        }
    }

    private void Inspect()
    {
        syncing = true;
        active = Parts.SelectedItem as Part;
        Inspector.Visibility = active == null ? Visibility.Collapsed : Visibility.Visible;
        if (active != null)
        {
            PartTitle.Text = Catalog.Shapes.GetValueOrDefault(active.Shape, "Модель") + "  ·  " + active.Id;
            PartName.Text = active.Name;
            SyncPhysics();
            SyncAppearance();
            foreach (var (key, slider) in sliders) slider.Value = active.Base(key);
            Target.SelectedValue = active.Links.Keys.FirstOrDefault() ?? "size";
            ShowLink();
        }
        syncing = false;
        Render();
    }

    private void Rename(object sender, TextChangedEventArgs e)
    {
        if (syncing || active == null) return;
        var name = PartName.Text.Trim();
        if (name.Length == 0 || name.Any(char.IsControl)) return;
        Replace(active with { Name = name });
    }

    private void RestoreName(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (active == null || PartName.Text == active.Name) return;
        syncing = true;
        PartName.Text = active.Name;
        syncing = false;
    }

    private void Pick(object sender, MouseButtonEventArgs e)
    {
        if (Header.Visibility != Visibility.Visible) return;
        if (View.Pick(e.GetPosition(View)) is string id)
        {
            Parts.SelectedItem = scene.Objects.Single(p => p.Id == id);
            Parts.ScrollIntoView(Parts.SelectedItem);
            if (active == null || !View.CaptureMouse()) return;
            startPoint = e.GetPosition(View);
            grabbed = active;
            anchor = new(active.Values);
            moved = false;
        }
    }

    private void Rotate(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (syncing) return;
        BeforeEdit("camera");
        scene.Camera = Camera.Value;
        View.Aim(scene.Camera);
        Changed();
    }

    private void ResetCamera(object sender, RoutedEventArgs e) => Camera.Value = 0;

    private void TargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!syncing && active != null) ShowLink();
    }

    private void ShowLink()
    {
        Message.Text = "";
        string key = (string)Target.SelectedValue;
        var prop = Catalog.Properties[key];
        active!.Tracks.TryGetValue(key, out var track);
        Goal.Text = (track?.To ?? prop.Max).ToString();
        Period.Text = (track?.Seconds ?? 4).ToString();
        active.Links.TryGetValue(key, out var link);
        Source.SelectedValue = link?.Source ?? "cpu.load";
        var signal = Catalog.Signals[(string)Source.SelectedValue];
        InputTitle.Text = "Датчик, " + signal.Unit;
        Low.Text = (link?.Low ?? signal.Min).ToString();
        High.Text = (link?.High ?? signal.DefaultHigh).ToString();
        From.Text = (link?.From ?? prop.Min).ToString();
        To.Text = (link?.To ?? prop.Max).ToString();
        Unlink.IsEnabled = link != null;
    }

    private void SourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncing || Source.SelectedValue is not string key) return;
        var signal = Catalog.Signals[key];
        InputTitle.Text = "Датчик, " + signal.Unit;
        Low.Text = signal.Min.ToString();
        High.Text = signal.DefaultHigh.ToString();
    }

    internal void ApplyLink(object sender, RoutedEventArgs e)
    {
        if (active == null) return;
        var key = (string)Target.SelectedValue;
        try
        {
            static double Value(TextBox input) => double.Parse(input.Text.Trim().Replace(',', '.'),
                NumberStyles.Float, CultureInfo.InvariantCulture);
            var candidate = active with { Links = new(active.Links), Tracks = new(active.Tracks) };
            candidate.Tracks.Remove(key);
            candidate.Links[key] = new((string)Source.SelectedValue, Value(Low), Value(High), Value(From), Value(To));
            ValidateReplacement(candidate);
            BeforeEdit();
            active.Tracks.Remove(key);
            active.Links[key] = candidate.Links[key];
            ShowLink();
            Changed();
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException)
        {
            var prop = Catalog.Properties[key];
            Message.Text = $"Слева укажите два возрастающих значения датчика. Справа допустимы значения от {prop.Min} до {prop.Max}.";
        }
    }

    internal void ClearLink(object sender, RoutedEventArgs e)
    {
        if (active == null) return;
        BeforeEdit();
        active.Links.Remove((string)Target.SelectedValue);
        ShowLink();
        Changed();
    }

    private void TestChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!syncing && Simulate.IsChecked == true) Sample();
    }

    internal void ModeChanged(object sender, RoutedEventArgs e)
    {
        Apply.Content = "В редактор";
        Test.IsEnabled = Simulate.IsChecked == true;
        Hardware.IsEnabled = !Test.IsEnabled;
        Sample();
    }

    private void Sample()
    {
        bool demo = Simulate.IsChecked == true;
        ReadingTitle.Text = demo ? "Тестовые данные" : "Данные Windows";
        sensors.SetHardware(!demo && Hardware.IsChecked == true);
        sample = demo ? WindowsSignals.Simulate(Test.Value) : sensors.Read();
        Readings.Text = string.Join("\n", Catalog.Signals.Select(x =>
            $"{x.Value.Title}   " + (sample[x.Key] is double v ? $"{v:0.#} {x.Value.Unit}" : "—")));
        Render();
    }

    private void Changed(bool rebuild = false)
    {
        Apply.Content = "В редактор";
        dirty = true;
        submitted=null;
        if (rebuild) View.Build(scene);
        Render();
    }

    private void Render()
    {
        bool animate = IsLoaded && WindowState != WindowState.Minimized && Motion.IsChecked == true &&
            Dynamics.Moving(scene, sample);
        View.Update(scene, sample, playing:animate && Accurate.IsChecked!=true);
        WorldInfo();
        Rain.Draw(View.Environment, View.Time);
        RefreshDisplay();
        Assistant.Visibility = Draft?.Invoke() == null ? Visibility.Collapsed : Visibility.Visible;
        if (animate && !animation.IsEnabled) clock.Restart();
        animation.IsEnabled = animate && Accurate.IsChecked!=true;
        FileLabel.Text = caption + (dirty ? "  •" : "");
        State.Text = (Simulate.IsChecked == true ? "Тест" : "Windows") + $"   /   Объекты   {scene.Objects.Count} из {Catalog.Limit}";
        Remove.IsEnabled = active != null;
        Remove.Visibility=scene.Objects.Count==0 ? Visibility.Collapsed : Visibility.Visible;
        Undo.IsEnabled = undo.Count > 0;
        Redo.IsEnabled = redo.Count > 0;
        Empty.Visibility = scene.Objects.Count == 0 && scene.Landscape=="none" ? Visibility.Visible : Visibility.Collapsed;
        Add.IsEnabled = scene.Objects.Count < Catalog.Limit;
        if (active == null) return;
        foreach (var (key, number) in numbers)
        {
            bool bound = active.Links.ContainsKey(key) || active.Tracks.ContainsKey(key) || scene.Nodes.Any(n=>n.Target==active.Id+"."+key);
            double value = HasDraftValues && controls.Selected==active.Id
                ? controls.PartValues[key] : View.Value(active.Id,key);
            number.Text = value.ToString("0.##");
            number.Foreground = (Brush)FindResource(bound ? "Accent" : "Ink");
            number.ToolTip = $"Базовое значение {active.Base(key)}. Настроить связь";
        }
        Summary.Text = string.Join("",scene.Nodes.Where(n=>n.Target.StartsWith(active.Id+".",StringComparison.Ordinal))
            .Select(n=>$"Узел {n.Id} → {Catalog.Properties[n.Target.Split('.')[1]].Title}\n"))
            + string.Join("", active.Tracks.Select(k => $"{Catalog.Properties[k.Key].Title} → {k.Value.To} за цикл {k.Value.Seconds} с\n")) + (active.Links.Count == 0 ? "Прямых связей нет. Узлы имеют приоритет над датчиками и циклами."
            : string.Join("\n", active.Links.Select(x =>
                $"{Catalog.Signals[x.Value.Source].Title} → {Catalog.Properties[x.Key].Title}")) +
                "\nПри потере данных действуют базовые значения.");
    }

    private bool CanReplace() => !dirty || MessageBox.Show(this, applyScene == null
        ? "Закрыть без сохранения файла?" : "Закрыть без сохранения файла? На экране останется последняя применённая версия.",
        "Студия 3D", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void WindowClosing(object? sender, CancelEventArgs e) => e.Cancel = !CanReplace();

    private void NewScene(object sender, RoutedEventArgs e)
    {
        if (CanReplace()) LoadScene(new(Catalog.Version, []), "Новая сцена");
    }

    private void OpenScene(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Filter };
        if (dialog.ShowDialog(this) == true) Open(dialog.FileName);
    }

    private void Open(string path)
    {
        try
        {
            var parsed = Scene.Read(path);
            if (CanReplace()) LoadScene(parsed, Library.Catalog.FirstOrDefault(e=>e.Path==path)?.Title ?? Path.GetFileName(path));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Не удалось открыть сцену"); }
    }

    private void SaveScene(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = Filter, DefaultExt = ".screenscene" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (Library.Catalog.Any(e=>string.Equals(dialog.FileName,e.Path,StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Сохраните сцену под другим именем, чтобы оставить пример.");
            scene.Save(dialog.FileName);
            caption = Path.GetFileName(dialog.FileName);
            savedRevision = revision;
            lastEdit = null;
            dirty = false;
            Render();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Не удалось сохранить сцену"); }
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat) return;
        if (grabbed != null)
        {
            if (e.Key == Key.Escape) View.ReleaseMouseCapture();
            e.Handled = true;
            return;
        }
        if (Layout.IsEnabled && Keyboard.Modifiers == ModifierKeys.Control &&
            Keyboard.FocusedElement is not TextBox && e.Key is Key.Z or Key.Y or Key.S)
        {
            if (e.Key == Key.S) SaveScene(sender, e);
            else if (e.Key == Key.Z) UndoClick(sender, e);
            else RedoClick(sender, e);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F11 || (e.Key == Key.Escape && Header.Visibility != Visibility.Visible))
        {
            Preview(sender, e);
            e.Handled = true;
        }
    }

    internal void Preview(object sender, RoutedEventArgs e)
    {
        var next = Header.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        Header.Visibility = Sidebar.Visibility = Right.Visibility = Footer.Visibility = Tools.Visibility = next;
    }
}
