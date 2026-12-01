using System.Drawing.Drawing2D;

namespace CpuScreen.Visual;

internal sealed partial class CpuScene
{
    private static void DrawBoard(Graphics graphics, Size size, RectangleF block, bool round)
    {
        RectangleF canvas = new(PointF.Empty, size);
        using var board = new LinearGradientBrush(canvas, Color.FromArgb(29, 46, 41), CanvasColor, 36);
        graphics.FillRectangle(board, canvas);

        using var solder = new SolidBrush(Color.FromArgb(105, 117, 91));
        using var hole = new SolidBrush(Color.FromArgb(18, 30, 27));
        using var track = new Pen(Color.FromArgb(55, 116, 121, 92), Math.Max(.7f, block.Width * .003f));
        float margin = block.Width * .105f;
        float step = block.Height * .026f;
        for (int index = 0; index < 17; index++)
        {
            float startY = block.Y + block.Height * .29f + step * index;
            float endY = startY + ((index % 2 == 0 ? 1 : -1) * margin);
            float endX = block.Left - margin * (1.25f + (index % 5) * .3f);
            float bend = block.Left - margin * (.38f + (index % 5) * .14f);
            graphics.DrawLine(track, block.Left, startY, bend, startY);
            graphics.DrawLine(track, bend, startY, endX + margin * .36f, endY);
            graphics.DrawLine(track, endX + margin * .36f, endY, endX, endY);
            float radius = Math.Max(1f, block.Width * .0045f);
            graphics.FillEllipse(solder, endX - radius, endY - radius, radius * 2, radius * 2);
            graphics.FillEllipse(hole, endX - radius * .55f, endY - radius * .55f, radius * 1.1f, radius * 1.1f);

            float rightOffset = block.Right + margin * (.5f + (index % 5) * .24f);
            graphics.DrawLine(track, block.Right, startY, rightOffset, startY);
            graphics.DrawLine(track, rightOffset, startY, rightOffset + margin * .55f, endY);
        }

        if (!round)
        {
            float height = block.Width * .038f;
            float width = block.Width * .154f;
            var sink = new RectangleF(block.X + block.Width * .14f, block.Y - height * .48f, width, height);
            DrawStrip(graphics, sink, 30);
            sink.X = block.Right - block.Width * .32f;
            sink.Y = block.Bottom - height * .5f;
            DrawStrip(graphics, sink, 30);
        }
    }

    private static void DrawWaterBlock(Graphics graphics, RectangleF block, RectangleF chamber)
    {
        float side = block.Width;
        using var dark = new SolidBrush(Color.FromArgb(17, 23, 24));
        using var shadow = new SolidBrush(Color.FromArgb(9, 15, 15));
        using var edge = new Pen(Color.FromArgb(205, 143, 102), Math.Max(.75f, side * .0029f));
        using var innerEdge = new Pen(Color.FromArgb(153, 94, 65), Math.Max(.7f, side * .0039f));
        using var darkEdge = new Pen(Color.FromArgb(52, 33, 27), Math.Max(.8f, side * .004f));

        var drop = block;
        drop.Offset(side * .012f, side * .024f);
        using (var shape = Rounded(drop, side * .10f))
            graphics.FillPath(shadow, shape);

        using (var shape = Rounded(block, side * .10f))
        using (var metal = Material(block, 61, (0f, 230, 160, 111), (.24f, 104, 59, 43), (.52f, 156, 97, 63),
            (.69f, 94, 55, 41), (.94f, 192, 119, 81), (1f, 210, 149, 107)))
        {
            graphics.FillPath(metal, shape);
            graphics.DrawPath(edge, shape);
        }

        RectangleF lip = Inset(block, .025f);
        using (var shape = Rounded(lip, side * .088f))
        using (var metal = Material(lip, 119, (0f, 80, 46, 37), (.36f, 194, 123, 80), (.59f, 119, 68, 51), (1f, 73, 47, 42)))
        {
            graphics.FillPath(metal, shape);
            graphics.DrawPath(darkEdge, shape);
        }

        RectangleF gasket = Inset(block, .064f);
        using (var shape = Rounded(gasket, side * .082f))
        {
            graphics.FillPath(dark, shape);
            graphics.DrawPath(innerEdge, shape);
        }

        using (var shape = Rounded(chamber, side * .088f))
        using (var fluid = Material(chamber, 72, (0f, 40, 64, 59), (.30f, 25, 45, 43), (.73f, 15, 36, 36), (1f, 34, 56, 49)))
            graphics.FillPath(fluid, shape);

        DrawCopperFins(graphics, chamber);
        DrawProcessor(graphics, chamber);
        DrawGlass(graphics, chamber);
        DrawFasteners(graphics, block);
    }

