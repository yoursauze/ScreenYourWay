using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using static JungleScreen.StudioEditorUi;
using Part = System.Windows.FrameworkElementFactory;
using VectorPath = System.Windows.Shapes.Path;

namespace JungleScreen;

// Local WPF templates. Native controls keep keyboard navigation and automation peers.
// No application resources or assumptions about the host window's theme.
internal static class StudioEditorTemplates
{
    private static Part Element<T>(params (DependencyProperty Property, object Value)[] values)
    {
        var part = new Part(typeof(T));
        foreach (var (property, value) in values)
            if (value is Binding binding) part.SetBinding(property, binding);
            else part.SetValue(property, value);
        return part;
    }

    private static Binding Parent(string path, BindingMode mode = BindingMode.OneWay) =>
        new(path) { RelativeSource = RelativeSource.TemplatedParent, Mode = mode };

    private static ControlTemplate Template<T>(Part tree) => new(typeof(T)) { VisualTree = tree };

    private static void When(ControlTemplate template, DependencyProperty condition, object value,
        string name, DependencyProperty property, object result)
    {
        var trigger = new Trigger { Property = condition, Value = value };
        trigger.Setters.Add(new Setter(property, result, name));
        template.Triggers.Add(trigger);
    }

    private static Part Surface(Brush background, Brush edge, double radius = 8)
    {
        var part = Element<Border>((Border.BackgroundProperty, background),
            (Border.BorderBrushProperty, edge), (Border.BorderThicknessProperty, new Thickness(1)),
            (Border.CornerRadiusProperty, new CornerRadius(radius)));
        part.Name = "Surface";
        return part;
    }

    private static ControlTemplate Interactive<T>(Part root)
    {
        var template = Template<T>(root);
        When(template, UIElement.IsMouseOverProperty, true, "Surface", Border.BorderBrushProperty, Hover);
        When(template, UIElement.IsKeyboardFocusWithinProperty, true, "Surface", Border.BorderBrushProperty, Accent);
        When(template, UIElement.IsEnabledProperty, false, "Surface", UIElement.OpacityProperty, .64);
        return template;
    }

    internal static readonly ControlTemplate InspectorFace = InspectorTemplate();
    internal static readonly ControlTemplate ButtonFace = ButtonTemplate();
    internal static readonly ControlTemplate SwitchFace = ToggleTemplate();
    internal static readonly ControlTemplate NumberFace = NumberTemplate();
    internal static readonly ControlTemplate SliderFace = SliderTemplate();
    internal static readonly ControlTemplate PickerFace = PickerTemplate();
    internal static readonly Style OptionStyle = OptionTemplate();
    private static readonly Style ScrollStyle = ScrollTemplate();

    internal static void Install(ResourceDictionary resources)
    {
        foreach (var type in new[] { typeof(Button), typeof(CheckBox), typeof(ComboBox), typeof(TextBox),
            typeof(Slider), typeof(ScrollViewer), typeof(TextBlock), typeof(Thumb), typeof(RepeatButton),
            typeof(ToggleButton), typeof(Border), typeof(Grid), typeof(StackPanel), typeof(ContentPresenter),
            typeof(ComboBoxItem), typeof(VectorPath) })
            resources[type] = new Style(type);
        resources[typeof(ScrollBar)] = ScrollStyle;
        var tip = new Style(typeof(ToolTip));
        var surface = Surface(Raised, Outline);
        surface.SetValue(Border.PaddingProperty, new Thickness(10, 5, 10, 5));
        surface.AppendChild(Element<ContentPresenter>());
        tip.Setters.Add(new Setter(Control.TemplateProperty, Template<ToolTip>(surface)));
        tip.Setters.Add(new Setter(Control.ForegroundProperty, Ink));
        tip.Setters.Add(new Setter(Control.FontSizeProperty, 12d));
        resources[typeof(ToolTip)] = tip;
    }

    private static ControlTemplate InspectorTemplate()
    {
        var shell = Surface(PanelFill, Brushes.Transparent, 12);
        shell.AppendChild(Element<ContentPresenter>());
        return Template<UserControl>(shell);
    }

    private static ControlTemplate ButtonTemplate()
    {
        var face = Surface(Brushes.Transparent, Brushes.Transparent);
        face.SetBinding(Border.BackgroundProperty, Parent("Background"));
        face.SetBinding(Border.PaddingProperty, Parent("Padding"));
        face.AppendChild(Element<ContentPresenter>(
            (FrameworkElement.HorizontalAlignmentProperty, Parent("HorizontalContentAlignment")),
            (FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center)));
        var template = Interactive<Button>(face);
        When(template, ButtonBase.IsPressedProperty, true, "Surface", UIElement.OpacityProperty, .75);
        return template;
    }

    private static ControlTemplate ToggleTemplate()
    {
        var face = Surface(Brushes.Transparent, Brushes.Transparent, 12);
        face.AppendChild(Element<ContentPresenter>(
            (FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center),
            (FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center)));
        return Interactive<CheckBox>(face);
    }

    private static ControlTemplate NumberTemplate()
    {
        var input = Element<ScrollViewer>((ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden),
            (ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden),
            (UIElement.FocusableProperty, false), (Control.PaddingProperty, new Thickness(0)));
        input.Name = "PART_ContentHost";
        return Template<TextBox>(input);
    }

    private static RepeatButton Repeat(System.Windows.Input.RoutedCommand command, Brush? fill = null)
    {
        var area = Element<Grid>((Panel.BackgroundProperty, Brushes.Transparent));
        if (fill != null)
            area.AppendChild(Element<Border>((Border.BackgroundProperty, fill),
                (FrameworkElement.HeightProperty, 4d), (Border.CornerRadiusProperty, new CornerRadius(2))));
        return new RepeatButton { Command = command, Focusable = false, Template = Template<RepeatButton>(area) };
    }

