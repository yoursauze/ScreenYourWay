using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Automation;
using System.Windows.Shapes;

namespace JungleScreen.Scenes;

internal sealed class NodeWindow : Window
{
    private readonly Scene scene;
    private readonly Canvas board = new();
    private readonly ComboBox op = new(), a = new(), b = new(), target = new();
    private readonly TextBox low = new(), high = new();
    private readonly TextBlock help = new() { TextWrapping=TextWrapping.Wrap, Foreground=Brushes.LightSteelBlue };
    private readonly TextBlock message = new() { TextWrapping=TextWrapping.Wrap, Foreground=Brushes.SandyBrown };
    private readonly TextBlock heading = new() { FontSize=18, FontWeight=FontWeights.SemiBold };
    private readonly Slider test = new() { Minimum=0, Maximum=100, Value=50 };
    private readonly Slider time = new() { Minimum=0, Maximum=30 };
    private readonly Dictionary<string,TextBlock> readings = new();
    private readonly Button remove;
    private string? selected;
    private bool editing, loading;

    private void Finish()
    {
        if (editing) Commit(false);
        if (!editing) DialogResult=true;
    }
    private Patch patch;
    internal PatchNode[] Nodes => scene.Nodes;
    private static Brush Ink(string color) => (Brush)new BrushConverter().ConvertFromString(color)!;

