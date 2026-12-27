using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using PixelSize = System.Drawing.Size;
using RotateFlipType = System.Drawing.RotateFlipType;

namespace JungleScreen;

internal partial class AtlasWindow
{
    private void ShowLiveForm(Action<DisplayProfile, bool> start)
    {
        OpenPopup("Живой экран", 560);
        var form = new LiveForm(this, start);
        PopupBody.Children.Add(form);
        form.Outputs.Children[0].Focus();
    }

    private sealed class LiveForm : StackPanel
    {
        private static readonly PixelSize[] Rectangles =
        [
            new(320, 240), new(480, 320), new(800, 480), new(960, 480),
            new(480, 800), new(480, 1280), new(1280, 720), new(1920, 1080)
        ];
        private static readonly int[] Diameters = [240, 320, 360, 400, 480, 512, 640, 800];
        private DisplayChoice choice = new(DisplayChoice.KeyFor("win", "live"));
        private bool url, round;
        private readonly FrameworkElement rectangleFields, circleField;
        private readonly TextBlock hint = Paragraph("");
        internal readonly TextBlock Warning = Paragraph(""), Status = Label("", 14);
        internal readonly TextBox PixelsX = new() { Text = "960" }, PixelsY = new() { Text = "480" },
            Diameter = new() { Text = "480" };
        internal readonly UniformGrid Outputs, Shapes, Angles;
        internal readonly UniformGrid Presets = new() { Columns = 4, Rows = 2 };
        internal readonly Button Back, Start;
        internal DisplayProfile? Profile { get; private set; }

        internal LiveForm(AtlasWindow owner, Action<DisplayProfile, bool> start)
        {
            Outputs = Pair("Окно захвата", "Локальный URL", value => url = value);
            Children.Add(Outputs);
            hint.Margin = new Thickness(3, 6, 3, 10);
            Children.Add(hint);

            Shapes = Pair("Прямоугольник", "Круг", value => round = value);
            Children.Add(Shapes);
            Presets.Margin = new Thickness(0, 6, 0, 6);
            for (int i = 0; i < Rectangles.Length; i++)
            {
                int index = i;
                var button = MakeButton("", () =>
                {
                    var size = Preset(index);
                    if (round) Diameter.Text = size.Width.ToString(CultureInfo.InvariantCulture);
                    else
                    {
                        PixelsX.Text = size.Width.ToString(CultureInfo.InvariantCulture);
                        PixelsY.Text = size.Height.ToString(CultureInfo.InvariantCulture);
                    }
                });
                button.Margin = new Thickness(2);
                button.Padding = new Thickness(3);
                Presets.Children.Add(button);
            }
            Children.Add(Presets);
            // Separate inputs keep each draft intact when changing the shape.
            rectangleFields = new UniformGrid
            {
                Columns = 2, Children = { Field("Ширина", PixelsX), Field("Высота", PixelsY) }
            };
            circleField = Field("Диаметр", Diameter);
            Children.Add(rectangleFields);
            Children.Add(circleField);

            var rotation = Label("Поворот сцены", 13, Muted);
            rotation.Margin = new Thickness(3, 9, 3, 4);
            Children.Add(rotation);
            Angles = FormatButtons(choice, true, false, value => { choice = value; Refresh(); }).Angles;
            Angles.Background = Sand;
            Children.Add(Angles);

            Warning.Margin = new Thickness(3, 10, 3, 6);
            Children.Add(Warning);
            Status.Margin = new Thickness(3, 0, 3, 8);
            AutomationProperties.SetLiveSetting(Status, AutomationLiveSetting.Polite);
            Children.Add(Status);
            Back = MakeButton("К выбору экрана", () =>
            {
                if (owner.PopupBody.Children.Contains(this)) owner.ShowTargets();
            });
            Start = MakeButton("", () =>
            {
                if (Profile is not { } profile || owner.closed || !owner.PopupBody.Children.Contains(this)) return;
                owner.ClosePopup();
                start(profile, url);
            });
            Back.Background = Sand;
            Start.IsDefault = true;
            Start.Background = Rust;
            Start.Foreground = Dark;
            Start.Margin = Back.Margin = new Thickness(2);
            Start.MinHeight = Back.MinHeight = 38;
            Children.Add(new UniformGrid { Columns = 2, Children = { Back, Start } });
            Refresh();
        }

