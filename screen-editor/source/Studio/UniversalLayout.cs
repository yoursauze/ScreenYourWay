using System.Drawing;

namespace JungleScreen;

// All positions are in the upright viewing plane. Only the finished image is rotated.
internal sealed class UniversalLayout
{
    // The chamber in the original 960 x 480 artwork is offset to the right.
    private static readonly Rectangle Chamber = new(456, 0, 480, 480);
    private static readonly Rectangle Temperature = new(579, 182, 234, 150);
    internal Rectangle Scene { get; }
    internal RectangleF Source { get; }
    internal List<(StudioWidget Widget, Rectangle Bounds)> Cards { get; } = new(16);

    internal UniversalLayout(Size size, bool round, StudioWidget[] widgets, bool centered = false)
    {
        int w = size.Width, h = size.Height;
        var sorted = widgets.OrderBy(x => x.Y).ThenBy(x => x.X).ToArray();
        var hero = sorted.FirstOrDefault(x => x.Kind == "cpu" && x.Width < 2 * x.Height)
            ?? sorted.FirstOrDefault(x => x.Kind == "cpu");
        var others = hero == null ? sorted : sorted.Where(x => x != hero).ToArray();
        Scene = new Rectangle(Point.Empty, size);
        Source = Chamber;

        // Keep 3D subjects clear of the widget stack on tall panels and long strips.
        if (centered && !round && (h >= 1.5 * w || 3 * w > 8 * h))
        {
            if (h > w)
            {
                Scene = new Rectangle(0, 0, w, w);
                Source = new RectangleF(240, 0, 480, 480);
                int pad = w / 20;
                Grid(sorted, new Rectangle(pad, w + pad, w - 2*pad, h - w - 2*pad));
            }
            else
            {
                Scene = new Rectangle(w - 2*h, 0, 2*h, h);
                Source = new RectangleF(0, 0, 960, 480);
                int pad = h / 20;
                Grid(sorted, new Rectangle(pad, pad, w - 2*h - 2*pad, h - 2*pad));
            }
            return;
        }

        if (round)
        {
            int d = Math.Min(w, h);
            Scene = Center(Scene, d, d);
            // Slightly inside the inscribed square, including after pixel rounding.
            int side = d * 246 / 360;
            var safe = Center(Scene, side, side);
            if (sorted.Length <= 3) RoundStack(sorted, hero, safe);
            else Centered(others, hero, safe);
        }
        else if (h >= 1.5 * w)
        {
            Scene = new Rectangle(0, 0, w, w);
            if (hero != null) OnChip(hero);
            int pad = w / 20;
            Grid(others, new Rectangle(pad, w + pad, w - 2 * pad, h - w - 2 * pad));
        }
        else if (3 * w >= 4 * h)
        {
            // At PM128 landscape the crop is still 960 x 360. On a longer strip,
            // keep the entire chamber on the right instead of cropping the chip.
            if (3 * w > 8 * h)
                Scene = new Rectangle(w - h, 0, h, h);
            else
            {
                float scale = Math.Max(w / 960f, h / 480f);
                float sw = w / scale, sh = h / scale;
                Source = new RectangleF(Math.Max(0, Chamber.Right - sw), (480 - sh) / 2, sw, sh);
            }
            if (hero != null) OnChip(hero);
            int pad = h / 20;
            int right = Scene.X == 0 ? MapX(Temperature.Left) : Scene.X;
            Grid(others, new Rectangle(pad, pad, right - 2 * pad, h - 2 * pad));
        }
        else
        {
            // Square and near-square panels can use the space above and below the CPU.
            float scale = Math.Max(w, h) / 480f;
            float sw = w / scale, sh = h / scale;
            Source = new RectangleF(Chamber.X + (Chamber.Width - sw) / 2, (Chamber.Height - sh) / 2, sw, sh);
            int pad = Math.Min(w, h) / 20;
            Centered(others, hero, Rectangle.Inflate(Scene, -pad, -pad));
        }
    }

    private int MapX(int x) => Scene.X + (int)Math.Round((x - Source.X) * Scene.Width / Source.Width);

    private void OnChip(StudioWidget hero)
    {
        int MapY(int y) => Scene.Y + (int)Math.Round((y - Source.Y) * Scene.Height / Source.Height);
        Cards.Add((hero, Rectangle.FromLTRB(MapX(Temperature.Left), MapY(Temperature.Top),
            MapX(Temperature.Right), MapY(Temperature.Bottom))));
    }