    private static void DrawCopperFins(Graphics graphics, RectangleF chamber)
    {
        float side = chamber.Width;
        float left = chamber.X + side * .13f;
        float width = side * .74f;
        float height = side * .076f;
        DrawStrip(graphics, new RectangleF(left, chamber.Y + side * .135f, width, height), 53);
        DrawStrip(graphics, new RectangleF(left, chamber.Bottom - side * .208f, width, height), 53);
    }

    private static void DrawStrip(Graphics graphics, RectangleF strip, int finCount)
    {
        using var plate = new SolidBrush(Color.FromArgb(25, 32, 29));
        using var shadow = new Pen(Color.FromArgb(12, 19, 19));
        using var edge = new Pen(Color.FromArgb(85, 107, 89));
        graphics.FillRectangle(plate, strip);
        float gap = strip.Width / finCount;
        for (int index = 1; index < finCount; index++)
        {
            float x = strip.X + index * gap;
            graphics.DrawLine(shadow, x, strip.Y, x, strip.Bottom);
            graphics.DrawLine(edge, x + gap * .38f, strip.Y, x + gap * .38f, strip.Bottom);
        }
    }

    private static void DrawProcessor(Graphics graphics, RectangleF chamber)
    {
        RectangleF socket = Inset(chamber, .177f);
        float side = socket.Width;
        using (var socketShape = Rounded(socket, side * .07f))
        using (var substrate = Material(socket, 48, (0f, 64, 90, 75), (.5f, 31, 54, 46), (1f, 50, 77, 61)))
        using (var edge = new Pen(Color.FromArgb(112, 137, 113), Math.Max(.7f, side * .004f)))
        {
            graphics.FillPath(substrate, socketShape);
            graphics.DrawPath(edge, socketShape);
        }

        using (var pad = new SolidBrush(Color.FromArgb(172, 132, 85)))
        {
            float pitch = side * .047f;
            for (int index = 0; index < 18; index++)
            {
                float coordinate = side * .098f + index * pitch;
                float width = pitch * .32f;
                float height = pitch * .62f;
                graphics.FillRectangle(pad, socket.Left + coordinate, socket.Top + side * .044f, width, height);
                graphics.FillRectangle(pad, socket.Left + coordinate, socket.Bottom - side * .071f, width, height);
                graphics.FillRectangle(pad, socket.Left + side * .044f, socket.Top + coordinate, height, width);
                graphics.FillRectangle(pad, socket.Right - side * .071f, socket.Top + coordinate, height, width);
            }
        }

        RectangleF chip = Inset(socket, .107f);
        using (var lid = HeatSpreader(chip))
        using (var thickness = new Pen(Color.FromArgb(26, 40, 39), Math.Max(1, side * .037f)) { LineJoin = LineJoin.Round })
        using (var rim = new Pen(Color.FromArgb(173, 194, 181), Math.Max(.6f, side * .007f)) { LineJoin = LineJoin.Round })
        using (var metal = Material(chip, 62, (0f, 227, 233, 218), (.21f, 149, 164, 151), (.52f, 100, 123, 117),
            (.77f, 68, 93, 88), (1f, 145, 169, 151)))
        {
            graphics.DrawPath(thickness, lid);
            graphics.FillPath(metal, lid);
            graphics.DrawPath(rim, lid);
        }

        RectangleF top = Inset(chip, .13f);
        using (var finish = new Pen(Color.FromArgb(26, 219, 239, 218), Math.Max(.55f, side * .0028f)))
        {
            for (int index = 1; index < 26; index++)
            {
                float y = top.Top + top.Height * index / 26;
                graphics.DrawLine(finish, top.Left, y, top.Right, y);
            }
        }

        using var marking = new SolidBrush(Color.FromArgb(137, 26, 49, 45));
        using var typography = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var model = new Font("Segoe UI", Math.Max(6, side * .10f), FontStyle.Bold, GraphicsUnit.Pixel);
        graphics.DrawString("CPU", model, marking, top, typography);
    }