    // Track has three CLR parts, unlike a Panel it cannot consume a sequence of children.
    private sealed class ScaleTrack : Track
    {
        public ScaleTrack()
        {
            DecreaseRepeatButton = Repeat(Slider.DecreaseLarge, Accent);
            var grip = Element<Ellipse>((Shape.FillProperty, Ink));
            Thumb = new Thumb { Height = 13, Width = 13, Template = Template<Thumb>(grip) };
            IncreaseRepeatButton = Repeat(Slider.IncreaseLarge, Rail);
        }
    }

    private sealed class ScrollTrack : Track
    {
        public ScrollTrack()
        {
            Orientation = Orientation.Vertical;
            IsDirectionReversed = true;
            DecreaseRepeatButton = Repeat(ScrollBar.PageUpCommand);
            var handle = Element<Border>((Border.BackgroundProperty, Rail), (Border.CornerRadiusProperty, new CornerRadius(3)),
                (FrameworkElement.MarginProperty, new Thickness(2, 1, 2, 1)));
            handle.Name = "Grip";
            var thumb = Template<Thumb>(handle);
            When(thumb, UIElement.IsMouseOverProperty, true, "Grip", Border.BackgroundProperty, Muted);
            Thumb = new Thumb { Template = thumb };
            IncreaseRepeatButton = Repeat(ScrollBar.PageDownCommand);
        }
    }

    private static ControlTemplate SliderTemplate()
    {
        var face = Surface(Brushes.Transparent, Brushes.Transparent);
        var track = Element<ScaleTrack>((FrameworkElement.MarginProperty, new Thickness(2, 0, 2, 0)));
        track.Name = "PART_Track";
        face.AppendChild(track);
        return Interactive<Slider>(face);
    }

    private static Style ScrollTemplate()
    {
        var track = Element<ScrollTrack>();
        track.Name = "PART_Track";
        var style = new Style(typeof(ScrollBar));
        style.Setters.Add(new Setter(FrameworkElement.WidthProperty, 8d));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 7, 0, 7)));
        style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0d));
        style.Setters.Add(new Setter(Control.TemplateProperty, Template<ScrollBar>(track)));
        return style;
    }

    private static ControlTemplate PickerTemplate()
    {
        var face = Surface(Raised, StudioEditorUi.Line);
        var root = Element<Grid>();
        var chrome = Element<Grid>((Panel.BackgroundProperty, Brushes.Transparent));
        chrome.AppendChild(Element<VectorPath>((VectorPath.DataProperty, Geometry.Parse("M0,0 L4,4 8,0")),
            (Shape.StrokeProperty, Ink), (Shape.StrokeThicknessProperty, 1.5),
            (Shape.StrokeLineJoinProperty, PenLineJoin.Round),
            (FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right),
            (FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center),
            (FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 0))));
        root.AppendChild(Element<ToggleButton>((UIElement.FocusableProperty, false),
            (ToggleButton.IsCheckedProperty, Parent("IsDropDownOpen", BindingMode.TwoWay)),
            (ButtonBase.ClickModeProperty, ClickMode.Press),
            (Control.TemplateProperty, Template<ToggleButton>(chrome))));
        root.AppendChild(Element<TextBlock>((TextBlock.TextProperty, Parent("SelectedItem.Name")),
            (TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis),
            (FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center),
            (FrameworkElement.MarginProperty, new Thickness(9, 0, 24, 0)), (UIElement.IsHitTestVisibleProperty, false)));

        var popup = Element<Popup>((Popup.IsOpenProperty, Parent("IsDropDownOpen")),
            (Popup.PlacementProperty, PlacementMode.Bottom), (Popup.VerticalOffsetProperty, 3d),
            (Popup.AllowsTransparencyProperty, true), (UIElement.FocusableProperty, false));
        popup.Name = "PART_Popup";
        var background = Element<Border>((Border.BackgroundProperty, Raised), (Border.BorderBrushProperty, Outline),
            (Border.CornerRadiusProperty, new CornerRadius(10)), (Border.BorderThicknessProperty, new Thickness(1)),
            (Border.PaddingProperty, new Thickness(4)), (FrameworkElement.MinWidthProperty, Parent("ActualWidth")),
            (FrameworkElement.MaxHeightProperty, Parent("MaxDropDownHeight")));
        var scroll = Element<ScrollViewer>((ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto),
            (ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled),
            (UIElement.FocusableProperty, false));
        scroll.AppendChild(Element<ItemsPresenter>());
        background.AppendChild(scroll);
        popup.AppendChild(background);
        root.AppendChild(popup);
        face.AppendChild(root);
        var template = Interactive<ComboBox>(face);
        When(template, ComboBox.IsDropDownOpenProperty, true, "Surface", Border.BorderBrushProperty, Accent);
        return template;
    }

    private static Style OptionTemplate()
    {
        var face = Surface(Brushes.Transparent, Brushes.Transparent);
        face.SetValue(Border.PaddingProperty, new Thickness(8, 6, 8, 6));
        face.AppendChild(Element<ContentPresenter>());
        var template = Template<ComboBoxItem>(face);
        When(template, ComboBoxItem.IsSelectedProperty, true, "Surface", Border.BackgroundProperty, Selection);
        When(template, ComboBoxItem.IsHighlightedProperty, true, "Surface", Border.BackgroundProperty, Rail);
        var style = new Style(typeof(ComboBoxItem));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Ink));
        style.Setters.Add(new Setter(Control.FontSizeProperty, 14d));
        return style;
    }
}