    private static Rectangle Center(Rectangle area, int width, int height) =>
        new(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);

    // Keep the V4 positions for work, game and the demo player. The reference
    // dimensions describe geometry only; the painters receive final pixel bounds.
    private void RoundStack(StudioWidget[] sorted, StudioWidget? hero, Rectangle area)
    {
        if (sorted.Length == 0) return;
        int Height(StudioWidget widget) => widget == hero ? 128 : widget.Kind switch
        {
            "music" => 62, "weather" or "fps" => 54, _ => 38
        };
        int total = sorted.Sum(Height) + 4 * (sorted.Length - 1);
        double scale = (double)area.Width / Math.Max(246, total);
        int Px(int units) => (int)Math.Round(units * scale);
        var stack = Center(area, Px(246), Px(total));
        int y = 0;
        foreach (var widget in sorted)
        {
            int bottom = y + Height(widget);
            Cards.Add((widget, new Rectangle(stack.X, stack.Y + Px(y), stack.Width, Px(bottom) - Px(y))));
            y = bottom + 4;
        }
    }

    private void Centered(StudioWidget[] others, StudioWidget? hero, Rectangle area)
    {
        if (hero == null)
        {
            Grid(others, area);
            return;
        }

        int side = Math.Min(area.Width, area.Height);
        int width = side * (others.Length <= 2 ? 68 : 48) / 100;
        var cpu = Center(area, width, width * Temperature.Height / Temperature.Width);
        Cards.Add((hero, cpu));
        int split = others.Length / 2;
        if (others.Length % 2 == 1 && others[split].Y < hero.Y) split++;
        int gap = side / 36;
        Grid(others.AsSpan(0, split), Rectangle.FromLTRB(area.Left, area.Top, area.Right, cpu.Top - gap));
        Grid(others.AsSpan(split), Rectangle.FromLTRB(area.Left, cpu.Bottom + gap, area.Right, area.Bottom));
    }

    // Find the widest common card scale across all column counts. The tallest card
    // defines each row. Integer gaps and cumulative rounding keep even 16 cards apart.
    private void Grid(ReadOnlySpan<StudioWidget> cards, Rectangle area)
    {
        if (cards.IsEmpty) return;
        const int width = 432;
        static int Height(StudioWidget card) => card.Kind switch
        {
            "music" => 126, "weather" => 128, "fps" => 110, "clock" => 108, _ => 112
        };
        static int RowHeight(ReadOnlySpan<StudioWidget> row)
        {
            int height = 0;
            foreach (var card in row) height = Math.Max(height, Height(card));
            return height;
        }

        // A sparse panorama should not enlarge a clock past the temperature.
        // Prefer more columns when both arrangements hit this limit.
        double limit = Scene.Height / (double)width;
        int gap = Math.Max(1, Math.Min(area.Width, area.Height) / 27);
        int columns = 1, total = 0;
        double scale = 0;
        for (int count = 1; count <= cards.Length; count++)
        {
            int height = 0, rows = (cards.Length + count - 1) / count;
            for (int i = 0; i < cards.Length; i += count)
                height += RowHeight(cards.Slice(i, Math.Min(count, cards.Length - i)));
            double across = (area.Width - gap * (count - 1)) / (double)(width * count);
            double down = (area.Height - gap * (rows - 1)) / (double)height;
            double fit = Math.Min(limit, Math.Min(across, down));
            if (fit < scale) continue;
            scale = fit;
            columns = count;
            total = height;
        }

        int Px(int units) => (int)Math.Round(units * scale);
        int cardWidth = (int)(width * scale);
        int y = area.Y + (area.Height - Px(total) - gap * ((cards.Length - 1) / columns)) / 2;
        int offset = 0;
        for (int i = 0; i < cards.Length; i += columns)
        {
            var row = cards.Slice(i, Math.Min(columns, cards.Length - i));
            int x = area.X + (area.Width - row.Length * cardWidth - (row.Length - 1) * gap) / 2;
            int next = offset + RowHeight(row);
            var cell = new Rectangle(x, y + Px(offset), cardWidth, Px(next) - Px(offset));
            foreach (var widget in row)
            {
                Cards.Add((widget, Center(cell, cardWidth, Math.Min(cell.Height, Px(Height(widget))))));
                cell.X += cardWidth + gap;
            }
            offset = next;
            y += gap;
        }
    }
}
