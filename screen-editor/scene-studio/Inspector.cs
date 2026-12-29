using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Media3D;
using Microsoft.Win32;

namespace JungleScreen.Scenes;

internal partial class StudioWindow
{
    internal Func<Scene?>? Draft { get; init; }
    private readonly Dictionary<string,Slider> environment = new();
    private Part? grabbed;
    private Point startPoint;
    private Dictionary<string,double> anchor = new();
    private bool moved;

    private void DragObject(object sender, MouseEventArgs e)
    {
        if (grabbed == null || View.Camera is not OrthographicCamera camera || View.ActualWidth <= 0) return;
        var delta = e.GetPosition(View) - startPoint;
        if (!moved && delta.Length < SystemParameters.MinimumHorizontalDragDistance) return;
        double scale = camera.Width / View.ActualWidth;
        var (s,c) = Math.SinCos(scene.Camera * Math.PI / 180);
        Shift("x", delta.X * scale * c);
        Shift("z", -delta.X * scale * s);
        Shift("y", -delta.Y * scale * Math.Sqrt(1 + .32*.32));
        if (moved) Render();

        void Shift(string key, double offset)
        {
            if (scene.Nodes.Any(n=>n.Target==grabbed.Id+"."+key) || grabbed.Links.ContainsKey(key) || grabbed.Tracks.ContainsKey(key) || Math.Abs(offset) < 1e-10 && !moved) return;
            var spec = Catalog.Properties[key];
            double target = Math.Round(Math.Clamp(anchor.GetValueOrDefault(key, spec.Default) + offset, spec.Min, spec.Max), 3);
            if (target == grabbed.Base(key)) return;
            moved = true;
            grabbed.Values[key] = target;
            syncing = true;
            sliders[key].Value = target;
            syncing = false;
        }
    }

    private void EndMove(object sender, MouseButtonEventArgs e)
    {
        if (grabbed == null) return;
        if (moved)
        {
            var result = new Dictionary<string,double>(grabbed.Values);
            RestoreAnchor();
            BeforeEdit();
            foreach (var (key,value) in result) grabbed.Values[key] = value;
            Changed();
        }
        grabbed = null;
        View.ReleaseMouseCapture();
    }

    private void LostMove(object sender, MouseEventArgs e)
    {
        if (grabbed == null) return;
        if (moved) RestoreAnchor();
        grabbed = null;
        Inspect();
    }

    private void RestoreAnchor()
    {
        grabbed!.Values.Clear();
        foreach (var (key,value) in anchor) grabbed.Values[key] = value;
    }

    private readonly Dictionary<string,(TextBlock Title,TextBlock Value,Button Manual)> worldLabels=new();

    private void EnvironmentClick(object sender,RoutedEventArgs e)
    {
        EnvironmentPanel.IsExpanded=true;
        EnvironmentPanel.BringIntoView();
        Landscape.Focus();
    }

    private void WorldInfo()
    {
        bool effects=scene.Landscape!="none";
        SceneHint.Visibility=effects ? Visibility.Visible : Visibility.Collapsed;
        SceneName.Content=Scenery.Kinds[scene.Landscape];
        EnvironmentHelp.Visibility=effects ? Visibility.Visible : Visibility.Collapsed;
        EnvironmentHelp.Text=scene.Objects.Count>0
            ? "Выберите объект слева, чтобы открыть его свойства."
            : "Для настройки модели добавьте объект или импортируйте GLB.";
        bool models=scene.Objects.Count!=0;
        Water.Visibility=effects && !models && !scene.World.Ocean ? Visibility.Collapsed : Visibility.Visible;
        Snow.Visibility=scene.Landscape is "orbit" or "rain" ? Visibility.Collapsed : Visibility.Visible;
        Snow.ToolTip=scene.Landscape=="fjord" ? "Показывать снегопад" : "Вместо дождя идёт снег";
        bool driven=false;
        foreach (var (key,fields) in worldLabels)
        {
            var node=scene.Nodes.FirstOrDefault(n=>n.Target=="world."+key);
            bool active=node!=null;
            driven|=active;
            var slider=environment[key];
            string label=Scenery.Title(scene.Landscape,key);
            fields.Title.Text=label;
            fields.Title.ToolTip=label+" · world."+key;
            AutomationProperties.SetName(slider,label);
            AutomationProperties.SetName(fields.Manual,label+" · перейти на ручное управление");
            fields.Manual.Visibility=active ? Visibility.Visible : Visibility.Collapsed;
            slider.Visibility=active ? Visibility.Collapsed : Visibility.Visible;
            ((FrameworkElement)fields.Title.Parent).Visibility=effects && !models && !active &&
                !Scenery.Primary(key) && !scene.World.Ocean ? Visibility.Collapsed : Visibility.Visible;
            double value=HasDraftValues ? controls.WorldValues[key] : View.Environment[key];
            fields.Value.Text=value.ToString("0.##");
            fields.Value.Foreground=(Brush)FindResource(active?"Accent":"Ink");
            fields.Value.ToolTip=active ? $"Узел {node!.Id}. Нажмите для настройки" : "Ручное значение";
            fields.Value.Focusable=active;
            fields.Value.Cursor=active ? Cursors.Hand : Cursors.Arrow;
        }
        DrivenHint.Visibility=driven ? Visibility.Visible : Visibility.Collapsed;
        DrivenHint.Text="Нажмите фиолетовое число, чтобы открыть узел. Кнопка «Вручную» отключит эту связь.";
    }

