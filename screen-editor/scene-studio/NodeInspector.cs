using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using DockPosition = System.Windows.Controls.Dock;

namespace JungleScreen.Scenes;

internal sealed partial class NodeWindow
{
    private readonly ComboBox op = new(), a = new(), b = new(), destination = new(), property = new();
    private readonly TextBox low = new(), high = new();
    private readonly TextBlock heading = new() { FontSize=18, FontWeight=FontWeights.SemiBold };
    private readonly TextBlock help = new() { TextWrapping=TextWrapping.Wrap, FontSize=13 };
    private readonly TextBlock preview = new() { TextWrapping=TextWrapping.Wrap, FontWeight=FontWeights.SemiBold };
    private readonly ScrollViewer fields = new() { VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
    private readonly Dictionary<Control,TextBlock> labels = new();
    private readonly Dictionary<string,string> objects = new() { [""]="Только в другие узлы", ["world"]="Среда" };

    private sealed record Choice(string Key,string Value)
    {
        public override string ToString() => Value;
    }

    private static void Choices(ComboBox box, IEnumerable<Choice> values)
    {
        box.SelectedValuePath="Key";
        box.DisplayMemberPath="Value";
        box.ItemsSource=values.ToArray();
    }

    private void BuildInspector(DockPanel root)
    {
        var side=new DockPanel { Width=306, Background=Paint("Surface") };
        Dock(root,side,DockPosition.Right);
        heading.Margin=new Thickness(16,14,16,6);
        heading.TextTrimming=TextTrimming.CharacterEllipsis;
        Dock(side,heading,DockPosition.Top);
        var actions=new DockPanel { Margin=new Thickness(12,10,14,12) };
        Dock(side,actions,DockPosition.Bottom);
        remove.Foreground=Brushes.LightSalmon;
        Dock(actions,remove,DockPosition.Right);
        apply.SetResourceReference(StyleProperty,"SolidButton");
        apply.Foreground=Paint("Accent");
        actions.Children.Add(apply);
        preview.Foreground=Paint("Accent");
        preview.Margin=new Thickness(16,8,16,0);
        AutomationProperties.SetAutomationId(preview,"Result");
        Dock(side,preview,DockPosition.Bottom);
        var panel=new StackPanel { Margin=new Thickness(16,0,16,4) };
        fields.Content=panel;
        side.Children.Add(fields);

        StackPanel Field(string title,Control control,string id)
        {
            var group=new StackPanel { Margin=new Thickness(0,8,0,0) };
            var label=new TextBlock { Text=title, Foreground=Paint("Secondary"), Margin=new Thickness(0,0,0,4), FontSize=13 };
            Identify(control,id,title);
            labels[control]=label;
            group.Children.Add(label);
            group.Children.Add(control);
            return group;
        }
        panel.Children.Add(Field("Операция",op,"Operation"));
        panel.Children.Add(Field("Вход A",a,"InputA"));
        panel.Children.Add(Field("Вход B",b,"InputB"));
        var parameters=new UniformGrid { Rows=1 };
        var first=Field("Минимум",low,"Low");
        first.Margin=new Thickness(0,8,6,0);
        parameters.Children.Add(first);
        parameters.Children.Add(Field("Максимум",high,"High"));
        panel.Children.Add(parameters);
        help.Margin=new Thickness(0,8,0,6); help.Foreground=Paint("Secondary");
        panel.Children.Add(help);
        panel.Children.Add(new Separator { Background=Paint("Outline"), Margin=new Thickness(0,6,0,0) });
        panel.Children.Add(Field("Выход · объект",destination,"Destination"));
        panel.Children.Add(Field("Свойство",property,"Property"));

        foreach (var part in scene.Objects)
            objects[part.Id]=scene.Objects.Count(p=>p.Name==part.Name)>1 || part.Name==objects[""] || part.Name=="Среда"
                ? $"{part.Id} · {part.Name}" : part.Name;
        Choices(destination,objects.Select(p=>new Choice(p.Key,p.Value)));
        Choices(op,Patch.Operations.Select(p=>new Choice(p.Key,p.Value)));
        destination.SelectionChanged+=(_,_)=>
        {
            bool wasLoading=loading;
            loading=true;
            Properties();
            loading=wasLoading;
        };
        op.SelectionChanged+=(_,_)=>Hint();
        foreach (var box in new[] { op,a,b,destination,property })
            box.SelectionChanged+=(_,_)=> { box.ToolTip=box.SelectedItem?.ToString(); Edited(); };
        foreach (var field in new[] { low, high })
            field.TextChanged+=(_,_)=>Edited();
    }

    private void Properties()
    {
        var key=destination.SelectedValue as string ?? "";
        var previous=property.SelectedValue as string;
        var options=key=="world" ? World.Ranges : Catalog.Properties;
        Choices(property,options.OrderByDescending(p=>key=="world" && scene.Landscape!="none" && Scenery.Primary(p.Key))
            .Select(p=>new Choice(p.Key,key=="world" ? Scenery.Title(scene.Landscape,p.Key) : p.Value.Title)));
        property.SelectedValue=previous!=null && options.ContainsKey(previous) ? previous : options.Keys.First();
        ShowField(property,key!="");
    }

    private void ShowField(Control field,bool visible,string? name=null)
    {
        ((FrameworkElement)field.Parent).Visibility=visible ? Visibility.Visible : Visibility.Collapsed;
        field.IsEnabled=visible;
        if (name==null) return;
        labels[field].Text=name;
        AutomationProperties.SetName(field,name);
    }

    private void Hint()
    {
        string key=op.SelectedValue as string ?? "";
        var (left,right,tip)=key switch
        {
            "map"=>("Минимум","Максимум","В этом диапазоне A превращается в число от 0 до 1."),
            "scale"=>("При A = 0","При A = 1","Задайте начало и конец шкалы. Для обратного эффекта поменяйте их местами."),
            "wave"=>("Период, с","Фаза, доли","Для плавной волны от 0 до 1 выберите «Время» на входе A."),
            "smooth"=>("Сглаживание, с","","Чем больше время, тем плавнее отклик. В тесте показан итог без задержки."),
            "switch"=>("Порог","На выходе","Ниже порога результат равен нулю. При A ≥ порога действует заданное значение."),
            "add"=>("","","A + B"), "mul"=>("","","A × B"),
            "max"=>("","","Большее из A и B."), "min"=>("","","Меньшее из A и B."),
            _=>("","","Результат равен 1 − A.")
        };
        ShowField(b,Patch.Binary(key));
        ShowField(low,left!="",left);
        ShowField(high,right!="",right);
        help.Text=tip;
    }

    private void LoadFields(PatchNode? node)
    {
        heading.Text=node==null ? "Новый узел" : "Узел · "+node.Id;
        heading.ToolTip=heading.Text;
        var sources=Patch.Sources.Select(id=>new Choice(id,SourceName(id)))
            .Concat(Nodes.Where(n=>n.Id!=selected).Select(n=>new Choice(n.Id,n.Id+" · "+Patch.Operations[n.Op]))).ToArray();
        Choices(a,sources); Choices(b,sources);
        op.SelectedValue=node?.Op ?? "map";
        a.SelectedValue=node?.A ?? "cpu.load";
        b.SelectedValue=node?.B is { Length:>0 } ? node.B : "one";
        var parts=node?.Target.Split('.');
        destination.SelectedValue=parts?[0] ?? "";
        if (parts?.Length==2) property.SelectedValue=parts[1];
        low.IsUndoEnabled=high.IsUndoEnabled=false;
        low.Text=(node?.Low ?? 0).ToString();
        high.Text=(node?.High ?? 100).ToString();
        low.IsUndoEnabled=high.IsUndoEnabled=true;
        Hint();
        fields.ScrollToTop();
    }

    private void NewNode(string? source)
    {
        if (!CanNavigate()) return;
        if (Nodes.Length>=64) { Status("Достигнут предел в 64 узла. Удалите ненужный узел.",true); return; }
        var current=selected;
        Select(null);
        previousSelection=current;
        if (source==null) { Edited(); op.Focus(); return; }
        loading=true;
        a.SelectedValue=source;
        bool sensor=Catalog.Signals.TryGetValue(source,out var signal);
        op.SelectedValue=sensor ? "map" : source=="time" ? "wave" : "scale";
        low.Text=source=="time" ? "4" : "0";
        high.Text=(signal?.DefaultHigh ?? (source=="time" ? 0 : 1)).ToString();
        loading=false;
        Edited();
        destination.Focus();
    }

    private void Edited()
    {
        if (loading) return;
        CancelLink();
        editing=true;
        UpdateActions();
        PreviewFields(WindowsSignals.Simulate(test.Value));
    }

    private InvalidDataException FieldError(Control field,string reason,bool focus)
    {
        if (focus)
        {
            FocusManager.SetFocusedElement(this,field);
            field.Focus();
            field.BringIntoView();
        }
        return new InvalidDataException(reason);
    }

    private PatchNode ReadFields(bool focusError=false)
    {
        double Parse(TextBox field,double fallback)
        {
            if (!field.IsEnabled) return fallback;
            if (double.TryParse(field.Text.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double value)
                && double.IsFinite(value) && Math.Abs(value)<=1e6) return value;
            throw FieldError(field,$"«{labels[field].Text}» — введите число от −1 000 000 до 1 000 000.",focusError);
        }
        string Pick(ComboBox field) => field.SelectedValue as string ??
            throw FieldError(field,"Выберите значение в поле «"+AutomationProperties.GetName(field)+"».",focusError);
        var old=Nodes.FirstOrDefault(n=>n.Id==selected);
        string id=selected ?? Enumerable.Range(1,65).Select(i=>"n"+i).First(k=>Nodes.All(n=>n.Id!=k));
        var key=Pick(op);
        double lo=Parse(low,old?.Low ?? 0), hi=Parse(high,old?.High ?? 1);
        if (key=="map" && lo>=hi) throw FieldError(low,"Минимум должен быть меньше максимума.",focusError);
        if (key is "smooth" or "wave" && lo<.01)
            throw FieldError(low,labels[low].Text+" — укажите не меньше 0,01 с.",focusError);
        var holder=Pick(destination);
        return new(id,key,Pick(a),b.IsEnabled ? Pick(b) : "",lo,hi,holder=="" ? "" : holder+"."+Pick(property));
    }

    private (PatchNode[] Nodes, Patch Patch) Trial(PatchNode entry,bool focusError=false)
    {
        if (entry.Target!="" && Nodes.FirstOrDefault(n=>n.Id!=entry.Id && n.Target==entry.Target) is { } owner)
            throw FieldError(property,$"Этот выход занят узлом «{owner.Id}». Выберите другое свойство.",focusError);
        bool cycleA=Upstream(entry.A).Contains(entry.Id);
        if (cycleA || entry.B!="" && Upstream(entry.B).Contains(entry.Id))
            throw FieldError(cycleA ? a : b,$"Цикл связи. Выберите для «{entry.Id}» вход, который от него не зависит.",focusError);
        PatchNode[] next=Nodes.Any(n=>n.Id==entry.Id)
            ? Nodes.Select(n=>n.Id==entry.Id ? entry : n).ToArray() : [.. Nodes,entry];
        return (next,new Patch(scene with { Nodes=next }));
    }

    private void PreviewFields(Dictionary<string,double?> sample)
    {
        try
        {
            var entry=Nodes.FirstOrDefault(n=>n.Id==selected);
            var active=patch;
            if (editing || entry==null)
            {
                entry=ReadFields();
                active=Trial(entry).Patch;
                active.Update(sample,time.Value,0);
                if (editing) Status("Пробный расчёт. Запишите узел или нажмите Esc для отмены.");
            }
            string second=entry.B=="" ? "" : $"   B  {Number(active.Read(entry.B))}";
            preview.Text=$"A  {Number(active.Read(entry.A))}{second}    →    {Number(active.Read(entry.Id))}";
        }
        catch (InvalidDataException ex)
        {
            preview.Text="Расчёт недоступен";
            Status(ex.Message,true);
        }
    }

    internal void Commit(bool delete)
    {
        try
        {
            if (delete)
            {
                if (selected==null || !CanNavigate()) return;
                if (Nodes.FirstOrDefault(n=>n.A==selected || n.B==selected) is { } child)
                    throw new InvalidDataException($"Сначала смените вход {(child.A==selected?"A":"B")} узла «{child.Id}».");
                var next=Nodes.Where(n=>n.Id!=selected).ToArray();
                Store(next,new Patch(scene with { Nodes=next }),next.FirstOrDefault()?.Id,"Узел удалён. Вернуть — Ctrl+Z.");
                return;
            }
            var entry=ReadFields(focusError:true);
            var (nodes,validated)=Trial(entry,focusError:true);
            Store(nodes,validated,entry.Id,$"Узел «{entry.Id}» записан в схему. Отменить — Ctrl+Z.");
        }
        catch (InvalidDataException ex) { Status(ex.Message,true,announceAgain:true); }
    }
}
