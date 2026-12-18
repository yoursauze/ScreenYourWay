using System.Drawing;
using System.Drawing.Drawing2D;

namespace JungleScreen;

internal static class WeatherGlyph
{
    private static readonly Color Gold = Color.FromArgb(255, 199, 101);
    private static readonly Color Ice = Color.FromArgb(228, 235, 255);
    private static readonly Color Water = Color.FromArgb(158, 195, 255);

    internal static void Drop(Graphics g, float x, float y)
    {
        using var drop = new GraphicsPath();
        using var blue = Stroke(Water, 1.65f);
        drop.AddBezier(x, y - 7, x - 16, y + 12, x + 16, y + 12, x, y - 7);
        g.DrawPath(blue, drop);
    }

    internal static void Wind(Graphics g, float x, float y, Color color)
    {
        using var pen = Stroke(color, 1.65f);
        g.DrawLine(pen, x, y - 2, x + 8, y - 2);
        g.DrawArc(pen, x + 6, y - 6, 4, 4, 90, -240);
        g.DrawLine(pen, x + 3, y + 1, x + 14, y + 1);
        g.DrawArc(pen, x + 12, y - 3, 4, 4, 90, -220);
        g.DrawLine(pen, x + 1, y + 4, x + 9, y + 4);
        g.DrawArc(pen, x + 7, y + 4, 4, 4, -90, 210);
    }

    internal static void Draw(Graphics g, float x, float y, float side, int? code, bool? day, bool sleet = false)
    {
        var saved = g.Save();
        g.TranslateTransform(x, y);
        g.ScaleTransform(side / 48, side / 48);
        bool small = side < 25;
        bool clouds = code is 1 or 2 or 3;
        bool fog = code is 45 or 48;
        bool rain = code is 51 or 53 or 55 or 56 or 57 or 61 or 63 or 65 or 66 or 67 or 80 or 81 or 82;
        bool snow = code is 71 or 73 or 75 or 77 or 85 or 86;
        bool storm = code is 95 or 96 or 97 or 99;
        if ((code == 0 || code is 1 or 2) && day.HasValue)
        {
            var sky = g.Save();
            if (clouds)
            {
                g.TranslateTransform(16, 0);
                g.ScaleTransform(.66f, .66f);
            }
            if (day.Value)
            {
                using var ray = Stroke(Gold, clouds ? 4.3f : 3.2f);
                if (small)
                {
                    using var sun = new SolidBrush(Gold);
                    g.FillEllipse(sun, 12, 12, 24, 24);
                }
                else g.DrawEllipse(ray, 13, 13, 22, 22);
                g.TranslateTransform(24, 24);
                for (int i = 0; i < 8; i++)
                {
                    g.DrawLine(ray, 0, 17, 0, 21);
                    g.RotateTransform(45);
                }
            }
            else
            {
                using var moon = new SolidBrush(Ice);
                using var crescent = new GraphicsPath();
                crescent.AddBezier(23, 5, -4, 9, 3, 48, 30, 41);
                crescent.AddBezier(30, 41, 36, 40, 41, 34, 42, 28);
                crescent.AddBezier(42, 28, 22, 35, 14, 14, 23, 5);
                g.FillPath(moon, crescent);
                using var star = Stroke(WidgetInk.Lilac, 2.8f);
                g.DrawLine(star, 34, 7, 34, 17);
                g.DrawLine(star, 29, 12, 39, 12);
            }
            g.Restore(sky);
        }
        if (clouds || fog || rain || snow || storm || sleet)
        {
            var layer = g.Save();
            if (clouds) g.TranslateTransform(0, code == 3 ? 5 : 11);
            using var cloud = new GraphicsPath();
            cloud.AddBezier(12, 31, 0, 31, 0, 14, 12, 14);
            cloud.AddBezier(12, 14, 16, 0, 36, 3, 36, 15);
            cloud.AddBezier(36, 15, 48, 15, 48, 31, 36, 31);
            cloud.CloseFigure();
            using var vapor = new SolidBrush(small ? Ice : Color.FromArgb(38, 39, 48));
            g.FillPath(vapor, cloud);
            if (!small)
            {
                using var border = Stroke(storm ? Ice : WidgetInk.White, 3.2f);
                border.LineJoin = LineJoin.Round;
                g.DrawPath(border, cloud);
            }
            g.Restore(layer);
            using var drops = Stroke(Water, 3.6f);
            using var frost = Stroke(Ice, 2.9f);
            if (fog)
            {
                g.DrawLine(frost, 6, 36, 34, 36);
                g.DrawLine(drops, 14, 42, 42, 42);
            }
            if (storm)
            {
                using var bolt = new SolidBrush(Gold);
                g.FillPolygon(bolt, new Point[] { new(23, 21), new(32, 21), new(25, 31),
                    new(31, 31), new(16, 47), new(21, 35), new(15, 35) });
            }
            if (rain || storm || snow || sleet)
            {
                for (int i = 0; i < 3; i++)
                {
                    int cx = 13 + 12 * i;
                    if (storm && i == 1) continue;
                    if (snow || (sleet && i == 1) || code is 96 or 99)
                    {
                        using var flake = new SolidBrush(Ice);
                        g.FillEllipse(flake, cx - 3, 35 + (i % 2) * 4, 6, 6);
                    }
                    else g.DrawLine(drops, cx + 1, 35, cx - 2, code is 51 or 53 or 55 ? 38 : 42);
                }
            }
        }
        else if (code != 0 || day == null)
        {
            using var ring = Stroke(Color.FromArgb(160, Ice), 3);
            g.DrawEllipse(ring, 6, 6, 36, 36);
            g.DrawLine(ring, 17, 24, 31, 24);
        }
        g.Restore(saved);
    }

    private static Pen Stroke(Color color, float width) =>
        new(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
}
