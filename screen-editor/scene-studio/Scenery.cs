using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Diagnostics;
using SceneEngine.LiveScenes;

namespace JungleScreen.Scenes;

internal static class Scenery
{
    // Keys remain stable for JSON and MCP. Match the names on the node board
    // and in the inspector to the actual uniforms in the selected environment.
    internal static string Title(string kind,string key) => (kind,key) switch
    {
        ("fjord","fillPower") => "Сияние",
        ("fjord","rimPower") => "Отражения",
        ("fjord","fall") => "Снегопад",
        ("rain","power") => "Фонарь",
        ("rain","fillPower") => "Неон",
        ("rain","rimPower") => "Фонарики",
        ("rain","waves") => "Рябь",
        ("rain","fall") => "Дождь",
        ("orbit","power") => "Солнце",
        ("orbit","fillPower") => "Атмосфера",
        ("orbit","rimPower") => "Огни городов",
        ("orbit","waves") => "Восход",
        ("orbit","fall") => "Облачность",
        ("orbit","wind") => "Сдвиг облаков",
        _ => World.Ranges[key].Title
    };

    internal static bool Primary(string key) => key is "power" or "fillPower" or "rimPower" or "waves" or "wind" or "fall";
    internal static readonly Dictionary<string,string> Kinds = new()
    {
        ["none"]="Студийный фон",
        ["fjord"]="Полярная ночь",
        ["orbit"]="На орбите",
        ["rain"]="После дождя",
        ["club"]="Импульсный зал",
        ["moon"]="Лунная бухта",
        ["balance"]="Цветная студия"
    };
}

internal partial class StudioWindow
{
    internal StudioFeed? Feed { get; init; }
    private StudioFeed? standalone;
    private Thread? standaloneThread;
    private readonly DispatcherTimer display=new() { Interval=TimeSpan.FromMilliseconds(33) };
    private Scene? submitted;
    private WriteableBitmap? screen;
    private StudioFeed.Readout controls=new();
    private bool HasDraftValues => Accurate.IsChecked==true && submitted!=null && controls.WorldValues.Count!=0;
    private long nextReadout;
    private volatile bool finished;
    private string? startupError;

    private void ConfigureDisplay()
    {
        Landscape.ItemsSource=Scenery.Kinds.Select(p=>new Choice(p.Key,p.Value));
        // Keep the selected object reachable even with the shortest supported window.
        Layout.SizeChanged+=(_,_) =>
        {
            bool compact=Layout.ActualHeight<620;
            EnvironmentLabel.Visibility=compact ? Visibility.Collapsed : Visibility.Visible;
            ReadingsPanel.MaxHeight=compact ? 40 : 60;
        };
        Parts.PreviewMouseLeftButtonUp+=(_,e)=>
        {
            if (scene.Landscape!="none" && e.OriginalSource is DependencyObject source &&
                System.Windows.Controls.ItemsControl.ContainerFromElement(Parts,source) is System.Windows.Controls.ListBoxItem)
                EnvironmentPanel.IsExpanded=false;
        };
        display.Tick+=(_,_)=>ReadDisplay();
        Closed+=(_,_)=>
        {
            StopDisplay();
            finished=true;
        };
    }

    private void ReadDisplay()
    {
        if (WindowState==WindowState.Minimized) return;
        string? error=Volatile.Read(ref startupError);
        if (error!=null && standaloneThread is { IsAlive:true }) return;
        if (error==null && (Feed??standalone)!.TryRead(screen!,out error))
        {
            // Keep the full precision values of every displayed frame. Only
            // throttle text updates, never the value captured by «Вручную».
            long now=Environment.TickCount64;
            if ((Feed??standalone)!.TryReadControls(ref controls) && (now>=nextReadout || Motion.IsChecked!=true))
            {
                nextReadout=now+120;
                foreach (var (key,value) in controls.WorldValues)
                    worldLabels[key].Value.Text=value.ToString("0.##");
                if (controls.Selected==active?.Id)
                    foreach (var (key,value) in controls.PartValues)
                        ShowNumber(numbers[key],value);
            }
            OutputImage.Source=screen;
            OutputImage.Visibility=Visibility.Visible;
            View.Visibility=Rain.Visibility=Visibility.Hidden;
        }
        if (error==null) return;
        Accurate.IsChecked=false;
        Render();
        MessageBox.Show(this,error,"Предпросмотр OpenGL");
    }

    private void StopDisplay()
    {
        display.Stop();
        (Feed??standalone)?.Set(null);
        // On restore the last image still owns its readout until a new frame arrives.
        if (WindowState!=WindowState.Minimized) submitted=null;
    }

    private void RefreshDisplay(bool reset=false)
    {
        if (!IsLoaded || finished) return;
        if (Accurate.IsChecked!=true || WindowState==WindowState.Minimized)
        {
            StopDisplay();
            OutputImage.Visibility=Visibility.Collapsed;
            View.Visibility=Rain.Visibility=Visibility.Visible;
            return;
        }
        if (Feed==null && !display.IsEnabled) EnsureStandalone();
        screen??=new WriteableBitmap(960,480,96,96,PixelFormats.Bgr32,null);
        if (reset || submitted==null)
        {
            controls.WorldValues.Clear();
            submitted=scene.Snapshot();
        }
        nextReadout=0;
        (Feed??standalone)!.Set(new(submitted,sample,Motion.IsChecked==true &&
            (scene.Landscape!="none" || Dynamics.Moving(scene,sample)),active?.Id));
        display.Start();
    }

    private void EnsureStandalone()
    {
        // Only the dispatcher starts threads. A live one owns its context through
        // disposal, even while the preview is hidden or the draft has failed.
        if (standaloneThread is { IsAlive:true }) return;
        startupError=null;
        var feed=standalone=new StudioFeed();
        try
        {
            standaloneThread=new Thread(()=>RenderStandalone(feed)) { IsBackground=true, Name="Studio GL" };
            standaloneThread.SetApartmentState(ApartmentState.STA);
            standaloneThread.Start();
        }
        catch (Exception ex) { startupError=ex.GetBaseException().Message; }
    }

    private void RenderStandalone(StudioFeed feed)
    {
        try
        {
            using var context=new LiveSceneRenderer(Path.Combine(AppContext.BaseDirectory,"assets","live-scenes"));
            using var worker=new StudioFeed.Worker(feed);
            var clock=Stopwatch.StartNew();
            while (!finished)
            {
                worker.Tick(clock.Elapsed.TotalSeconds);
                Thread.Sleep(Volatile.Read(ref feed.Current)==null ? 180 : 32);
            }
        }
        catch (Exception ex) { Volatile.Write(ref startupError,ex.GetBaseException().Message); }
    }

    private void AccurateChanged(object sender,RoutedEventArgs e)
    {
        if (!syncing) Render();
    }

    private void LandscapeChanged(object sender,RoutedEventArgs e)
    {
        if (syncing || Landscape.SelectedValue is not string key) return;
        BeforeEdit();
        scene.Landscape=key;
        scene.ShowWidgets=WithWidgets.IsChecked==true;
        if (key!="none") Accurate.IsChecked=true;
        Changed(true);
    }
}
