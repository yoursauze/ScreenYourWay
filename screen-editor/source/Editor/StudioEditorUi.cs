using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using static JungleScreen.StudioEditorTemplates;
using VectorPath = System.Windows.Shapes.Path;

namespace JungleScreen;

internal static class StudioEditorUi
{
    internal static readonly Brush Ink = ColorBrush(0xf4, 0xf5, 0xf7);
    internal static readonly Brush Muted = ColorBrush(0xa7, 0xad, 0xb9);
    internal static readonly Brush Accent = ColorBrush(0xb5, 0xa5, 0xff);
    internal static readonly Brush Base = ColorBrush(0x10, 0x11, 0x14);
    internal static readonly Brush PanelFill = ColorBrush(0x19, 0x1b, 0x20);
    internal static readonly Brush Inset = ColorBrush(0x20, 0x22, 0x28);
    internal static readonly Brush Raised = ColorBrush(0x24, 0x27, 0x2e);
    internal static readonly Brush Line = ColorBrush(0x33, 0x36, 0x3f);
    internal static readonly Brush Outline = ColorBrush(0x48, 0x4b, 0x56);
    internal static readonly Brush Rail = ColorBrush(0x45, 0x49, 0x55);
    internal static readonly Brush Hover = ColorBrush(0x69, 0x6e, 0x7d);
    internal static readonly Brush Selection = ColorBrush(0x40, 0x39, 0x59);

    private static SolidColorBrush ColorBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    internal static T Named<T>(T control, string name, string id) where T : FrameworkElement
    {
        AutomationProperties.SetAutomationId(control, "scene." + id);
        AutomationProperties.SetName(control, name);
        return control;
    }

    internal static TextBlock Label(string text, double size = 13, Brush? brush = null) => new()
    {
        Text = text, FontSize = size, Foreground = brush ?? Ink,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
    };

