using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace JungleScreen.Scenes;

internal sealed class Library : Window
{
    internal sealed record Entry(string File,string Title,string Detail)
    {
        internal string Path => System.IO.Path.Combine(AppContext.BaseDirectory,File+".screenscene");
    }
    internal static readonly Entry[] Catalog =
    [
        new("Cadence","Синкопа","Поршни  ·  отскок  ·  свет"),
        new("Regatta","Лунная регата","Паруса  ·  волны  ·  плавучесть"),
        new("Balance","Балансир","Качение  ·  инерция  ·  удары"),
        new("Fjord","Полярная ночь","Сияние  ·  туман  ·  отражения"),
        new("Eclipse","На орбите","Атмосфера  ·  облака  ·  города"),
        new("Rain","После дождя","Капли  ·  свет  ·  преломление"),
        new("Tide","Маяк","Плавучесть  ·  ветер  ·  волны"),
        new("Orbit","Орбита","Простые связи с CPU и ОЗУ"),
        new("Pulse","Пульс","Узлы  ·  материал  ·  масштаб UV")
    ];

    internal Entry? Selected { get; private set; }

    internal Library()
    {
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("/ScreenEditor;component/Shell/Theme.xaml",UriKind.Relative) });
        Title="Библиотека сцен";
        Width=Math.Min(976,SystemParameters.WorkArea.Width);
        Height=Math.Min(840,SystemParameters.WorkArea.Height);
        MinWidth=380;
        MinHeight=330;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Foreground=Brushes.White;
        Background=new SolidColorBrush(Color.FromRgb(16,18,23));
        FontSize=14;
        var root=new DockPanel { Background=Background };
        Content=root;
        var close=new Button { IsCancel=true, Content="Отмена", Margin=new(0,0,6,0) };
        DockPanel.SetDock(close,Dock.Right);
        var heading=new DockPanel { Margin=new(26,22,18,16) };
        heading.Children.Add(close);
        heading.Children.Add(new TextBlock { Text=Title,FontWeight=FontWeights.SemiBold, FontSize=24 });
        DockPanel.SetDock(heading,Dock.Top);
        root.Children.Add(heading);
        var tiles=new WrapPanel { Margin=new(14,0,0,12) };
        root.Children.Add(new ScrollViewer { Content=tiles,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,PanningMode=PanningMode.VerticalOnly });
        foreach (var item in Catalog)
        {
            var column=new StackPanel();
            var preview=new Image { Width=280, Height=140, Stretch=Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(preview,BitmapScalingMode.HighQuality);
            using var stream=typeof(Library).Assembly.GetManifestResourceStream("Gallery."+item.File+".jpg");
            if (stream!=null)
            {
                var decoder=new JpegBitmapDecoder(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
                preview.Source=decoder.Frames[0];
            }
            column.Children.Add(preview);
            column.Children.Add(new TextBlock { Text=item.Title,FontWeight=FontWeights.SemiBold,FontSize=17,Margin=new(3,10,0,4) });
            column.Children.Add(new TextBlock { Text=item.Detail,Foreground=Brushes.LightSteelBlue,Margin=new(3,0,0,4) });
            var card=new Button { Content=column,Margin=new(5,6,5,6),Padding=new(9),
                Background=new SolidColorBrush(Color.FromRgb(31,35,44)),IsEnabled=File.Exists(item.Path) };
            AutomationProperties.SetName(card,item.Title+" · "+item.Detail);
            card.Click+=(_,_)=> { Selected=item; DialogResult=true; };
            tiles.Children.Add(card);
        }
    }
}

internal partial class StudioWindow
{
    private void LibraryClick(object sender,RoutedEventArgs e)
    {
        var dialog=new Library {Owner=this};
        if (dialog.ShowDialog()==true && dialog.Selected is {} entry) Open(entry.Path);
    }
}