    private static GraphicsPath HeatSpreader(RectangleF bounds)
    {
        var path = new GraphicsPath();
        path.StartFigure();
        PointF Point(float x, float y) => new(bounds.X + bounds.Width * x, bounds.Y + bounds.Height * y);
        path.AddPolygon(new[]
        {
            Point(.10f, 0), Point(.90f, 0), Point(1, .10f), Point(1, .254f), Point(.87f, .254f),
            Point(.87f, .383f), Point(1, .383f), Point(1, .617f), Point(.87f, .617f), Point(.87f, .746f),
            Point(1, .746f), Point(1, .90f), Point(.90f, 1), Point(.10f, 1), Point(0, .90f),
            Point(0, .746f), Point(.13f, .746f), Point(.13f, .617f), Point(0, .617f), Point(0, .383f),
            Point(.13f, .383f), Point(.13f, .254f), Point(0, .254f), Point(0, .10f),
        });
        return path;
    }

    private static void DrawGlass(Graphics graphics, RectangleF chamber)
    {
        float side = chamber.Width;
        using var outer = Rounded(chamber, side * .105f);
        using var tint = new SolidBrush(Color.FromArgb(34, 20, 72, 65));
        using var reflection = new Pen(Color.FromArgb(103, 169, 217, 197), Math.Max(.75f, side * .004f));
        using var outerReflection = new Pen(Color.FromArgb(71, 123, 191, 176), Math.Max(.7f, side * .009f));
        graphics.FillPath(tint, outer);
        graphics.DrawPath(outerReflection, outer);

        RectangleF inset = Inset(chamber, .030f);
        using var inner = Rounded(inset, side * .083f);
        graphics.DrawPath(reflection, inner);

        float margin = side * .14f;
        float depth = side * .069f;
        PointF[] facets =
        {
            new(chamber.Left + margin, chamber.Top + depth),
            new(chamber.Right - margin, chamber.Top + depth),
            new(chamber.Right - margin * 1.2f, chamber.Top + depth * 1.45f),
            new(chamber.Left + margin * 1.2f, chamber.Top + depth * 1.45f),
        };
        using var facet = new SolidBrush(Color.FromArgb(55, 206, 232, 209));
        graphics.FillPolygon(facet, facets);
        graphics.DrawLine(reflection, chamber.Left + margin, chamber.Top + depth, chamber.Right - margin, chamber.Top + depth);
        graphics.DrawLine(reflection, chamber.Left + margin, chamber.Bottom - depth, chamber.Right - margin, chamber.Bottom - depth);
    }

    private static void DrawFasteners(Graphics graphics, RectangleF block)
    {
        float side = block.Width;
        float offset = side * .068f;
        float radius = side * .026f;
        using var counterbore = new SolidBrush(Color.FromArgb(57, 39, 34));
        using var screw = new SolidBrush(Color.FromArgb(130, 120, 103));
        using var reflection = new Pen(Color.FromArgb(217, 170, 127), Math.Max(.6f, side * .002f));
        using var slot = new Pen(Color.FromArgb(44, 44, 38), Math.Max(.6f, side * .004f));
        foreach (float x in new[] { block.Left + offset, block.Right - offset })
        foreach (float y in new[] { block.Top + offset, block.Bottom - offset })
        {
            graphics.FillEllipse(counterbore, x - radius, y - radius, radius * 2, radius * 2);
            graphics.DrawEllipse(reflection, x - radius, y - radius, radius * 2, radius * 2);
            graphics.FillEllipse(screw, x - radius * .64f, y - radius * .64f, radius * 1.28f, radius * 1.28f);
            graphics.DrawLine(slot, x - radius * .40f, y + radius * .31f, x + radius * .40f, y - radius * .31f);
        }
    }

    private static RectangleF Inset(RectangleF bounds, float fraction)
    {
        float margin = bounds.Width * fraction;
        return RectangleF.Inflate(bounds, -margin, -margin);
    }

    private static GraphicsPath Rounded(RectangleF bounds, float radius)
    {
        float diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static LinearGradientBrush Material(RectangleF surface, float angle, params (float Position, int R, int G, int B)[] stops) =>
        new(surface, Color.Black, Color.White, angle)
        {
            InterpolationColors = new ColorBlend
            {
                Positions = Array.ConvertAll(stops, stop => stop.Position),
                Colors = Array.ConvertAll(stops, stop => Color.FromArgb(stop.R, stop.G, stop.B)),
            },
        };
}