    // Original 20-unit line glyphs. Geometry remains independent of the executable name and resource pack.
    internal static FrameworkElement Icon(string icon, int size = 18, Brush? brush = null)
    {
        var data = icon switch
        {
            "Layers" => "M1 6 L10 1.6 19 6 10 10.4 Z M1 10 L10 14.4 19 10 M1 14 L10 18.4 19 14",
            "Reset" => "M6 3 L2 7 6 11 M2 7 H12 A5 5 0 0 1 12 17 H8",
            "ChevronRight" => "M7 4 L13 10 7 16",
            "Check" => "M3 10 L8 15 17 5",
            "Waves" => "M1 5 Q5 1 10 5 T19 5 M1 10 Q5 6 10 10 T19 10 M1 15 Q5 11 10 15 T19 15",
            "Cloud" => "M4 14 A4 4 0 0 1 4.5 6 A5.6 5.6 0 0 1 15.4 7 A3.6 3.6 0 0 1 16 14 M11 9 L7 14 H12 L9 19",
            "Sparkles" => "M9 2 Q10 9 17 10 Q10 11 9 18 Q8 11 1 10 Q8 9 9 2 Z M16 1 V6 M13.5 3.5 H18.5",
            "Leaf" => "M4 16 C1 11 2 6 8 4 Q14 3 18 1 Q19 21 5 16 M2 19 L12 9",
            "Board" => "M4 4 H16 V16 H4 Z M7 1 V4 M13 1 V4 M7 16 V19 M13 16 V19 M1 7 H4 M1 13 H4 M16 7 H19 M16 13 H19 M8 8 H12 V12 H8 Z",
            "Sun" => "M14 10 A4 4 0 1 1 6 10 A4 4 0 1 1 14 10 M10 1 V3 M10 17 V19 M1 10 H3 M17 10 H19 M3.6 3.6 L5 5 M15 15 L16.4 16.4 M3.6 16.4 L5 15 M15 5 L16.4 3.6",
            "Heat" => "M10 19 C4 19 1 13 5 8 Q5 11 8 11 Q6 7 11 1 C11 7 18 7 16.5 14 Q15 19 10 19 Z",
            "Snowflake" => "M10 1 V19 M7 3 L10 5 13 3 M7 17 L10 15 13 17 M2 5 L18 15 M2 8 L5.5 7.2 5 4 M15 16 L14.5 12.8 18 12 M2 15 L18 5 M2 12 L5.5 12.8 5 16 M15 4 L14.5 7.2 18 8",
            "Base" => "M1 7 L10 2 19 7 10 12 Z M6 10 L1 13 10 18 19 13 14 10",
            _ => throw new ArgumentOutOfRangeException(nameof(icon))
        };
        var grid = new Grid { Width = 20, Height = 20 };
        grid.Children.Add(new VectorPath
        {
            Data = Geometry.Parse(data), Stroke = brush ?? Ink, StrokeThickness = 30d / size,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        });
        return new Viewbox { Child = grid, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
    }

    // Width 0 = size to content, negative widths share the remaining space.
    internal static Grid Row(params (UIElement Child, double Width)[] cells)
    {
        var grid = new Grid();
        foreach (var (child, width) in cells)
        {
            Grid.SetColumn(child, grid.ColumnDefinitions.Count);
            var length = width < 0 ? new GridLength(-width, GridUnitType.Star) :
                width == 0 ? GridLength.Auto : new GridLength(width);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = length });
            grid.Children.Add(child);
        }
        return grid;
    }

    internal static Button ActionButton(string name, string id, object content, Action click)
    {
        var button = Named(new Button
        {
            Template = ButtonFace, Content = content, MinHeight = 30, FontSize = 12.5,
            Foreground = Ink, Cursor = Cursors.Hand, Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Center, FocusVisualStyle = null,
            Padding = new Thickness(3, 0, 3, 0), ToolTip = name
        }, name, id);
        button.Click += (_, _) => click();
        return button;
    }

    internal static CheckBox Switch(string name, string key, Action toggle)
    {
        var knob = new Ellipse { Width = 15, Height = 15, Fill = Ink };
        var pill = new Border
        {
            CornerRadius = new CornerRadius(10), Width = 35, Height = 19,
            Padding = new Thickness(2), Child = knob
        };
        var box = Named(new CheckBox
        {
            Template = SwitchFace, Content = pill, Cursor = Cursors.Hand,
            Width = 40, Height = 30, FocusVisualStyle = null, VerticalAlignment = VerticalAlignment.Center
        }, name, "toggle." + key);
        void Paint()
        {
            bool on = box.IsChecked == true;
            knob.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            pill.Background = on ? Accent : Rail;
        }
        box.Checked += (_, _) => { Paint(); toggle(); };
        box.Unchecked += (_, _) => { Paint(); toggle(); };
        Paint();
        return box;
    }

    private sealed class Picker : ComboBox
    {
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (IsDropDownOpen) base.OnMouseWheel(e);
        }
    }

    internal static ComboBox Select(string name, string id) => Named(new Picker
    {
        Style = null, Template = PickerFace, ItemContainerStyle = OptionStyle,
        SelectedValuePath = nameof(StudioLayersMenu.Item.Key), FontSize = 14, FocusVisualStyle = null,
        MinHeight = 32, MaxDropDownHeight = 272, Foreground = Ink, Cursor = Cursors.Hand
    }, name, id);

    internal static Border NumberFrame(TextBox field, TextBlock unit)
    {
        unit.Margin = new Thickness(1, 0, 6, 0);
        var frame = new Border
        {
            BorderThickness = new Thickness(1), BorderBrush = Outline, CornerRadius = new CornerRadius(8),
            Background = PanelFill, Child = Row((field, -1), (unit, 0))
        };
        field.IsKeyboardFocusWithinChanged += (_, _) => frame.BorderBrush = field.IsKeyboardFocusWithin ? Accent : Outline;
        return frame;
    }

    internal static TextBox Number(string name, string id) => Named(new TextBox
    {
        Template = NumberFace, Background = Brushes.Transparent, CaretBrush = Ink, SelectionBrush = Accent,
        Foreground = Ink, MaxLength = 32, MinHeight = 29, FontSize = 14, FocusVisualStyle = null,
        Padding = new Thickness(7, 2, 0, 2), VerticalContentAlignment = VerticalAlignment.Center
    }, name, id);

    internal static Slider Scale(string name, string id, int max) => Named(new Slider
    {
        Template = SliderFace, Minimum = 0, Maximum = max, Height = 26, IsSnapToTickEnabled = true, TickFrequency = 1,
        SmallChange = 1, LargeChange = max > 10 ? 10 : 1, IsMoveToPointEnabled = true, FocusVisualStyle = null
    }, name, id);

    internal static void Show(this UIElement element, bool show) =>
        element.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
}
