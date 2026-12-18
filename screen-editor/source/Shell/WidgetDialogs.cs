using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;

namespace JungleScreen;

internal partial class AtlasWindow
{
    private void WidgetListClick(object sender, RoutedEventArgs e) => ShowWidgetList();

    private void ShowWidgetList()
    {
        var source = shown;
        OpenPopup("Виджеты на экране", 455);
        PopupBody.Children.Add(Paragraph("Сверху — передний план. Выберите виджет для настройки."));
        var visible = VisibleWidgets;
        for (int i = visible.Length - 1; i >= 0; i--)
        {
            var widget = visible[i];
            bool temporary = !source.Widgets.Contains(widget);
            var row = new DockPanel();
            var position = Label(temporary ? "Триггер" : $"X {widget.X}    Y {widget.Y}", 13, Muted);
            DockPanel.SetDock(position, Dock.Right);
            row.Children.Add(position);
            var title = $"{i + 1}   {WidgetName(widget.Kind)}";
            if (widget.Kind == "text") title += " · " + (widget.Text ?? widget.Signal);
            var name = Label(title);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            row.Children.Add(name);
            var button = MakeButton(title, () =>
            {
                ClosePopup();
                if (source != Current || !ReferenceEquals(visible, VisibleWidgets))
                {
                    RefreshDocument();
                    Feedback("Список изменился. Выберите виджет ещё раз.");
                    return;
                }
                if (temporary) OpenTriggers();
                else SelectWidget(widget.Id);
            }, row);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Margin = new Thickness(0, 2, 0, 2);
            button.MinHeight = 38;
            button.Background = widget.Id == selectedId ? Paint("#433D57") : Sand;
            PopupBody.Children.Add(button);
        }
    }

    private string? inspectedId;
    private WidgetContext? inspectedContext;
    private Action<StudioWidget>? refreshInspector;
    private TextBox? primaryInput;

    private void EditWidget()
    {
        if (primaryInput == null) return;
        primaryInput.Focus();
        primaryInput.SelectAll();
        primaryInput.BringIntoView();
    }

    private static System.Windows.Shapes.Path Symbol(string data, Brush? color = null) =>
        new() { Data=Geometry.Parse(data), Stroke=color ?? Ink, StrokeThickness=1.5, StrokeLineJoin=PenLineJoin.Round,
            StrokeStartLineCap=PenLineCap.Round, StrokeEndLineCap=PenLineCap.Round, Width=22, Height=22 };

    private static string WidgetIcon(string kind) => kind switch
    {
        "music" => "M8,16 V5 L19,3 V14 M8,8 L19,6 M8,16 A3,2.4 0 1 1 7.99,16 M19,14 A3,2.4 0 1 1 18.99,14",
        "cpu" => "M5,5 H17 V17 H5 Z M8,2 V5 M14,2 V5 M8,17 V20 M14,17 V20 M2,8 H5 M2,14 H5 M17,8 H20 M17,14 H20",
        "weather" => "M6,17 C1,17 1,9 6,9 C6,2 16,2 17,10 C22,10 22,17 17,17 Z",
        "clock" => "M11,2 A9,9 0 1 1 10.99,2 M11,6 V11 L15,13",
        "text" => "M4,7 V4 H18 V7 M11,4 V18 M8,18 H14",
        _ => "M2,12 H5 L8,4 12,18 15,8 17,12 H20"
    };

    private void Inspect(StudioWidget? item)
    {
        if (TriggersOpen)
        {
            if (item == null) return;
            ShowGallery(true);
        }
        ScenePanel.Visibility = item == null ? Visibility.Visible : Visibility.Collapsed;
        PropertyScroll.Visibility = item == null ? Visibility.Collapsed : Visibility.Visible;
        if (item != null && item.Id == inspectedId && refreshInspector != null)
        {
            if (inspectedContext != shown)
            {
                inspectedContext = shown;
                refreshInspector(item);
            }
            return;
        }
        inspectedContext = shown;
        inspectedId = item?.Id;
        primaryInput = null;
        refreshInspector = null;
        PropertyFields.Children.Clear();
        if (item == null) return;
        if (LayerHost.Content != null || editorKey != null || ScenarioOpen) CloseLayers();
        PropertyScroll.ScrollToTop();
        WidgetForm(item);
        Reveal(PropertyFields);
    }

