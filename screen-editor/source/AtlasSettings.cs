using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SceneEngine.LiveScenes;

namespace JungleScreen;

internal partial class AtlasWindow
{
    internal record Choice(string Key, string Name, string Icon);

    private static readonly Choice[] Weather =
    [
        new("winter-night","Зимняя ночь","MoonStar"), new("clear","Ясно","Sun"),
        new("sunset","Закат","Sunset"), new("rain","Дождь","CloudRain"),
        new("thunderstorm","Гроза","CloudLightning"), new("snow","Снег","Snowflake"),
        new("dawn","Рассвет","Sunrise"), new("fog","Туман","CloudFog"),
        new("partly-cloudy","Переменная облачность","CloudSun"),
        new("overcast","Пасмурно","Cloud"), new("drizzle","Морось","CloudDrizzle"),
        new("freezing-rain","Ледяной дождь","CloudRainWind"), new("sleet","Мокрый снег","CloudSnow"),
        new("snowstorm","Ночной снегопад","CloudSnow"), new("hail","Град","CloudHail"),
        new("night","Ночь","Moon"), new("wet-dusk","Влажные сумерки","CloudMoon"),
        new("off","Без погоды","CloudOff"), new("auto","По координатам","MapPin")
    ];

    private static readonly Choice[] Effects =
    [
        new("auto","Авто","Sparkles"), new("spark","Искра","Zap"), new("beetle","Жук","Bug"),
        new("dew","Капля","Droplet"), new("off","Без эффектов","Ban")
    ];

    private static readonly string[] Mixes = ["Штиль","Баланс","Шторм"];
    private static readonly int[][] WavePresets = [[1,1,1,1],[3,2,0,1],[3,3,3,3]];
    private static readonly int[] Levels = [1,2,0,3];
    private readonly List<(Button Button, Border Outline, Border Tick, TextBlock Label, Choice Item)> tiles = new();
    private readonly Dictionary<string,TextBlock> summaries = new();
    private readonly List<Button> mixes = new();
    private string? editorKey;
    private TextBlock? sensorInfo;
    private SceneOptions? lastOptions;
    private static Choice ByKey(string key) => Weather.First(w => w.Key == key);
    private int[] CurrentWaves => [Options.Direct,Options.Reflected,Options.CrossSea,Options.Chop];
    private int MixIndex => Array.FindIndex(WavePresets, p => p.SequenceEqual(CurrentWaves));

    private void SetupStory()
    {
        foreach (var (key,name,icon) in new[]{("waves","Волны","Waves"),("effects","Эффекты","Sparkles")})
        {
            var content = new DockPanel();
            var glyph = Glyph(icon);
            glyph.Margin = new Thickness(0,0,10,0);
            content.Children.Add(glyph);
            var value = summaries[key] = Label("",13);
            var field = new DockPanel();
            var arrow = Glyph("ChevronDown",15);
            DockPanel.SetDock(arrow,Dock.Right);
            field.Children.Add(arrow);
            field.Children.Add(value);
            var box = new Border { Background=Paint("#191B20"), Padding=new Thickness(10,6,9,6),
                BorderBrush=Paint("#41444F"), BorderThickness=new Thickness(1), CornerRadius=new CornerRadius(8),
                Child=field, Width=144 };
            DockPanel.SetDock(box,Dock.Right);
            content.Children.Add(box);
            content.Children.Add(Label(name,14));
            var button = MakeButton(name,()=>ShowEditor(key),content);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(0,4,0,4);
            button.MinHeight = 44;
            SettingsRows.Children.Add(button);
        }
        foreach (var host in new[] { Cards, WeatherSamples })
        foreach (var item in Weather.Take(6))
        {
            var tile = new Grid();
            var art = new Border
            {
                Background = new ImageBrush(Pic("scene-"+item.Key,true)) { Stretch=Stretch.UniformToFill },
                CornerRadius=new CornerRadius(8), Child=tile
            };
            var shadow = new Border
            {
                Background = new LinearGradientBrush(Color.FromArgb(0,12,14,20),Color.FromArgb(230,12,14,20),
                    new Point(0,.35),new Point(0,1)), CornerRadius=art.CornerRadius
            };
            var name = Label(item.Name,12,Brushes.White);
            name.VerticalAlignment = VerticalAlignment.Bottom;
            name.Margin = new Thickness(7,0,1,5);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var tick = new Border { Background=Rust, CornerRadius=new CornerRadius(10),
                Width=17, Height=17, Child=new Image { Source = Pic("Check",dark:true),Width=12,Height=12 },
                HorizontalAlignment=HorizontalAlignment.Right, VerticalAlignment=VerticalAlignment.Top, Margin=new Thickness(0,5,5,0) };
            tile.Children.Add(shadow);
            tile.Children.Add(name);
            tile.Children.Add(tick);
            var outline = new Border { CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(2),Child=art };
            var b = MakeButton(item.Name,()=>Apply(Options with {Weather=item.Key}),outline);
            b.ToolTip=item.Name;
            b.Margin=new Thickness(3);
            b.Padding = new Thickness(0);
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.VerticalContentAlignment = VerticalAlignment.Stretch;
            b.MouseEnter += (_, _) =>
            {
                if (paused || OutputActive || Options.Weather == item.Key) return;
                pendingHover = item.Key;
                hoverTimer.Start();
            };
            b.MouseLeave += (_, _) => EndHover();
            tiles.Add((b,outline,tick,name,item));
            host.Children.Add(b);
        }
        ShowLayerTab(false);
        CpuControls();
    }

