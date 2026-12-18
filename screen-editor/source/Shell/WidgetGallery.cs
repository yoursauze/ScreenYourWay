using System.Windows.Media.Imaging;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace JungleScreen;

internal partial class AtlasWindow
{
    private static string WidgetName(string kind) => kind switch
    {
        "cpu" => "CPU", "freq" => "Частота", "load" => "Нагрузка", "weather" => "Погода",
        "music" => "Музыка", "fps" => "FPS", "clock" => "Часы", "text" => "Текст",
        _ => kind
    };

    private void WidgetsClick(object sender, RoutedEventArgs e) => ShowGallery(true);
    private void WeatherShelfClick(object sender, RoutedEventArgs e)
    {
        if (selectedId != null) SelectWidget(null);
        CloseLayers();
        ShowGallery(false);
    }

    private void ShowGallery(bool widgets)
    {
        if (TriggersOpen) DismissTriggers();
        EndHover();
        bool changed = widgets != (WidgetCards.Visibility == Visibility.Visible);
        foreach (var b in new[] { WidgetsTab, WeatherTab })
        {
            bool active = (b == WidgetsTab) == widgets;
            b.Foreground = active ? Ink : Muted;
            b.FontWeight = active ? FontWeights.Bold : FontWeights.Normal;
            ((TextBlock)b.Content).TextDecorations = active ? new TextDecorationCollection {
                new TextDecoration(TextDecorationLocation.Underline, new Pen(Rust, 2), 3,
                    TextDecorationUnit.Pixel, TextDecorationUnit.Pixel) } : null;
            AutomationProperties.SetItemStatus(b, active ? "Выбрано" : "");
        }
        WidgetCards.Visibility = ShelfHint.Visibility = widgets ? Visibility.Visible : Visibility.Collapsed;
        Cards.Visibility = WeatherCurrent.Visibility = widgets ? Visibility.Collapsed : Visibility.Visible;
        WeatherSamples.Visibility = widgets ? Visibility.Visible : Visibility.Collapsed;
        AllWeather.Visibility = !widgets && LayerHost.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        RefreshStory();
        if (changed) Reveal(widgets ? WidgetCards : Cards);
    }

    private Button MakeCard(string kind)
    {
        var card = new DockPanel();
        var caption = Label(WidgetName(kind), 15, Paint("#DEE1EB"));
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        caption.FontWeight = FontWeights.Normal;
        caption.Margin = new Thickness(0,5,0,0);
        DockPanel.SetDock(caption, Dock.Bottom);
        card.Children.Add(caption);
        var highlight = kind switch
        {
            "weather" or "music" => Color.FromRgb(55, 45, 54),
            "fps" => Color.FromRgb(34, 55, 57),
            "freq" or "load" => Color.FromRgb(48, 44, 66),
            _ => Color.FromRgb(42, 46, 57)
        };
        var preview = new Border { CornerRadius=new CornerRadius(10), BorderThickness=new Thickness(1),
            BorderBrush=Paint("#444752"), Child=new WidgetSample(kind), Padding=new Thickness(3),
            Background=new LinearGradientBrush(highlight,Color.FromRgb(23,25,31),68) };
        // A separate outline keeps the sample and caption fixed when selection changes.
        var ring = new Border
        {
            CornerRadius = preview.CornerRadius, BorderBrush = Rust, BorderThickness = new Thickness(2),
            Background = Paint("#0BB5A5FF"), Opacity = 0, IsHitTestVisible = false
        };
        var add = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -3, -3, 0), Width = 18, Height = 18, CornerRadius = new CornerRadius(9),
            Background = Rust, IsHitTestVisible = false, Opacity = 0,
            Child = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M1,5 H9 M5,1 V9"), Width = 10, Height = 10, Stroke = Dark, StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        card.Children.Add(new Grid { Children = { preview, ring, add } });
        var button = MakeButton("Добавить · " + WidgetName(kind), () => AddWidget(kind), card);
        button.Tag = (kind, ring);
        void UpdateAdd() => StudioMotion.SetLit(add, button.IsEnabled && button.ActualWidth >= 100 &&
            button.ActualHeight >= 84 && (button.IsMouseOver || button.IsKeyboardFocused));
        button.MouseEnter += (_, _) => UpdateAdd();
        button.MouseLeave += (_, _) => UpdateAdd();
        button.IsKeyboardFocusedChanged += (_, _) => UpdateAdd();
        button.IsEnabledChanged += (_, _) => UpdateAdd();
        string[] columns = ["weather","music","clock","cpu","fps","text","freq","load"];
        int column = Array.IndexOf(columns,kind);
        Grid.SetColumn(button, column);
        button.TabIndex = column;
        button.Padding = new Thickness(0);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.VerticalContentAlignment = VerticalAlignment.Stretch;
        button.Margin = new Thickness(5, 0, 5, 0);
        button.ToolTip = kind switch
        {
            "text" => "Подпись и показание CPU с выбором точности",
            "music" => "Обложка и название текущего трека",
            "fps" => "Частота кадров игры",
            "freq" => "Частота процессора в ГГц",
            "cpu" => "Температура процессора",
            "load" => "Загрузка процессора",
            "weather" => "Температура воздуха и погода",
            _ => "Местное время"
        };
        button.SizeChanged += (_, _) =>
        {
            UpdateAdd();
            caption.FontSize = button.ActualWidth < 70 ? 11 : button.ActualWidth < 95 ? 13 : button.ActualHeight < 90 ? 14 : 15;
            caption.Text = button.ActualWidth < 65 ? kind switch
            {
                "freq" => "ГГц", "load" => "Нагр.", "weather" => "Погода", _ => WidgetName(kind)
            } : WidgetName(kind);
            caption.TextWrapping = TextWrapping.NoWrap;
        };
        // Let Button keep native click, Space, Enter and automation behavior until a real drag starts.
        Point origin = default;
        button.PreviewMouseLeftButtonDown += (_, e) => origin = e.GetPosition(button);
        button.PreviewMouseMove += (_, e) =>
        {
            if (!button.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
            Vector offset = e.GetPosition(button) - origin;
            if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            button.ReleaseMouseCapture();
            BeginInsertion(kind);
        };
        return button;
    }

