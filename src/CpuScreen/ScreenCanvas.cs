namespace CpuScreen;

internal readonly record struct ScreenCanvas(string Name, Size Size, bool Round = false)
{
    public static readonly ScreenCanvas Wide = new("960 × 480", new Size(960, 480));
    public static readonly ScreenCanvas Portrait = new("480 × 1280", new Size(480, 1280));
    public static readonly ScreenCanvas Square = new("480 × 480", new Size(480, 480));
    public static readonly ScreenCanvas Circular = new("360 × 360 · круглый", new Size(360, 360), true);

    public static ScreenCanvas ByName(string name) => name switch
    {
        "wide" => Wide,
        "portrait" => Portrait,
        "square" => Square,
        "round" => Circular,
        _ => throw new ArgumentException("Выберите формат wide, portrait, square или round.", nameof(name))
    };

    public static Rectangle Fit(Size source, Rectangle target)
    {
        if (target.Width <= 0 || target.Height <= 0)
            return Rectangle.Empty;

        var scale = Math.Min((double)target.Width / source.Width, (double)target.Height / source.Height);
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        return new Rectangle(target.X + (target.Width - width) / 2, target.Y + (target.Height - height) / 2, width, height);
    }

    public override string ToString() => Name;
}
