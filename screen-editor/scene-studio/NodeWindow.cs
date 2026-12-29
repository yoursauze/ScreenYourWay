using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using DockPosition = System.Windows.Controls.Dock;

namespace JungleScreen.Scenes;

internal sealed partial class NodeWindow : Window
{
    private readonly Scene scene;
    private Patch patch;
    internal PatchNode[] Nodes => scene.Nodes;
    private string? selected, previousSelection;
    private bool editing, loading;

    private sealed record Step(PatchNode[] Nodes, string? Selection);
    private readonly List<Step> undo = [], redo = [];
    private readonly Button back, forward, apply, remove;
    private readonly TextBlock route = new(), count = new(), message = new() { TextWrapping=TextWrapping.Wrap };
    private readonly Slider test = new() { Maximum=100, Value=50 }, time = new() { Maximum=30, TickFrequency=.1 };
    private readonly TextBlock level = new(), seconds = new();
    private readonly Slider zoom = new() { Minimum=.4, Maximum=1.5, Value=.85, TickFrequency=.05, Width=100 };
    private readonly TextBlock percent = new() { Width=56, TextAlignment=TextAlignment.Center };

    internal NodeWindow(Scene original) : this(original,null) { }

    internal NodeWindow(Scene original,PatchNode? initial)
    {
        scene = original.Snapshot();
        patch = new Patch(scene);
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("/ScreenEditor;component/Shell/Theme.xaml",UriKind.Relative) });
        Title="Узлы сцены";
        Width=Math.Min(1180,SystemParameters.WorkArea.Width);
        Height=Math.Min(760,SystemParameters.WorkArea.Height);
        MinWidth=800; MinHeight=520;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Background=Paint("Desk"); Foreground=Paint("Ink");
        FontFamily=new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize=14; UseLayoutRounding=true;
        var root=new DockPanel { Background=Background };
        Content=root;
        var top=new DockPanel { Margin=new Thickness(16,10,14,10) };
        Dock(root,top,DockPosition.Top);
        var save=Action("Готово",Finish,"Done","Применить всю схему в студии");
        save.Background=Paint("Accent"); save.Foreground=Paint("Desk");
        Dock(top,save,DockPosition.Right);
        var cancel=Action("Отмена",()=>DialogResult=false,"Cancel","Закрыть без изменений");
        cancel.IsCancel=true;
        Dock(top,cancel,DockPosition.Right);
        Identify(zoom,"Zoom","Масштаб схемы");
        zoom.Margin=new Thickness(0,0,14,0);
        Dock(top,zoom,DockPosition.Right);
        Dock(top,percent,DockPosition.Right);
        zoom.ValueChanged+=(_,_)=>Zoom();
        Zoom();
        Dock(top,new TextBlock { Text=Title, FontSize=19, FontWeight=FontWeights.SemiBold },DockPosition.Left);
        count.Foreground=Paint("Secondary"); count.Margin=new Thickness(8,0,14,0);
        Dock(top,count,DockPosition.Left);
        back=Action("↶",()=>History(false),"Undo","Отменить · Ctrl+Z");
        forward=Action("↷",()=>History(true),"Redo","Повторить · Ctrl+Y");
        foreach (var control in new[] { back,forward })
        {
            control.FontSize=20; control.Padding=new Thickness(5,0,5,0); control.Width=36;
            Dock(top,control,DockPosition.Left);
        }
        var add=Action("+ Новый узел",()=>NewNode(null),"New");
        add.Background=Paint("Raised"); add.HorizontalAlignment=HorizontalAlignment.Left;
        add.Margin=new Thickness(12,0,0,0);
        top.Children.Add(add);

        route.TextTrimming=TextTrimming.CharacterEllipsis;
        route.Foreground=Paint("Accent"); route.FontWeight=FontWeights.SemiBold;
        Identify(route,"Route","Путь сигнала");
        Dock(root,new Border { Background=Paint("Surface"), Padding=new Thickness(16,9,16,10),
            BorderBrush=Paint("Outline"), BorderThickness=new Thickness(0,1,0,1), Child=route },DockPosition.Top);
        apply=Action("Записать узел",()=>Commit(false),"Commit");
        remove=Action("Удалить",()=>Commit(true),"Remove");
        BuildInspector(root);
        var footer=new StackPanel { Margin=new Thickness(16,6,16,12) };
        Dock(root,footer,DockPosition.Bottom);
        message.FontSize=13; message.Margin=new Thickness(0,0,0,8);
        AutomationProperties.SetAutomationId(message,"Status");
        AutomationProperties.SetLiveSetting(message,AutomationLiveSetting.Polite);
        footer.Children.Add(message);
        var sliders=new UniformGrid { Columns=2 };
        footer.Children.Add(sliders);
        void Meter(Slider slider, TextBlock caption, string id, string name, Thickness margin)
        {
            var group=new StackPanel { Margin=margin };
            Identify(slider,id,name);
            caption.Foreground=Paint("Secondary");
            group.Children.Add(caption); group.Children.Add(slider);
            sliders.Children.Add(group);
            slider.ValueChanged+=(_,_)=>Evaluate();
        }
        Meter(test,level,"Test","Тест датчиков, %",new Thickness(0,0,12,0));
        Meter(time,seconds,"Time","Время, с",new Thickness(12,0,0,0));
        viewport.Content=board;
        root.Children.Add(viewport);
        ConfigureViewport();
        viewport.ScrollChanged+=(_,e)=>
        {
            if (link==null && e.OriginalSource==viewport && (e.ViewportWidthChange!=0 || e.ViewportHeightChange!=0 ||
                e.ExtentWidthChange!=0 || e.ExtentHeightChange!=0)) RevealSelection();
        };
        board.MouseLeftButtonDown+=(_,e)=> { if (e.OriginalSource==board) CancelLink(); };
        PreviewKeyDown+=KeyPressed;
        Deactivated+=(_,_)=>CancelLink();
        Select(initial ?? Nodes.FirstOrDefault(n=>n.Target!="") ?? Nodes.FirstOrDefault());
        Loaded+=(_,_)=>
        {
            if (selected!=null) cards[selected].Focus();
            else op.Focus();
        };
    }

    private Brush Paint(string resource) => (Brush)FindResource(resource);

    private static void Dock(DockPanel parent, FrameworkElement child, DockPosition edge)
    {
        if (edge is DockPosition.Left or DockPosition.Right && child is TextBlock or Slider)
            child.VerticalAlignment=VerticalAlignment.Center;
        DockPanel.SetDock(child,edge);
        parent.Children.Add(child);
    }

    private static void Identify(DependencyObject item,string id,string name)
    {
        AutomationProperties.SetAutomationId(item,id);
        AutomationProperties.SetName(item,name);
    }

    private static Button Action(string title,Action click,string id,string? hint=null)
    {
        var button=new Button { Content=title, ToolTip=hint };
        Identify(button,id,hint ?? title);
        button.Click+=(_,_)=>click();
        return button;
    }

    private void Zoom()
    {
        board.LayoutTransform=new ScaleTransform(zoom.Value,zoom.Value);
        percent.Text=$"{zoom.Value:P0}";
        RevealSelection();
    }

    private void Status(string text,bool error=false,bool announceAgain=false)
    {
        message.Foreground=error ? Brushes.LightSalmon : Paint("Secondary");
        if (message.Text==text && !announceAgain) return;
        message.Text=text;
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged) &&
            UIElementAutomationPeer.CreatePeerForElement(message) is { } peer)
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void Ready() => Status(Nodes.Length==0 ? "Выберите источник, операцию и выход справа." :
        "Тяните → к A или B либо нажмите их по очереди.  + добавит ветку.");

    private void Finish()
    {
        CancelLink();
        if (editing) Commit(false);
        if (!editing) DialogResult=true;
    }

    private bool ListOpen => op.IsDropDownOpen || a.IsDropDownOpen || b.IsDropDownOpen ||
        destination.IsDropDownOpen || property.IsDropDownOpen;

    private bool HandleEscape(bool repeat)
    {
        // A held key must never reach the dialog's IsCancel button after a discard.
        if (repeat) return true;
        if (ListOpen) return false;
        if (link!=null) CancelLink();
        else if (editing) Discard();
        else return false;
        return true;
    }

    private void KeyPressed(object sender,KeyEventArgs e)
    {
        if (e.Key==Key.Escape)
        {
            e.Handled=HandleEscape(e.IsRepeat);
            return;
        }
        if (ListOpen) return;
        if (Keyboard.Modifiers!=ModifierKeys.Control || e.Key is not (Key.Z or Key.Y)) return;
        if (Keyboard.FocusedElement is TextBox box && (e.Key==Key.Z ? box.CanUndo : box.CanRedo)) return;
        History(e.Key==Key.Y);
        e.Handled=true;
    }

    private void UpdateActions()
    {
        back.IsEnabled=editing || link!=null || undo.Count>0;
        forward.IsEnabled=!editing && link==null && redo.Count>0;
        remove.IsEnabled=selected!=null && !editing;
        apply.IsEnabled=editing || selected==null;
        count.Text=$"{Nodes.Length} / 64";
    }

    private void Discard()
    {
        Select(Nodes.FirstOrDefault(n=>n.Id==(selected ?? previousSelection)));
        Status("Правки полей отменены.");
    }

    private void History(bool repeat)
    {
        if (link!=null) { CancelLink(); return; }
        if (editing) { if (!repeat) Discard(); return; }
        var from=repeat ? redo : undo;
        if (from.Count==0) return;
        (repeat ? undo : redo).Add(new(Nodes,selected));
        var entry=from[^1];
        from.RemoveAt(from.Count-1);
        scene.Nodes=entry.Nodes;
        patch=new Patch(scene);
        Select(Nodes.FirstOrDefault(n=>n.Id==entry.Selection));
        Status(repeat ? "Изменение повторено." : "Изменение отменено.");
    }

    private void Store(PatchNode[] next,Patch validated,string? id,string feedback)
    {
        if (!Nodes.SequenceEqual(next))
        {
            undo.Add(new(Nodes,selected ?? previousSelection));
            if (undo.Count>40) undo.RemoveAt(0);
            redo.Clear();
            scene.Nodes=next;
            patch=validated;
        }
        Select(Nodes.FirstOrDefault(n=>n.Id==id));
        Status(feedback);
    }

    private bool CanNavigate()
    {
        if (!editing) return true;
        Status("Сначала запишите узел или отмените правки клавишей Esc.",true);
        return false;
    }

    internal void Select(PatchNode? node)
    {
        bool returnToFields=apply.IsKeyboardFocused || remove.IsKeyboardFocused;
        CancelLink();
        previousSelection=null;
        selected=node?.Id;
        loading=true;
        LoadFields(node);
        editing=loading=false;
        UpdateActions();
        Draw();
        Ready();
        Evaluate();
        if (returnToFields) op.Focus();
    }

    private static string Number(double? value) => value switch
    {
        null=>"нет данных",
        double n when n!=0 && Math.Abs(n)<.001=>n.ToString("G3"),
        double n=>n.ToString("0.###")
    };

    private void Evaluate()
    {
        level.Text=$"Тест датчиков   {test.Value:0} %";
        seconds.Text=$"Время   {time.Value:0.#} с";
        var sample=WindowsSignals.Simulate(test.Value);
        patch.Update(sample,time.Value,0);
        foreach (var (id,text) in readings)
        {
            string unit=Catalog.Signals.TryGetValue(id,out var signal) ? " "+signal.Unit : id=="time" ? " с" : "";
            text.Text=Number(patch.Read(id))+unit;
            AutomationProperties.SetItemStatus(cards[id],text.Text);
        }
        PreviewFields(sample);
    }
}