    private void BuildWorld()
    {
        Body.ItemsSource = new Choice[] { new("fixed","Закрепить"), new("free","Свободное падение"), new("float","Плавать на воде") };
        foreach (var (key, r) in World.Ranges.OrderByDescending(pair=>Scenery.Primary(pair.Key)))
        {
            var row = new DockPanel { Margin = new(0,4,0,4) };
            var number = new TextBlock { Width = 44, TextAlignment = TextAlignment.Right, Foreground = Brushes.White };
            var slider = new Slider { Minimum = r.Min, Maximum = r.Max, SmallChange = r.Step, TickFrequency = r.Step,
                IsSnapToTickEnabled = true, Value = r.Default };
            AutomationProperties.SetName(slider,r.Title);
            DockPanel.SetDock(number, Dock.Right);
            row.Children.Add(number);
            var title = new TextBlock { Text = r.Title, Width = 99, Foreground = Brushes.White };
            var manual=new Button { Content="Вручную", Padding=new(3,1,3,1), Background=(Brush)FindResource("Raised"),
                ToolTip="Оставить текущее значение и снять связь. Ctrl+Z вернёт её." };
            manual.Click+=(_,_)=>ManualValue(key);
            worldLabels[key]=(title,number,manual);
            number.MouseLeftButtonUp+=(_,_)=>ShowDriver("world."+key);
            number.KeyDown+=(_,e)=>
            {
                if (e.Key!=Key.Enter && e.Key!=Key.Space) return;
                e.Handled=true;
                if (!e.IsRepeat) ShowDriver("world."+key);
            };
            row.Children.Add(title);
            var input=new Grid();
            input.Children.Add(slider);
            input.Children.Add(manual);
            row.Children.Add(input);
            WorldSliders.Children.Add(row);
            environment[key] = slider;
            number.Text = r.Default.ToString("0.##");
            slider.ValueChanged += (_,_) =>
            {
                number.Text = slider.Value.ToString("0.##");
                if (syncing) return;
                BeforeEdit("world." + key);
                scene.World.Values[key] = Math.Round(slider.Value, 4);
                Changed();
            };
        }
    }

    private bool ShowDriver(string target)
    {
        if (scene.Nodes.FirstOrDefault(n=>n.Target==target) is not {} node) return false;
        var dialog=new NodeWindow(scene,node);
        if (ConfirmDriver(dialog)) ApplyNodes(dialog.Nodes);
        return true;
    }

    protected virtual bool ConfirmDriver(NodeWindow dialog)
    {
        dialog.Owner=this;
        return dialog.ShowDialog()==true;
    }

    internal void ManualValue(string key)
    {
        int i=Array.FindIndex(scene.Nodes,n=>n.Target=="world."+key);
        if (i<0) return;
        var range=World.Ranges[key];
        double value=HasDraftValues ? controls.WorldValues[key] : View.Environment[key];
        BeforeEdit();
        scene.Nodes[i]=scene.Nodes[i] with { Target="" };
        scene.World.Values[key]=Math.Clamp(value,range.Min,range.Max);
        syncing=true;
        environment[key].Value=scene.World.Values[key];
        syncing=false;
        Changed(true);
    }

    private void SyncWorld()
    {
        WithWidgets.IsChecked=scene.ShowWidgets;
        Landscape.SelectedValue=scene.Landscape;
        Water.IsChecked = scene.World.Ocean;
        Snow.IsChecked = scene.World.Snow;
        foreach (var (k, slider) in environment) slider.Value = scene.World[k];
    }