    private void WidgetForm(StudioWidget item)
    {
        bool syncing = true;
        bool dragging = false;
        WidgetContext? lastDragEdit = null;
        void Add(UIElement view) => PropertyFields.Children.Add(view);
        void Rule() => Add(new Border { Background=Paint("#3D4049"), Height=1, Margin=new Thickness(0,16,0,15) });
        void Set(Func<StudioWidget, StudioWidget> edit)
        {
            if (syncing || paused || inspectedId != item.Id) return;
            if (shown != Current) { RefreshDocument(); return; }
            if (Selection is not { } current) return;
            var next = edit(current);
            if (next != current && StoreWidget(shown, next, false, dragging && lastDragEdit == shown) && dragging)
                lastDragEdit = shown;
        }
        var header = new DockPanel { Margin=new Thickness(0,2,0,17) };
        var close = MakeButton("Снять выделение",()=>SelectWidget(null),Symbol("M4,4 L18,18 M18,4 L4,18",Muted));
        close.Width=32;
        close.Padding=new Thickness(2);
        close.ToolTip="Снять выделение · Esc";
        DockPanel.SetDock(close,Dock.Right);
        header.Children.Add(close);
        header.Children.Add(Symbol(WidgetIcon(item.Kind)));
        var title = Label(WidgetName(item.Kind),19);
        title.Margin=new Thickness(10,0,0,0);
        title.FontWeight=FontWeights.SemiBold;
        header.Children.Add(title);
        Add(header);

        var sizes = new UniformGrid { Rows=1, Columns=2, Margin=new Thickness(-3,0,-3,10) };
        var min=StudioCatalog.Minimum(item.Kind);
        var standard=StudioCatalog.Create(item.Kind,shown.Layout);
        (int Width, int Height, string Label)[] presets = item.Kind switch
        {
            "cpu" => [(174,48,"Компактный"), (234,150,"На чипе")],
            "music" => [(368,116,"В строку"), (240,232,"Обложка сверху")],
            _ => [(Math.Max(min.Width,(int)(standard.Width*.80)),
                Math.Max(min.Height,(int)(standard.Height*.80)), "Компактный"),
                ((int)(standard.Width*1.25),(int)(standard.Height*1.25),"Крупный")]
        };
        var sizeButtons = new List<Button>();
        foreach (var (w,h,label) in presets)
        {
            bool second = sizeButtons.Count == 1;
            var content = new DockPanel();
            var name = Label(label,13);
            name.HorizontalAlignment=HorizontalAlignment.Center;
            DockPanel.SetDock(name,Dock.Bottom);
            content.Children.Add(name);
            var sample = new WidgetSample(item.Kind, true, second && item.Kind is "music" or "cpu")
                { Height=64, Margin=new Thickness(second || item.Kind=="music" ? 0 : 11,0,second || item.Kind=="music" ? 0 : 11,0) };
            content.Children.Add(sample);
            var button = MakeButton(label,()=>Set(old=>
            {
                if (second && old.Kind=="cpu") return old with { X=579,Y=182,Width=w,Height=h };
                var resized=ResizeAround(old,w,h);
                return second && old.Kind=="music" ? resized with { ShowCover=true } : resized;
            }),content);
            button.Margin=new Thickness(3);
            button.Background=Paint("#191B20");
            button.BorderThickness=new Thickness(1.5);
            button.ToolTip=$"{label} · {w} × {h}";
            button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            button.Padding=new Thickness(4,2,4,6);
            sizeButtons.Add(button);
            sizes.Children.Add(button);
        }
        Add(sizes);
        var cover = new CheckBox { VerticalAlignment=VerticalAlignment.Center,Cursor=Cursors.Hand };
        if (item.Kind == "music")
        {
            var sourceRow = new DockPanel { Margin=new Thickness(0,6,0,10) };
            var source = Label(controller.IsDemo ? "Демо" : "Авто · Windows",14,Muted);
            DockPanel.SetDock(source,Dock.Right);
            sourceRow.Children.Add(source);
            sourceRow.Children.Add(Label("Источник",15));
            Add(sourceRow);
            var row = new DockPanel { Margin=new Thickness(0,6,0,0) };
            DockPanel.SetDock(cover,Dock.Right);
            AutomationProperties.SetName(cover,"Показывать обложку");
            cover.Style=(Style)FindResource("CoverSwitch");
            cover.Click += (_,_)=>Set(w=>w with { ShowCover=cover.IsChecked==true });
            row.Children.Add(cover);
            row.Children.Add(Label("Показывать обложку",15));
            Add(row);
        }
        var text = new TextBox { MaxLength=64, Margin=new Thickness(0,5,0,7), MinHeight=33 };
        var signal = new ComboBox { ItemsSource=new[]{"Без показания","Температура, °C","Загрузка, %","Частота, ГГц"}, Margin=new Thickness(0,0,5,0) };
        var format = new ComboBox { ItemsSource=new[]{"0","0.0","0.00"}, Width=82 };
        if (item.Kind == "text")
        {
            AutomationProperties.SetName(text,"Подпись");
            AutomationProperties.SetName(signal,"Показание CPU");
            AutomationProperties.SetName(format,"Формат числа");
            Add(Label("Подпись",13,Muted));
            Add(text);
            var line = new DockPanel();
            DockPanel.SetDock(format,Dock.Right);
            line.Children.Add(format);
            line.Children.Add(signal);
            signal.SelectionChanged += (_,_)=>format.IsEnabled=signal.SelectedIndex>0;
            Add(line);
        }
        Rule();
        Slider Scale(string name,int low,int high,Action<int> set)
        {
            var band=new DockPanel { Margin=new Thickness(0,1,0,6) };
            var readout=Label("",14,Ink);
            readout.FontWeight=FontWeights.SemiBold;
            readout.HorizontalAlignment=HorizontalAlignment.Center;
            var value=new Border { Background=Paint("#272A31"),BorderBrush=Paint("#434650"),BorderThickness=new Thickness(1),
                CornerRadius=new CornerRadius(7), Width=55, Height=30, Margin=new Thickness(12,0,0,0), Child=readout };
            DockPanel.SetDock(value,Dock.Right);
            band.Children.Add(value);
            var slider=new Slider { Minimum=low, Maximum=high, TickFrequency=1, SmallChange=1, LargeChange=10, VerticalAlignment=VerticalAlignment.Center };
            AutomationProperties.SetName(slider,name);
            // The preview updates continuously, but each thumb drag produces only one undo step.
            slider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_,_) =>
            {
                lastDragEdit=null;
                dragging=true;
            }), true);
            slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_,_) => dragging=false), true);
            slider.ValueChanged += (_,_) =>
            {
                int n=(int)Math.Round(slider.Value);
                readout.Text=$"{n}%";
                AutomationProperties.SetItemStatus(slider,readout.Text);
                if (!syncing) set(n);
            };
            readout.Text=$"{low}%";
            band.Children.Add(slider);
            Add(Label(name,15));
            Add(band);
            return slider;
        }
        // Anchor at the actual dimensions, including custom ratios and portrait covers.
        var anchor=item;
        var lastSize=(item.Width,item.Height);
        bool scaling=false;
        var scale=Scale("Размер",1,1000,n=>
        {
            scaling=true;
            try
            {
                Set(w=>ResizeAround(w,(int)Math.Round(anchor.Width*n/100d),
                    (int)Math.Round(anchor.Height*n/100d)));
            }
            finally { scaling=false; }
        });
        var opacity=Scale("Непрозрачность",10,100,n=>Set(w=>w with { Opacity=n }));
        Rule();
        var caption=Label("Положение и размер",15);
        caption.FontWeight=FontWeights.SemiBold;
        Add(caption);
        var grid=new UniformGrid { Rows=2, Columns=2, Margin=new Thickness(-3,8,-3,6) };
        Add(grid);
        TextBox Input(string name, string label)
        {
            var field=new DockPanel { Margin=new Thickness(3) };
            var prefix=Label(label,13,Muted);
            prefix.Width=23;
            field.Children.Add(prefix);
            var input=new TextBox { MaxLength=3, MinHeight=32, Padding=new Thickness(8,4,8,4) };
            AutomationProperties.SetName(input,name);
            field.Children.Add(input);
            grid.Children.Add(field);
            return input;
        }
        var left=Input("X","X");
        var top=Input("Y","Y");
        var width=Input("Ширина","Ш");
        var height=Input("Высота","В");
        primaryInput=item.Kind=="text" ? text : left;
        var error=Label("",13,Danger);
        error.Visibility=Visibility.Collapsed;
        Add(error);
        // A live change (opacity, cover, alignment) updates the same inspector.
        // Keep drafts of unrelated fields until Apply or a change of selection.
        var dirty = new HashSet<FrameworkElement>();
        var previous = item;
        var apply=MakeButton("Применить",()=>
        {
            void Fail(string reason) { error.Text=reason;error.Visibility=Visibility.Visible; }
            if (!int.TryParse(left.Text,out var x) || !int.TryParse(top.Text,out var y) ||
                !int.TryParse(width.Text,out var w) || !int.TryParse(height.Text,out var h) ||
                x<0 || y<0 || w<min.Width || h<min.Height || x>960-w || y>480-h)
            {
                Fail($"Минимум {min.Width} × {min.Height}. Виджет должен помещаться на экране 960 × 480.");
                return;
            }
            if (item.Kind=="text" && (text.Text.Any(char.IsControl) ||
                signal.SelectedIndex<=0 && string.IsNullOrWhiteSpace(text.Text)))
            {
                Fail("Введите подпись одной строкой или выберите показание.");
                return;
            }
            dirty.Clear();
            Set(old=>old with { X=x, Y=y, Width=w, Height=h, Text=item.Kind=="text"?text.Text.Trim():null,
                Signal=signal.SelectedIndex>0 ? StudioCatalog.Signals[signal.SelectedIndex-1] : null,
                Format=signal.SelectedIndex>0 ? (string)format.SelectedItem : null });
            if (inspectedId == item.Id && Selection is { } current) refreshInspector?.Invoke(current);
        });
        apply.Background=Rust;
        apply.Foreground=Dark;
        apply.Visibility=Visibility.Collapsed;
        apply.Margin=new Thickness(0,3,0,7);
        Add(apply);
        void Changed(FrameworkElement field)
        {
            if (syncing) return;
            dirty.Add(field);
            apply.Visibility=Visibility.Visible;
            error.Visibility=Visibility.Collapsed;
        }
        foreach(var field in new[]{left,top,width,height,text})
        {
            field.TextChanged+=(_,_)=>Changed(field);
            field.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));e.Handled=true;}};
        }
        signal.SelectionChanged+=(_,_)=>Changed(signal);
        format.SelectionChanged+=(_,_)=>Changed(format);
        var align = new UniformGrid { Rows=1, Columns=6 };
        void Align(string label,string path,Func<StudioWidget,StudioWidget> move)
        {
            var b=MakeButton(label,()=>Set(move),Symbol(path));
            b.ToolTip=label;
            b.Padding=new Thickness(2);
            align.Children.Add(b);
        }
        Align("К левому краю","M3,3 V19 M6,7 H19 M6,15 H14",w=>w with {X=0});
        Align("По центру горизонтали","M11,2 V20 M3,7 H19 M6,15 H16",w=>w with {X=(960-w.Width)/2});
        Align("К правому краю","M19,3 V19 M3,7 H16 M8,15 H16",w=>w with {X=960-w.Width});
        Align("К верхнему краю","M3,3 H19 M7,6 V19 M15,6 V14",w=>w with {Y=0});
        Align("По центру вертикали","M2,11 H20 M7,3 V19 M15,6 V16",w=>w with {Y=(480-w.Height)/2});
        Align("К нижнему краю","M3,19 H19 M7,3 V16 M15,8 V16",w=>w with {Y=480-w.Height});
        Add(new Border { CornerRadius=new CornerRadius(8), BorderBrush=Paint("#454851"),BorderThickness=new Thickness(1),Background=Sand,Child=align });
        Rule();
        var deleteLine=new StackPanel { Orientation=Orientation.Horizontal };
        deleteLine.Children.Add(Symbol("M3,6 H19 M8,6 V3 H14 V6 M5,6 L6,19 H16 L17,6 M9,9 V16 M13,9 V16"));
        var deleteLabel=Label("Удалить",14);
        deleteLabel.Margin=new Thickness(8,0,0,0);
        deleteLine.Children.Add(deleteLabel);
        var delete=MakeButton("Удалить",RemoveWidget,deleteLine);
        delete.Background=Sand;
        delete.BorderThickness=new Thickness(1);
        delete.BorderBrush=Paint("#454851");
        delete.MinHeight=36;
        Add(delete);
        refreshInspector = w =>
        {
            syncing=true;
            cover.IsChecked=w.ShowCover;
            for(int i=0;i<2;i++)
            {
                var b=sizeButtons[i];
                bool large=w.Kind switch
                {
                    "music" => w.Height>=174 && w.Width<1.55*w.Height,
                    "cpu" => w.Width<2*w.Height,
                    _ => w.Width>standard.Width
                };
                bool chosen=i==(large ? 1 : 0);
                b.BorderBrush=chosen ? Rust : Paint("#41444F");
                AutomationProperties.SetItemStatus(b,chosen ? "Выбрано" : "");
            }
            if (!scaling && (anchor==w || lastSize!=(w.Width,w.Height)))
            {
                anchor=w;
                scale.Minimum=Math.Ceiling(100*Math.Max((double)min.Width/w.Width,(double)min.Height/w.Height));
                scale.Maximum=Math.Floor(100*Math.Min(960d/w.Width,480d/w.Height));
                scale.Value=100;
            }
            lastSize=(w.Width,w.Height);
            opacity.Value=w.Opacity;
            bool Refresh(FrameworkElement field, bool changed)
            {
                if (changed) dirty.Remove(field);
                return !dirty.Contains(field);
            }
            if (Refresh(left, previous.X!=w.X)) left.Text=w.X.ToString();
            if (Refresh(top, previous.Y!=w.Y)) top.Text=w.Y.ToString();
            if (Refresh(width, previous.Width!=w.Width)) width.Text=w.Width.ToString();
            if (Refresh(height, previous.Height!=w.Height)) height.Text=w.Height.ToString();
            if (Refresh(text, previous.Text!=w.Text)) text.Text=w.Text ?? "";
            if (Refresh(signal, previous.Signal!=w.Signal))
                signal.SelectedIndex=w.Signal==null ? 0 : Array.IndexOf(StudioCatalog.Signals,w.Signal)+1;
            if (Refresh(format, previous.Format!=w.Format)) format.SelectedItem=w.Format ?? "0";
            format.IsEnabled=signal.SelectedIndex>0;
            previous=w;
            apply.Visibility=dirty.Count>0 ? Visibility.Visible : Visibility.Collapsed;
            error.Visibility=Visibility.Collapsed;
            syncing=false;
        };
        refreshInspector(item);
    }

    private static StudioWidget ResizeAround(StudioWidget w, int width, int height)
    {
        var next=Resized(w with { X=0,Y=0 },width,height);
        return Moved(next,w.X+(w.Width-next.Width)/2,w.Y+(w.Height-next.Height)/2);
    }
}