    private void Apply(SceneOptions next)
    {
        EndHover();
        controller.ApplyOptions(next);
        if (paused) SetPaused(false);
        RefreshStory();
    }

    private void RefreshStory()
    {
        if (lastOptions != null && lastOptions.LiveCpu != Options.LiveCpu) CpuControls();
        lastOptions = Options;
        Pick(Demo,!Options.LiveCpu);
        Pick(Sensors,Options.LiveCpu);
        var item = ByKey(Options.Weather);
        WeatherCurrent.Text = item.Name;
        Headline.Content = Cards.Visibility == Visibility.Visible || Weather.Take(6).Contains(item) ? "Все варианты" : item.Name;
        AutomationProperties.SetName(Headline,"Погода · "+item.Name);
        foreach (var tile in tiles)
        {
            bool selected = tile.Item == item;
            tile.Outline.BorderBrush = selected ? Rust : Brushes.Transparent;
            tile.Tick.Visibility = selected ? Visibility.Visible : Visibility.Hidden;
            AutomationProperties.SetItemStatus(tile.Button,selected ? "Выбрано" : "");
        }
        summaries["waves"].Text = MixIndex < 0 ? "Вручную" : Mixes[MixIndex];
        summaries["effects"].Text = Effects.First(e=>e.Key==Options.Effect).Name;
        for (int i=0;i<mixes.Count;i++) PickMix(mixes[i], i == MixIndex);
        UpdateCpu();
    }

    private static void PickMix(Button b, bool selected)
    {
        b.Background = selected ? Rust : Brushes.Transparent;
        b.Foreground = selected ? Dark : Ink;
        AutomationProperties.SetItemStatus(b, selected ? "Выбрано" : "");
    }

    private void CpuControls()
    {
        CpuFields.Children.Clear();
        sensorInfo = null;
        if (!Options.LiveCpu)
        {
            AddSlider("Температура",20,100,Options.DemoTemperature,n=>n+" °C",
                n=>Apply(Options with {DemoTemperature=n}),CpuFields);
            AddSlider("Загрузка",0,100,Options.DemoLoad,n=>n+" %",
                n=>Apply(Options with {DemoLoad=n}),CpuFields);
        }
        else
        {
            sensorInfo = Label("",14);
            CpuFields.Children.Add(sensorInfo);
            UpdateCpu();
        }
    }

    private void UpdateCpu()
    {
        if (!Options.LiveCpu || sensorInfo == null) return;
        var status = controller.Cpu;
        var reading = status.Reading;
        string temperature = reading.TemperatureC?.ToString("0") ?? "—";
        string load = reading.LoadPercent?.ToString("0") ?? "—";
        sensorInfo.Text = $"Температура    {temperature} °C\nЗагрузка             {load} %\n\n" +
            (reading.TemperatureC.HasValue ? status.TemperatureSource :
            "Если температуры нет, проверьте экспорт HWiNFO или доступ к PawnIO.");
    }

    private void DemoClick(object sender, RoutedEventArgs e) => Apply(Options with {LiveCpu=false});
    private void SensorsClick(object sender, RoutedEventArgs e)
    {
        if (!controller.IsDemo) Apply(Options with {LiveCpu=true});
    }

