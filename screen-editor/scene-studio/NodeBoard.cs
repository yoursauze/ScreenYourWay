using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Wire = System.Windows.Shapes.Path;

namespace JungleScreen.Scenes;

internal sealed partial class NodeWindow
{
    private const double CardWidth=190, CardHeight=120, Column=248, Row=144, PortY=47, SecondY=85;
    private readonly Canvas board = new() { Background=Brushes.Transparent, HorizontalAlignment=HorizontalAlignment.Left,
        VerticalAlignment=VerticalAlignment.Top };
    private readonly ScrollViewer viewport = new() { HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
    private readonly Dictionary<string,Button> cards = new(), outputs = new();
    private readonly Dictionary<string,TextBlock> readings = new();
    private readonly Dictionary<Button,(PatchNode Node,bool Second)> inputs = new();
    private readonly Brush firstInk = new SolidColorBrush(Color.FromRgb(105,220,199));
    private readonly Brush secondInk = new SolidColorBrush(Color.FromRgb(255,191,126));

    private void ConfigureViewport()
    {
        Identify(viewport,"Board","Схема связей. Shift и колесо мыши для прокрутки по горизонтали.");
        viewport.PreviewMouseWheel+=(_,e)=>
        {
            if (Keyboard.Modifiers!=ModifierKeys.Shift) return;
            viewport.ScrollToHorizontalOffset(viewport.HorizontalOffset-e.Delta);
            e.Handled=true;
        };
        // The shared scrollbar style assumes a vertical track even for horizontal scrolling.
        viewport.Resources[SystemColors.ControlBrushKey]=Background;
        viewport.ApplyTemplate();
        if (viewport.Template.FindName("PART_HorizontalScrollBar",viewport) is not ScrollBar bar) return;
        bar.Width=double.NaN;
        bar.ApplyTemplate();
        if (bar.Track is not { } track) return;
        track.IsDirectionReversed=false;
        track.Thumb.MinHeight=0;
        track.Thumb.Margin=new Thickness(0,3,0,3);
        track.DecreaseRepeatButton.Command=ScrollBar.PageLeftCommand;
        track.IncreaseRepeatButton.Command=ScrollBar.PageRightCommand;
    }

    private static string SourceName(string id) =>
        Catalog.Signals.GetValueOrDefault(id)?.Title ?? (id=="time" ? "Время" : id=="one" ? "Единица" : id);

    private (string Object,string Property) TargetName(string target)
    {
        var parts=target.Split('.');
        return (objects[parts[0]],parts[0]=="world" ? Scenery.Title(scene.Landscape,parts[1]) : Catalog.Properties[parts[1]].Title);
    }

    private HashSet<string> Upstream(string id)
    {
        var seen=new HashSet<string>();
        Visit(id);
        return seen;
        void Visit(string input)
        {
            if (!seen.Add(input) || Nodes.FirstOrDefault(n=>n.Id==input) is not { } node) return;
            Visit(node.A);
            if (node.B!="") Visit(node.B);
        }
    }

    private string Route()
    {
        if (Nodes.FirstOrDefault(n=>n.Id==selected) is not { } node)
            return "Источник   →   Операция   →   Свойство объекта или вход другого узла";
        var parts=new List<string>();
        if (node.Target!="")
        {
            var (owner,name)=TargetName(node.Target);
            parts.Add(owner+" · "+name);
        }
        else
        {
            var receivers=Nodes.Where(n=>n.A==node.Id || n.B==node.Id).Select(n=>n.Id).ToArray();
            parts.Add(receivers.Length>0 ? string.Join(", ",receivers) : "нет получателя");
        }
        while (true)
        {
            parts.Add(node.Id);
            if (node.B!="")
            {
                parts.Add($"A  {SourceName(node.A)}   /   B  {SourceName(node.B)}");
                break;
            }
            if (Nodes.FirstOrDefault(n=>n.Id==node.A) is not { } parent)
            {
                parts.Add(SourceName(node.A));
                break;
            }
            node=parent;
        }
        parts.Reverse();
        return string.Join("   →   ",parts);
    }

    private void Draw()
    {
        bool hadFocus=board.IsKeyboardFocusWithin;
        board.Children.Clear(); readings.Clear(); cards.Clear(); inputs.Clear(); outputs.Clear();
        route.ToolTip=route.Text=Route();
        AutomationProperties.SetName(route,route.Text);
        if (Nodes.Length==0)
        {
            board.Width=390; board.Height=170;
            board.Children.Add(new TextBlock { Margin=new Thickness(24), Foreground=Paint("Secondary"), FontSize=16,
                Text="Пока нет связей\n\nНачните с загрузки CPU.\nЗадайте диапазон от 0 до 100\nи выберите, чем управлять." });
            return;
        }
        var nodes=Nodes.ToDictionary(n=>n.Id);
        var columns=new Dictionary<string,int>();
        var rowIndex=new Dictionary<string,int>();
        var rows=new Dictionary<int,int>();
        int Place(string id)
        {
            if (columns.TryGetValue(id,out int index)) return index;
            int column=nodes.TryGetValue(id,out var n) ? 1+Math.Max(Place(n.A),n.B=="" ? 0 : Place(n.B)) : 0;
            int row=rows.GetValueOrDefault(column);
            rows[column]=row+1;
            rowIndex[id]=row;
            return columns[id]=column;
        }
        foreach (var n in Nodes) Place(n.Id);

        // Long wires cross the gap above the higher card. Reuse a lane only
        // after its last horizontal segment ends, irrespective of port colour.
        const double spacing=9;
        var ends=Enumerable.Range(0,rows.Values.Max()).Select(_=>new List<int>()).ToArray();
        var lanes=new Dictionary<(string Id,bool Second),int>();
        var bypasses=from node in Nodes
                     from second in new[] { false,true }
                     let source=second ? node.B : node.A
                     where source!="" && columns[node.Id]>columns[source]+1
                     orderby columns[source],columns[node.Id]
                     select (node.Id,second,source);
        foreach (var (id,second,source) in bypasses)
        {
            var gap=ends[Math.Min(rowIndex[source],rowIndex[id])];
            int lane=gap.FindIndex(end=>end<=columns[source]+1);
            if (lane<0) { lane=gap.Count; gap.Add(columns[id]); }
            else gap[lane]=columns[id];
            lanes[(id,second)]=lane;
        }
        var top=new double[ends.Length];
        for (int i=0;i<top.Length;i++)
            top[i]=(i==0 ? 20 : top[i-1]+Row)+Math.Max(0,ends[i].Count-1)*spacing;
        var positions=rowIndex.ToDictionary(p=>p.Key,p=>new Point(24+Column*columns[p.Key],top[p.Value]));
        board.Width=48+Column*rows.Keys.Max()+CardWidth;
        board.Height=top[^1]+CardHeight+20;
        var path=selected!=null ? Upstream(selected) : [];
        foreach (var n in Nodes)
        {
            Connect(n.A,false);
            if (n.B!="") Connect(n.B,true);
            void Connect(string source,bool second)
            {
                bool active=path.Contains(n.Id) || source==selected;
                var start=positions[source]+new Vector(CardWidth,PortY);
                var end=positions[n.Id]+new Vector(0,second ? SecondY : PortY);
                double? bypass=lanes.TryGetValue((n.Id,second),out int lane)
                    ? Math.Min(positions[source].Y,positions[n.Id].Y)-12-lane*spacing : null;
                var line=new Wire { Stroke=second ? secondInk : firstInk, Opacity=active ? 1 : .53,
                    StrokeThickness=active ? 3 : 2, IsHitTestVisible=false,
                    Data=Curve(start,end,bypass) };
                AutomationProperties.SetAutomationId(line,$"Wire.{n.Id}.{(second?"B":"A")}");
                board.Children.Add(line);
            }
        }
        foreach (var (id,point) in positions)
            AddCard(id,nodes.GetValueOrDefault(id),point,path.Contains(id));
        if (hadFocus && selected!=null) cards[selected].Focus();
        RevealSelection();
    }

    private static PathGeometry Curve(Point start,Point end,double? bypass=null)
    {
        var figure=new PathFigure { StartPoint=start };
        if (bypass is double lane)
        {
            // Route past intermediate columns in the gap above the higher card.
            figure.Segments.Add(new BezierSegment(start+new Vector(38,0),new(start.X+22,lane),new(start.X+52,lane),true));
            figure.Segments.Add(new LineSegment(new(end.X-52,lane),true));
            figure.Segments.Add(new BezierSegment(new(end.X-22,lane),end-new Vector(38,0),end,true));
        }
        else figure.Segments.Add(new BezierSegment(start+new Vector(36,0),end-new Vector(36,0),end,true));
        return new PathGeometry([figure]);
    }

    private void Put(FrameworkElement element,Point point,double dx=0,double dy=0)
    {
        Canvas.SetLeft(element,point.X+dx); Canvas.SetTop(element,point.Y+dy);
        board.Children.Add(element);
    }

    private void AddCard(string id,PatchNode? node,Point point,bool onPath)
    {
        bool chosen=id==selected;
        var content=new StackPanel { Width=CardWidth-48 };
        TextBlock Line(string text,double size,Brush ink)
        {
            var line=new TextBlock { Text=text, Foreground=ink, FontSize=size, TextTrimming=TextTrimming.CharacterEllipsis };
            content.Children.Add(line);
            return line;
        }
        string title=SourceName(id);
        var ink=Paint("Ink");
        var secondary=Paint("Secondary");
        string description;
        if (node==null)
        {
            Line(title,16,ink);
            readings[id]=Line("",22,firstInk);
            Line(id,14,secondary).Margin=new Thickness(0,8,0,0);
            description=title+" · выбрать источник связи";
        }
        else
        {
            var row=new DockPanel();
            var value=new TextBlock { Foreground=Paint("Accent"), FontSize=18, MaxWidth=90,
                TextTrimming=TextTrimming.CharacterEllipsis };
            readings[id]=value;
            DockPanel.SetDock(value,System.Windows.Controls.Dock.Right);
            row.Children.Add(value);
            row.Children.Add(new TextBlock { Text=id, FontSize=16, VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(0,0,4,0), TextTrimming=TextTrimming.CharacterEllipsis });
            content.Children.Add(row);
            string operation=node.Op switch
            {
                "scale"=>$"Шкала {Number(node.Low)} → {Number(node.High)}",
                "map"=>$"{Number(node.Low)}…{Number(node.High)} → 0…1",
                "smooth"=>$"Сглаживание · {Number(node.Low)} с",
                "wave"=>$"Волна · {Number(node.Low)} с",
                "switch"=>$"Порог {Number(node.Low)}",
                _=>Patch.Operations[node.Op]
            };
            Line(operation,14,ink).Margin=new Thickness(0,3,0,7);
            string first,last;
            if (node.Target!="") (first,last)=TargetName(node.Target);
            else
            {
                var users=Nodes.Where(x=>x.A==id || x.B==id).Select(x=>x.Id).ToList();
                first=users.Count==0 ? "Нет получателя" : "Дальше";
                last=users.Count switch { 0=>"Выберите выход", 1=>users[0], _=>$"{users[0]} и ещё {users.Count-1}" };
            }
            Line(first,14,node.Target=="" ? secondary : firstInk).Margin=new Thickness(0,0,15,0);
            Line(last,14,ink).Margin=new Thickness(0,0,15,0);
            string args="A ← "+SourceName(node.A)+(node.B=="" ? "" : "   B ← "+SourceName(node.B));
            description=$"{id} · {Patch.Operations[node.Op]}\n{args}\n{first} · {last}";
        }
        var card=Action("",()=>
        {
            if (node==null) ToggleLink(id);
            else if (CanNavigate()) Select(node);
        },"Card."+id,description);
        card.Content=content; card.Padding=new Thickness(0);
        card.Width=CardWidth; card.Height=CardHeight;
        card.Background=chosen ? new SolidColorBrush(Color.FromRgb(54,47,80)) : Paint(node==null ? "Surface" : "Raised");
        card.BorderThickness=new Thickness(chosen ? 2 : 1);
        card.BorderBrush=chosen ? Paint("Accent") : onPath ? firstInk : Paint("Outline");
        Put(card,point);
        cards[id]=card;

        if (node!=null)
        {
            Inlet(node,false);
            if (node.B!="") Inlet(node,true);
        }
        void Inlet(PatchNode entry,bool second)
        {
            string port=second ? "B" : "A";
            var input=Port(port,()=>Receive(entry,second),$"Input.{id}.{port}",
                $"Вход {port} узла {id} · {SourceName(second ? entry.B : entry.A)}. Нажмите для выбора источника.",
                second ? secondInk : firstInk);
            inputs.Add(input,(entry,second));
            Put(input,point,-16,(second ? SecondY : PortY)-16);
        }
        var output=Port("→",()=>ToggleLink(id),"Output."+id,"Выход "+title+" · соединить с A или B",Paint("Accent"));
        outputs[id]=output;
        Put(output,point,CardWidth-16,PortY-16);
        EnableDrag(output,id);
        var add=Port("+",()=>NewNode(id),"Branch."+id,"Создать узел со входом "+title,Paint("Outline"));
        add.Foreground=ink;
        Put(add,point,CardWidth-37,CardHeight-37);
    }

    private Button Port(string text,Action click,string id,string hint,Brush color)
    {
        var button=Action(text,click,id,hint);
        button.Width=button.Height=32;
        button.FontSize=16; button.Padding=new Thickness(0);
        button.Foreground=Paint("Desk"); button.Background=color;
        return button;
    }

    private void RevealSelection()
    {
        if (selected==null || !cards.TryGetValue(selected,out var card) || viewport.ViewportWidth<=0) return;
        double scale=zoom.Value;
        double x=(Canvas.GetLeft(card)-22)*scale, y=(Canvas.GetTop(card)-8)*scale;
        double right=x+(CardWidth+44)*scale, bottom=y+(CardHeight+16)*scale;
        if (x<viewport.HorizontalOffset) viewport.ScrollToHorizontalOffset(x);
        else if (right>viewport.HorizontalOffset+viewport.ViewportWidth) viewport.ScrollToHorizontalOffset(right-viewport.ViewportWidth);
        if (y<viewport.VerticalOffset) viewport.ScrollToVerticalOffset(y);
        else if (bottom>viewport.VerticalOffset+viewport.ViewportHeight) viewport.ScrollToVerticalOffset(bottom-viewport.ViewportHeight);
    }

    private string? link;
    private HashSet<string> wouldCycle = [];
    private bool dragging;
    private readonly Wire guide = new() { Stroke=Brushes.White, StrokeThickness=2, StrokeDashArray=[4,3], IsHitTestVisible=false };

    private void CancelLink()
    {
        if (link==null) return;
        var port=outputs[link];
        link=null;
        dragging=false;
        if (port.IsMouseCaptured) port.ReleaseMouseCapture();
        port.Background=Paint("Accent");
        board.Children.Remove(guide);
        foreach (var input in inputs.Keys)
        {
            input.BorderThickness=new Thickness(0);
            input.ToolTip=AutomationProperties.GetName(input);
            AutomationProperties.SetHelpText(input,"");
        }
        UpdateActions();
        Ready();
    }

    private void ToggleLink(string id)
    {
        if (!CanNavigate()) return;
        bool cancel=id==link;
        CancelLink();
        if (cancel) return;
        link=id;
        wouldCycle=Upstream(id);
        UpdateActions();
        outputs[id].Background=Brushes.White;
        foreach (var (input,port) in inputs)
        {
            bool cycle=wouldCycle.Contains(port.Node.Id);
            string hint=cycle ? "Эта связь создаст цикл." : $"Подключить выход «{SourceName(id)}» вместо текущего источника";
            input.ToolTip=hint;
            AutomationProperties.SetHelpText(input,hint);
            input.BorderBrush=cycle ? Brushes.Tomato : Brushes.White;
            input.BorderThickness=new Thickness(2);
        }
        Status($"Выход «{SourceName(id)}» выбран. Нажмите A или B для замены входа. Esc — отменить.");
    }

    private Button? InletAt(Point point)
    {
        var visible=new Rect(0,0,viewport.ViewportWidth,viewport.ViewportHeight);
        if (!visible.Contains(board.TranslatePoint(point,viewport))) return null;
        // The output button holds capture. Test in canvas coordinates, including a small snap margin.
        foreach (var input in inputs.Keys)
        {
            var area=new Rect(Canvas.GetLeft(input),Canvas.GetTop(input),input.Width,input.Height);
            area.Inflate(2,2);
            if (area.Contains(point)) return input;
        }
        return null;
    }

    private void Receive(PatchNode node,bool second)
    {
        if (link==null)
        {
            if (node.Id!=selected && CanNavigate()) Select(node);
            if (node.Id==selected) (second ? b : a).Focus();
            return;
        }
        var source=link;
        CancelLink();
        if (source==(second ? node.B : node.A)) { Status("Этот вход уже подключён к выбранному выходу."); return; }
        var entry=second ? node with { B=source } : node with { A=source };
        try
        {
            var (next,validated)=Trial(entry);
            Store(next,validated,node.Id,$"{SourceName(source)} → {node.Id} · вход {(second?"B":"A")}. Отменить — Ctrl+Z.");
        }
        catch (InvalidDataException ex) { Status(ex.Message,true); }
    }

    private void EnableDrag(Button output,string id)
    {
        Point start=default;
        output.PreviewMouseLeftButtonDown+=(_,e)=>start=e.GetPosition(viewport);
        output.PreviewMouseMove+=(_,e)=>
        {
            if (!output.IsMouseCaptured || e.LeftButton!=MouseButtonState.Pressed || editing) return;
            if (!dragging)
            {
                var delta=e.GetPosition(viewport)-start;
                if (Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance) return;
                if (link!=id) ToggleLink(id);
                dragging=true;
                board.Children.Add(guide);
            }
            var point=e.GetPosition(board);
            var input=InletAt(point);
            if (input!=null)
            {
                var (node,second)=inputs[input];
                point=input.TranslatePoint(new Point(16,16),board);
                if (wouldCycle.Contains(node.Id)) Status($"Вход узла «{node.Id}» создаст цикл. Выберите другой вход.",true);
                else Status($"Заменить вход {(second?"B":"A")} узла «{node.Id}» сигналом «{SourceName(id)}»");
            }
            else Status("Отпустите на A или B. Вне входа связь отменится.");
            guide.Data=Curve(output.TranslatePoint(new Point(16,16),board),point);
        };
        output.PreviewMouseLeftButtonUp+=(_,e)=>
        {
            if (!dragging) return;
            e.Handled=true;
            var input=InletAt(e.GetPosition(board));
            if (input==null) CancelLink();
            else
            {
                var (node,second)=inputs[input];
                Receive(node,second);
            }
        };
        output.LostMouseCapture+=(_,_)=> { if (dragging) CancelLink(); };
    }
}