        private UniformGrid Pair(string first, string second, Action<bool> select)
        {
            var row = new UniformGrid { Rows = 1, Columns = 2, Background = Sand };
            void Choose(bool value)
            {
                select(value);
                PickMix((Button)row.Children[0], !value);
                PickMix((Button)row.Children[1], value);
                Refresh();
            }
            var initial = MakeButton(first, () => Choose(false));
            PickMix(initial, true);
            row.Children.Add(initial);
            row.Children.Add(MakeButton(second, () => Choose(true)));
            return row;
        }

        private StackPanel Field(string title, TextBox input)
        {
            input.Height = 34;
            input.Margin = new Thickness(0, 4, 0, 0);
            AutomationProperties.SetName(input, title + " в пикселях");
            input.TextChanged += (_, _) => Refresh();
            return new StackPanel
            {
                Margin = new Thickness(3, 0, 3, 0),
                Children = { Label(title + ", пикс.", 13, Muted), input }
            };
        }

        private PixelSize Preset(int i) => round ? new(Diameters[i], Diameters[i]) : Rectangles[i];

        private static void Caption(Button button, string text)
        {
            if (Equals(button.Content, text)) return;
            button.Content = text;
            AutomationProperties.SetName(button, text);
        }

        private static void MarkError(TextBox field, string? error)
        {
            // The message can be below the fold on a short screen.
            if (error == null) field.ClearValue(Control.BorderBrushProperty);
            else field.BorderBrush = Danger;
            AutomationProperties.SetHelpText(field, error ?? "");
        }

        private void Refresh()
        {
            rectangleFields.Visibility = round ? Visibility.Collapsed : Visibility.Visible;
            circleField.Visibility = round ? Visibility.Visible : Visibility.Collapsed;
            hint.Text = url
                ? "На этом ПК добавьте URL как источник «Браузер». Укажите ширину и высоту итогового кадра."
                : $"Выберите «{LiveView.CaptureTitle}» в программе захвата. Двигайте окно мышью или стрелками. Esc закрывает окно.";
            Warning.Text = url
                ? "Тот, кто откроет URL, увидит данные виджетов, включая показания датчиков и названия треков. Не передавайте ссылку."
                : "В захват попадут данные виджетов, включая показания датчиков и названия треков. Скройте лишнее перед запуском.";
            Caption(Start, url ? "Получить URL" : "Открыть окно");

            static int Read(TextBox input) =>
                int.TryParse(input.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 0;
            int width = Read(round ? Diameter : PixelsX);
            var requested = new PixelSize(width, round ? width : Read(PixelsY));
            for (int i = 0; i < Presets.Children.Count; i++)
            {
                var button = (Button)Presets.Children[i];
                var size = Preset(i);
                Caption(button, round ? $"Ø {size.Width}" : $"{size.Width} × {size.Height}");
                PickMix(button, size == requested);
                if (size != requested) button.Background = Sand;
            }

            var renderSize = MonitorOutput.AdaptiveSize(requested);
            bool tooSmall = requested.Width < 160 || requested.Height < 160;
            string? error = renderSize != null ? null : tooSmall
                ? "Введите целое число от 160 пикселей для каждого размера."
                : "После уменьшения до 1920 пикселей короткая сторона меньше 160. Измените пропорции.";
            // After downscaling only the shorter side can fall below the limit.
            int minimum = tooSmall ? 160 : Math.Max(requested.Width, requested.Height);
            MarkError(Diameter, round ? error : null);
            MarkError(PixelsX, !round && requested.Width < minimum ? error : null);
            MarkError(PixelsY, !round && requested.Height < minimum ? error : null);
            if (renderSize is not { } output)
            {
                Profile = null;
                Start.IsEnabled = false;
                Status.Foreground = Danger;
                Status.Text = error;
                return;
            }
            Profile = new DisplayProfile("Windows", null, output, RotateFlipType.RotateNoneFlipNone,
                RecommendedFps: 30, MaxJpegBytes: 0, JpegQuality: 0, IsRound: round) { Choice = choice };
            Start.IsEnabled = true;
            Status.Foreground = Ink;
            string scale = output == requested ? "Кадр" : "Уменьшим кадр до";
            Status.Text = $"{scale} {output.Width} × {output.Height} пикс. · Авто · {choice.Rotation}°";
        }
    }
}
