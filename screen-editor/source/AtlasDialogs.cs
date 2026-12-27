using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace JungleScreen;

internal partial class AtlasWindow
{
    private void OpenPopup(string title, double width=505)
    {
        CancelGesture();
        EndHover();
        if (Overlay.Visibility != Visibility.Visible) returnFocus = Keyboard.FocusedElement as FrameworkElement;
        PopupTitle.Text = title;
        PopupBox.Width = width;
        PopupBody.Children.Clear();
        Page.IsEnabled = false;
        Overlay.Visibility = Visibility.Visible;
        Dismiss.Focus();
        PopupScroll.ScrollToTop();
    }

    private void ClosePopup()
    {
        PopupBody.Children.Clear();
        Overlay.Visibility=Visibility.Collapsed;
        Page.IsEnabled = true;
        if (returnFocus?.IsVisible == true) returnFocus.Focus();
        returnFocus = null;
    }

    private void DismissClick(object sender, RoutedEventArgs e) => ClosePopup();
    private void OutsideClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Overlay) ClosePopup();
    }

    private void WeatherClick(object sender, RoutedEventArgs e)
    {
        OpenPopup("Погода",850);
        var group = new UniformGrid { Columns=3, Rows=7 };
        foreach(var item in Weather)
        {
            var line = new DockPanel();
            var icon = Glyph(item.Icon,18);
            icon.Margin=new Thickness(0,0,9,0);
            line.Children.Add(icon);
            line.Children.Add(Label(item.Name,14));
            var btn = MakeButton(item.Name,()=>
            {
                if (item.Key=="auto") LocationForm();
                else { Apply(Options with { Weather=item.Key });ClosePopup(); }
            },line);
            btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            btn.MinHeight = small ? 36 : 43;
            btn.Margin = new Thickness(2);
            if (item.Key==Options.Weather)
            {
                btn.Background = Paint("#433D57");
                AutomationProperties.SetItemStatus(btn,"Выбрано");
            }
            if (item.Key == "auto" && controller.IsDemo)
                DisableForDemo(btn, "Погода по координатам");
            group.Children.Add(btn);
        }
        PopupBody.Children.Add(group);
    }

    private static bool Coordinate(string text, int limit, out double result) =>
        double.TryParse(text.Trim().Replace(',','.'),NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture,out result) && double.IsFinite(result) && Math.Abs(result)<=limit;

    private void LocationForm()
    {
        OpenPopup("Погода по координатам");
        var fields = new UniformGrid { Columns=2,Rows=1 };
        PopupBody.Children.Add(fields);
        TextBox Input(string label,double? current)
        {
            var panel=new StackPanel { Margin=new Thickness(5) };
            panel.Children.Add(Label(label,14));
            var field=new TextBox { Padding=new Thickness(8),FontSize=16, Margin=new Thickness(0,6,0,0),
                MaxLength=18,Text=current?.ToString("0.######") ?? "" };
            AutomationProperties.SetName(field,label);
            panel.Children.Add(field);
            fields.Children.Add(panel);
            return field;
        }
        var lat = Input("Широта",Options.Latitude);
        var lon = Input("Долгота",Options.Longitude);
        PopupBody.Children.Add(Paragraph("Координаты сохраняются в профиле. В режиме «По координатам» редактор отправляет их в Open-Meteo, в том числе после перезапуска. Достаточно центра города."));
        var error=Label("",14,Rust);
        error.Visibility=Visibility.Collapsed;
        PopupBody.Children.Add(error);
        var apply=MakeButton("Применить координаты",()=>
        {
            if (!Coordinate(lat.Text,90,out double a) || !Coordinate(lon.Text,180,out double b))
            {
                error.Text = "Широта от −90 до 90, долгота от −180 до 180.";
                error.Visibility=Visibility.Visible;
                (!Coordinate(lat.Text,90,out _) ? lat : lon).Focus();
                return;
            }
            Apply(Options with { Weather="auto",Latitude=a,Longitude=b });
            ClosePopup();
        });
        apply.IsDefault=true;
        apply.Background=Rust;
        apply.Foreground=Dark;
        apply.Margin=new Thickness(0,12,0,0);
        PopupBody.Children.Add(apply);
        if (Options.Latitude != null || Options.Longitude != null)
        {
            var forget = MakeButton("Удалить координаты", () =>
            {
                Apply(Options.WithoutLocation());
                ClosePopup();
            });
            forget.Margin = new Thickness(0, 6, 0, 0);
            PopupBody.Children.Add(forget);
        }
        lat.Focus();
    }

    private static TextBlock Paragraph(string text)
    {
        var p=Label(text,14,Muted);
        p.Margin=new Thickness(3,10,3,10);
        return p;
    }

    private void ShowAdvanced()
    {
        OpenPopup("Параметры вывода");
        void Setting(string caption,int[] values, int current, string unit, Action<int> set)
        {
            PopupBody.Children.Add(Paragraph(caption));
            var buttons = new UniformGrid { Rows=1, Columns=values.Length, Background=Sand };
            foreach (var value in values)
            {
                var b = MakeButton(value+unit,()=>
                {
                    set(value);
                    foreach(var option in buttons.Children.OfType<Button>()) PickMix(option, (int)option.Tag==value);
                });
                b.Tag = value;
                PickMix(b,current==value);
                buttons.Children.Add(b);
            }
            PopupBody.Children.Add(buttons);
        }
        Setting("Целевая частота отправки по USB",[15,22,30],Options.Fps," кадр/с",n=>controller.ApplyOptions(Options with {Fps=n}));
        Setting("Поворот на USB-дисплее",[0,180],Options.Rotation,"°",n=>controller.ApplyOptions(Options with {Rotation=n}));
        PopupBody.Children.Add(Paragraph("Частота обновления панели может отличаться. Эти параметры действуют только для USB. Для монитора выберите «Авто», «Вписать» или «С обрезкой» в списке экранов."));
        var back=MakeButton("К выбору экрана",ShowTargets);
        back.Background=Sand;
        PopupBody.Children.Add(back);
    }
}