    private void SetWeather(object sender, RoutedEventArgs e)
    {
        BeforeEdit();
        scene.World.Ocean = Water.IsChecked == true;
        scene.World.Snow = Snow.IsChecked == true;
        Changed(true);
    }

    private void ValidateReplacement(Part candidate)
    {
        var next = scene.Snapshot();
        next.Objects[Parts.SelectedIndex] = candidate;
        next.Validate();
    }

    private void SyncPhysics()
    {
        Body.SelectedValue = active!.Body;
        Follow.IsEnabled = active.Body == "fixed";
        var options = new List<Choice> { new("", "Без привязки") };
        foreach (var p in scene.Objects)
        {
            var node = p;
            while (node.Id != active.Id && node.Parent != null)
                node = scene.Objects.First(x => x.Id == node.Parent);
            if (node.Id != active.Id) options.Add(new(p.Id, p.Name));
        }
        Follow.ItemsSource = options;
        Follow.SelectedValue = active.Parent ?? "";
        FollowRotation.IsChecked = active.FollowRotation;
        FollowRotation.IsEnabled = active.Parent != null;
    }

    private void BodyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncing || active == null || Body.SelectedValue is not string mode) return;
        Replace(active with { Body = mode, Parent = null, FollowRotation = false });
        Inspect();
    }

    private void FollowChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncing || active == null || Follow.SelectedValue is not string key) return;
        Replace(active with { Parent = key == "" ? null : key, FollowRotation = key != "" && active.FollowRotation });
        FollowRotation.IsEnabled = key != "";
        FollowRotation.IsChecked = active.FollowRotation;
    }

    private void RotationLinkChanged(object sender, RoutedEventArgs e)
    {
        if (!syncing && active?.Parent != null)
            Replace(active with { FollowRotation = FollowRotation.IsChecked == true });
    }

    internal void SetTrack(object sender, RoutedEventArgs e)
    {
        if (active == null) return;
        string key = (string)Target.SelectedValue;
        try
        {
            static double Number(TextBox field) => double.Parse(field.Text.Replace(',','.'), NumberStyles.Float, CultureInfo.InvariantCulture);
            var part = active with { Tracks = new(active.Tracks), Links = new(active.Links) };
            part.Tracks[key] = new(Number(Goal), Number(Period));
            part.Links.Remove(key);
            ValidateReplacement(part);
            Replace(part);
            ShowLink();
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException)
        {
            var r = Catalog.Properties[key];
            Message.Text = $"Значение от {r.Min} до {r.Max}, период от 0,2 до 120 с.";
        }
    }

    private void ClearTrack(object sender, RoutedEventArgs e)
    {
        if (active == null || Target.SelectedValue is not string key || !active.Tracks.ContainsKey(key)) return;
        BeforeEdit();
        active.Tracks.Remove(key);
        ShowLink();
        Changed();
    }

    private void Restart(object sender, RoutedEventArgs e) { submitted=null; rebuildView=true; Render(); }
    private void LoadDraft(object sender, RoutedEventArgs e)
    {
        if (Draft?.Invoke() is Scene draft && CanReplace())
        {
            LoadScene(draft.Snapshot(), "Черновик ИИ");
            dirty = true;
            savedRevision = -1;
            Render();
        }
    }

    private void ExportModel(object sender, RoutedEventArgs e)
    {
        if (active == null) return;
        var dialog = new SaveFileDialog { Filter = "Геометрия GLB (*.glb)|*.glb", DefaultExt = ".glb" };
        if (dialog.ShowDialog(this) != true) return;
        try { ModelWriter.Write(active, dialog.FileName); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Экспорт GLB"); }
    }
}

internal sealed class Precipitation : FrameworkElement
{
    private static readonly Pen Streak = new(new SolidColorBrush(Color.FromArgb(110,165,212,255)), 1);
    private World? world;
    private double time;
    public Precipitation() { }
    internal void Draw(World w, double t)
    {
        world = w;
        time = t;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (world == null) return;
        for (int i = 0; i < 420 * world["fall"]; i++)
        {
            var (x,y) = world.Drop(i,time);
            Point p = new(x*ActualWidth,y*ActualHeight);
            if (world.Snow) dc.DrawEllipse(Brushes.AliceBlue,null,p,1+i%3,1+i%3);
            else dc.DrawLine(Streak,p,new(p.X+world["wind"]*1.6,p.Y+12));
        }
    }
}