    internal NodeWindow(Scene original)
    {
        scene = original.Snapshot();
        patch = new Patch(scene);
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("/ScreenEditor;component/Shell/Theme.xaml",UriKind.Relative) });
        Title="Узлы сцены";
        Width=Math.Min(1180,SystemParameters.WorkArea.Width);
        Height=Math.Min(760,SystemParameters.WorkArea.Height);
        MinWidth=800; MinHeight=520;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Background=Ink("#101217"); Foreground=Brushes.White;
        FontSize=14;
        var root=new DockPanel { Background=Background };
        Content=root;
        var toolbar=new DockPanel { Margin=new Thickness(18,12,18,12) };
        DockPanel.SetDock(toolbar,Dock.Top);
        root.Children.Add(toolbar);
        var save=Action("Готово",Finish);
        save.SetResourceReference(StyleProperty,"SolidButton");
        DockPanel.SetDock(save,Dock.Right);
        toolbar.Children.Add(save);
        var cancel=Action("Отмена",()=>DialogResult=false);
        cancel.IsCancel=true;
        DockPanel.SetDock(cancel,Dock.Right);
        toolbar.Children.Add(cancel);
        var zoom = new Slider { Minimum=.4, Maximum=1.5, Value=.85, TickFrequency=.05, IsSnapToTickEnabled=true,
            Width=128, Margin=new Thickness(10,0,24,0), VerticalAlignment=VerticalAlignment.Center };
        AutomationProperties.SetName(zoom,"Масштаб схемы");
        DockPanel.SetDock(zoom,Dock.Right);
        toolbar.Children.Add(zoom);
        var label=new TextBlock { VerticalAlignment=VerticalAlignment.Center, Foreground=Brushes.LightSteelBlue };
        DockPanel.SetDock(label,Dock.Right);
        toolbar.Children.Add(label);
        void Zoom()
        {
            board.LayoutTransform=new ScaleTransform(zoom.Value,zoom.Value);
            label.Text=$"Масштаб  {zoom.Value:P0}";
        }
        zoom.ValueChanged+=(_,_)=>Zoom();
        Zoom();
        toolbar.Children.Add(new TextBlock { Text="Узлы сцены",VerticalAlignment=VerticalAlignment.Center, FontSize=20,FontWeight=FontWeights.SemiBold });
        var panel=new StackPanel { Margin=new Thickness(16) };
        var side=new ScrollViewer { Width=318, Background=Ink("#1C1F27"), Content=panel, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        DockPanel.SetDock(side,Dock.Right);
        root.Children.Add(side);
        var bottom=new StackPanel { Margin=new Thickness(18,8,18,16) };
        DockPanel.SetDock(bottom,Dock.Bottom);
        root.Children.Add(bottom);
        bottom.Children.Add(new TextBlock { Text="Проверка входов · нагрузка 0–100 % и время 0–30 с", Foreground=Brushes.LightSteelBlue });
        AutomationProperties.SetName(test,"Тест датчиков");
        AutomationProperties.SetName(time,"Время");
        bottom.Children.Add(test); bottom.Children.Add(time);
        test.ValueChanged+=(_,_)=>Evaluate();
        time.ValueChanged+=(_,_)=>Evaluate();
        root.Children.Add(new ScrollViewer { Content=board,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto, VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
        panel.Children.Add(heading);
        panel.Children.Add(Action("+ Новый узел",()=>Navigate(null)));
        Field("Операция",op);
        Field("Вход A",a);
        Field("Вход B",b);
        Field("Параметр 1",low);
        Field("Параметр 2",high);
        panel.Children.Add(help);
        Field("Выход",target);
        panel.Children.Add(Action("Записать узел",()=>Commit(false)));
        remove=Action("Удалить",()=>Commit(true));
        panel.Children.Add(remove);
        panel.Children.Add(message);
        void Field(string text,Control control)
        {
            panel.Children.Add(new TextBlock { Text=text, Foreground=Brushes.LightSteelBlue, Margin=new Thickness(0,9,0,3) });
            AutomationProperties.SetName(control,text);
            panel.Children.Add(control);
        }
        Choices(op,Patch.Operations);
        var targets = new Dictionary<string,string> { [""]="Только в другие узлы" };
        foreach (var (key,r) in World.Ranges) targets["world."+key]="Среда · "+r.Title;
        foreach (var p in scene.Objects)
            foreach (var (key,r) in Catalog.Properties) targets[p.Id+"."+key]=p.Name+" · "+r.Title;
        Choices(target,targets);
        op.SelectionChanged+=(_,_)=>Hint();
        foreach (var box in new[] {a,b,target,op})
            box.SelectionChanged+=(_,_)=> { if (!loading) editing=true; };
        foreach (var field in new[] {low,high})
            field.TextChanged+=(_,_)=> { if (!loading) editing=true; };
        Select(null);
    }

    private static Button Action(string title,Action click)
    {
        var button=new Button { Content=title, Margin=new Thickness(0,5,0,0) };
        button.Click+=(_,_)=>click();
        return button;
    }

    private record Choice(string Key,string Value)
    {
        public override string ToString() => Value;
    }

    private static void Choices(ComboBox box, Dictionary<string,string> values)
    {
        box.SelectedValuePath="Key"; box.DisplayMemberPath="Value"; box.ItemsSource=values.Select(p=>new Choice(p.Key,p.Value)).ToList();
    }

    private void Hint()
    {
        string key=op.SelectedValue as string ?? "";
        b.IsEnabled=Patch.Binary(key);
        low.IsEnabled=key is "map" or "scale" or "switch" or "smooth" or "wave";
        high.IsEnabled=low.IsEnabled && key!="smooth";
        help.Text=key switch
        {
            "map"=>"Минимум и максимум входа. На выходе от 0 до 1.",
            "scale"=>"Значения на выходе при 0 и 1. Можно менять в обратную сторону.",
            "wave"=>"Период в секундах и сдвиг в долях цикла. Выберите вход «Время».",
            "smooth"=>"Постоянная времени в секундах. Сглаживание видно при воспроизведении.",
            "switch"=>"Порог и значение при достижении порога. Ниже порога — ноль.",
            _=>b.IsEnabled ? "Выберите два входа." : "Результат равен 1 − A."
        };
    }

    private void Navigate(PatchNode? node)
    {
        if (editing && MessageBox.Show(this,"Отменить незаписанные правки узла?",Title,
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        Select(node);
    }

    internal void Select(PatchNode? node)
    {
        loading=true;
        selected=node?.Id;
        remove.IsEnabled=node!=null;
        heading.Text=node==null ? "Новый узел" : "Узел · "+node.Id;
        message.Text="";
        var sources=Catalog.Signals.ToDictionary(x=>x.Key,x=>x.Value.Title);
        sources["time"]="Время"; sources["one"]="Единица";
        foreach (var n in Nodes.Where(n=>n.Id!=selected)) sources[n.Id]=n.Id+" · "+Patch.Operations[n.Op];
        Choices(a,sources); Choices(b,sources);
        op.SelectedValue=node?.Op ?? "map";
        a.SelectedValue=node?.A ?? "cpu.load";
        b.SelectedValue=node?.B is { Length:>0 } ? node.B : "one";
        target.SelectedValue=node?.Target ?? "";
        low.Text=(node?.Low ?? 0).ToString();
        high.Text=(node?.High ?? 100).ToString();
        Hint();
        editing=loading=false;
        Draw();
    }

    internal void Commit(bool delete)
    {
        try
        {
            var next=Nodes.ToList();
            var id=selected ?? Enumerable.Range(1,65).Select(i=>"n"+i).First(k=>Nodes.All(n=>n.Id!=k));
            if (delete) next.RemoveAll(n=>n.Id==id);
            else
            {
                static double Parse(TextBox field) => field.IsEnabled ? double.Parse(field.Text.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture) : 0;
                var entry=new PatchNode(id,(string)op.SelectedValue,(string)a.SelectedValue,b.IsEnabled?(string)b.SelectedValue:"",
                    Parse(low),Parse(high),(string)target.SelectedValue);
                if (selected==null) next.Add(entry);
                else next[next.FindIndex(n=>n.Id==id)]=entry;
            }
            var trial=scene with { Nodes=next.ToArray() };
            patch=new Patch(trial);
            scene.Nodes=trial.Nodes;
            Select(Nodes.FirstOrDefault(n=>n.Id==id));
        }
        catch (InvalidDataException ex) { message.Text=ex.Message; }
        catch (FormatException) { message.Text="Введите числа."; }
    }

    private void Evaluate()
    {
        patch.Update(WindowsSignals.Simulate(test.Value),time.Value,0);
        foreach (var (id,text) in readings)
            text.Text=patch.Read(id)?.ToString("0.###") ?? "нет входа";
    }

    private void Draw()
    {
        board.Children.Clear(); readings.Clear();
        var positions=new Dictionary<string,Point>();
        var rows=new Dictionary<int,int>();
        int Depth(string id)
        {
            if (positions.TryGetValue(id,out var existing)) return (int)((existing.X-20)/240);
            var n=Nodes.FirstOrDefault(x=>x.Id==id);
            int depth=n==null?0:1+Math.Max(Depth(n.A),n.B==""?0:Depth(n.B));
            int row=rows.GetValueOrDefault(depth);
            rows[depth]=row+1;
            positions[id]=new(20+240*depth,24+125*row);
            return depth;
        }
        foreach(var n in Nodes) Depth(n.Id);
        board.Width=Nodes.Length==0?410:rows.Keys.Max()*240+240;
        board.Height=Nodes.Length==0?200:rows.Values.Max()*125+48;
        if (Nodes.Length==0)
            board.Children.Add(new TextBlock { Text="Начните с датчика и задайте диапазон.\nЗатем выберите выход или добавьте второй узел.",Margin=new Thickness(24),Foreground=Brushes.LightSteelBlue });
        foreach (var n in Nodes)
        foreach (var source in new[]{n.A,n.B}.Where(s=>s!=""))
        {
            var p=positions[source]+new Vector(190,48);
            var q=positions[n.Id]+new Vector(0,source==n.A?36:68);
            var figure=new PathFigure { StartPoint=p };
            figure.Segments.Add(new BezierSegment(p+new Vector(38,0),q-new Vector(38,0),q,true));
            board.Children.Add(new System.Windows.Shapes.Path { Data=new PathGeometry([figure]),Stroke=Ink("#9083E2"),StrokeThickness=2 });
        }
        foreach (var (id,point) in positions)
        {
            var n=Nodes.FirstOrDefault(x=>x.Id==id);
            var title=n!=null ? Patch.Operations[n.Op] : Catalog.Signals.GetValueOrDefault(id)?.Title ?? (id=="time"?"Время":"Единица");
            var content=new StackPanel { Width=166 };
            content.Children.Add(new TextBlock { Text=title, TextTrimming=TextTrimming.CharacterEllipsis, FontSize=13 });
            var value=new TextBlock { FontSize=20, Foreground=n==null?Ink("#60E1C8"):Ink("#CDBDFF") };
            content.Children.Add(value); readings[id]=value;
            content.Children.Add(new TextBlock { Text=id+(n?.Target.Length>0?" → "+n.Target:""),FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis });
            var card=new Button { Width=190,Height=96,Content=content,Padding=new Thickness(8),
                Background=Ink(id==selected?"#514371":n==null?"#173B3D":"#252937"),ToolTip=n?.Target };
            AutomationProperties.SetName(card,id+" "+title);
            if (n!=null) card.Click+=(_,_)=>Navigate(n);
            else card.Click+=(_,_)=>a.SelectedValue=id;
            Canvas.SetLeft(card,point.X); Canvas.SetTop(card,point.Y);
            board.Children.Add(card);
            var connect=Action("+",()=>
            {
                if (editing) Commit(false);
                if (editing) return;
                Select(null);
                a.SelectedValue=id;
                op.SelectedValue=n==null ? "map" : "scale";
                high.Text=Catalog.Signals.TryGetValue(id,out var signal) ? signal.DefaultHigh.ToString() : "1";
                editing=true;
                target.Focus();
            });
            connect.Width=26; connect.Height=26; connect.Padding=new Thickness(0);
            connect.Background=Ink("#453C66"); connect.FontSize=16;
            connect.ToolTip="Создать узел со входом "+id;
            AutomationProperties.SetName(connect,(string)connect.ToolTip);
            Canvas.SetLeft(connect,point.X+177); Canvas.SetTop(connect,point.Y+30);
            board.Children.Add(connect);
        }
        Evaluate();
    }
}