    private void ShowEditor(string? key)
    {
        EndHover();
        var previous = editorKey;
        editorKey = key;
        Editor.Children.Clear();
        mixes.Clear();
        StoryScroll.Visibility = key == null ? Visibility.Visible : Visibility.Collapsed;
        EditorScroll.Visibility = key != null ? Visibility.Visible : Visibility.Collapsed;
        if (key == null)
        {
            if (previous != null) ((Button)SettingsRows.Children[previous=="waves"?0:1]).Focus();
            return;
        }
        var header = new StackPanel { Orientation=Orientation.Horizontal };
        var back = MakeButton("Назад",()=>ShowEditor(null),Glyph("ArrowLeft"));
        back.Background = Sand;
        back.Margin = new Thickness(0,0,9,0);
        back.Width = 34;
        back.Padding = new Thickness(3);
        header.Children.Add(back);
        var title = Label(key switch { "waves"=>"Волны", "effects"=>"Эффекты", _=>"Данные CPU" },17);
        title.FontWeight = FontWeights.SemiBold;
        header.Children.Add(title);
        Editor.Children.Add(header);
        if (key == "waves")
        {
            var presets = new UniformGrid { Rows=1, Columns=3, Background=Sand, Margin=new Thickness(0,6,0,3) };
            for (int n=0;n<3;n++)
            {
                int i=n;
                var b = MakeButton(Mixes[i],()=>SetMix(i));
                b.FontSize=14;
                b.Padding=new Thickness(2);
                mixes.Add(b);
                PickMix(b, MixIndex==i);
                presets.Children.Add(b);
            }
            Editor.Children.Add(presets);
            string[] names = ["Основная","Отражённая","Поперечная","Рябь"];
            for(int i=0;i<4;i++)
            {
                int index=i;
                AddSlider(names[i],0,3,Array.IndexOf(Levels,CurrentWaves[i]),
                    n=>JungleWaveLevels.PercentageFor(Levels[n])+" %",
                    n=> { var levels = CurrentWaves; levels[index]=Levels[n]; ApplyWaves(levels); });
            }
        }
        else if (key=="effects")
        {
            var group = new UniformGrid { Columns=2, Rows=3, Margin=new Thickness(0,10,0,0) };
            foreach (var fx in Effects)
            {
                var b = MakeButton(fx.Name,()=>{Apply(Options with { Effect=fx.Key });ShowEditor(null);});
                b.FontSize=14;
                b.Padding=new Thickness(2,7,2,7);
                b.Margin=new Thickness(2);
                b.Background = Options.Effect==fx.Key ? Rust : Sand;
                b.Foreground = Options.Effect==fx.Key ? Dark : Ink;
                group.Children.Add(b);
            }
            Editor.Children.Add(group);
        }
        EditorScroll.ScrollToTop();
        back.Focus();
    }

    private void ShowLayerTab(bool layers)
    {
        HideScenario();
        Pick(BackFromLayers,!layers);
        Pick(LayersTab,layers);
        LayerHost.Visibility = layers ? Visibility.Visible : Visibility.Collapsed;
        StoryScroll.Visibility = layers ? Visibility.Collapsed : Visibility.Visible;
    }

    private void LayersClick(object sender, RoutedEventArgs e)
    {
        if (LayerHost.Content != null) return;
        EndHover();
        if (editorKey != null) ShowEditor(null);
        var editor = controller.CreateEditor();
        if (editor == null) { Feedback("Редактор слоёв недоступен в этой сборке."); return; }
        LayerHost.Content = editor;
        ShowLayerTab(true);
        Reveal(LayerHost);
    }

    private void CloseLayersClick(object sender, RoutedEventArgs e) => CloseLayers();
    private void CloseLayers()
    {
        LayerHost.Content = null;
        ShowEditor(null);
        ShowLayerTab(false);
        RefreshStory();
        Reveal(StoryScroll);
    }

    private void ApplyWaves(int[] levels) => Apply(Options with {
        Direct=levels[0], Reflected=levels[1], CrossSea=levels[2], Chop=levels[3] });

    private void SetMix(int index)
    {
        ApplyWaves(WavePresets[index]);
        ShowEditor("waves");
        mixes[index].Focus();
    }

    private void AddSlider(string name, int min, int max, int start, Func<int,string> format, Action<int> set, Panel? host = null)
    {
        var group=new StackPanel();
        var top=new DockPanel();
        var value=Label(format(start),14,Rust);
        value.FontWeight = FontWeights.SemiBold;
        DockPanel.SetDock(value,Dock.Right);
        top.Children.Add(value);
        top.Children.Add(Label(name,14));
        group.Children.Add(top);
        var slider = new Slider { Minimum=min,Maximum=max,TickFrequency=1,SmallChange=1,LargeChange=1,Value=start };
        AutomationProperties.SetName(slider,name);
        AutomationProperties.SetItemStatus(slider,value.Text);
        slider.ValueChanged += (_,_) =>
        {
            int n=(int)Math.Round(slider.Value);
            value.Text=format(n);
            AutomationProperties.SetItemStatus(slider,value.Text);
            set(n);
        };
        group.Children.Add(slider);
        group.Margin = new Thickness(0,5,0,8);
        (host ?? Editor).Children.Add(group);
    }
}