    private void HighlightCard(string? selectedKind)
    {
        foreach (Button b in WidgetCards.Children)
        {
            var (kind, ring) = ((string, Border))b.Tag;
            StudioMotion.SetLit(ring, kind == selectedKind);
        }
    }

    private static readonly Lazy<BitmapImage> Album = new(() =>
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri("pack://application:,,,/Media/Afterglow.png");
        image.DecodePixelWidth = 128;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    });

    private sealed class WidgetSample(string kind, bool cover = true, bool stacked = false) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            if (ActualWidth < 1 || ActualHeight < 1) return;
            double s = Math.Min(ActualWidth / 122, ActualHeight / (stacked ? 82 : 65));
            dc.PushTransform(new TranslateTransform(ActualWidth / 2, ActualHeight / 2));
            dc.PushTransform(new ScaleTransform(s,s));
            void Title(string text, double x, double y, double size, Brush? brush = null)
            {
                var face = new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal,
                    FontWeights.SemiBold, FontStretches.Normal);
                var run = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    face, size, brush ?? Ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(run, new Point(x - run.Width / 2, y - run.Height / 2));
            }
            void Draw(string path, Brush color, double width = 2.5) => dc.DrawGeometry(null, new Pen(color,width)
                { StartLineCap=PenLineCap.Round, EndLineCap=PenLineCap.Round, LineJoin=PenLineJoin.Round }, Geometry.Parse(path));
            switch (kind)
            {
                case "cpu" when stacked:
                    Title("52°",0,0,51);
                    break;
                case "cpu":
                    Draw("M-47,-13 H-21 V13 H-47 Z M-40,-18 V-13 M-34,-18 V-13 M-28,-18 V-13 M-40,13 V18 M-34,13 V18 M-28,13 V18 M-52,-6 H-47 M-52,0 H-47 M-52,6 H-47 M-21,-6 H-16 M-21,0 H-16 M-21,6 H-16",Ink);
                    Title("52°", 19, -6, 28);
                    Title("CPU", 19, 16, 13, Muted);
                    break;
                case "freq":
                    Title("5.40", -15, -8, 24);
                    Title("GHz", 29, -5, 14, Muted);
                    Draw("M-46,19 H-32 L-23,9 -15,18 -8,15 1,16 9,6 16,20 24,12 32,14 46,9",Rust,2);
                    break;
                case "load":
                    dc.DrawEllipse(null, new Pen(Paint("#4C515B"), 5), default, 25, 25);
                    Draw("M0,-25 A25,25 0 0 1 22.6,10.6",Rust,5);
                    Title("32%", 0, 0, 17);
                    break;
                case "weather":
                    var sun = Paint("#F6C261");
                    Draw("M-47,0 A10,10 0 0 1 -28,-5 M-37,-16 V-20 M-48,-12 L-52,-16 M-52,-5 H-56 M-26,-12 L-23,-16",sun,3);
                    Draw("M-43,16 C-56,16 -54,2 -45,2 Q-42,-4 -35,0 C-31,-10 -15,-9 -14,4 C-6,5 -6,16 -15,16 Z",Ink,3);
                    Title("24°", 23, -1, 29);
                    break;
                case "music":
                    if (stacked)
                    {
                        var square = new Rect(-23,-38,46,46);
                        dc.PushClip(new RectangleGeometry(square,7,7));
                        dc.DrawImage(Album.Value,square);
                        dc.Pop();
                        Title("Afterglow", 0, 17, 12);
                        Title("Nola", 0, 32, 10, Muted);
                        break;
                    }
                    if (cover)
                    {
                        var art = new Rect(-53,-17,34,34);
                        dc.PushClip(new RectangleGeometry(art,5,5));
                        dc.DrawImage(Album.Value,art);
                        dc.Pop();
                    }
                    double mid = cover ? 9 : -8;
                    Title("Afterglow", mid, -6, cover ? 11.5 : 14);
                    Title("Nola", mid-12, 8, cover ? 9.5 : 12, Muted);
                    Draw("M41,9 V3 M46,9 V-3 M51,9 V-9",Rust,2.4);
                    break;
                case "fps":
                    Title("144", -29, -11, 23);
                    Title("FPS", 6, -8, 13);
                    Draw("M-49,22 L-39,15 -30,19 -19,16 -10,7 0,6 10,12 20,4 29,1 36,3 48,-10 M42,-10 H48 V-4", Paint("#7AE3BC"),3);
                    break;
                case "clock": Title("20:48",0,0,32); break;
                default: Title("Aa",0,-1,36); break;
            }
            dc.Pop();
            dc.Pop();
        }
    }
}
