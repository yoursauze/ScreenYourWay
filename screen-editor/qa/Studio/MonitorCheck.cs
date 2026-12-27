using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using static JungleScreen.MonitorCatalog;

namespace JungleScreen;

internal static partial class StudioCheck
{
    static partial void CheckMonitorRoutes()
    {
        Check(Marshal.SizeOf<Key>() == 12 && Marshal.SizeOf<PathInfo>() == 72,
            "Монитор · размеры ключа и маршрута CCD");

        const string leftName = @"\\.\DISPLAY2", rightName = @"\\.\DISPLAY3";
        var left = new Desktop(leftName, false, new Rectangle(-1080, -200, 1080, 1920));
        var right = new Desktop(rightName, false, new Rectangle(1920, 0, 2560, 1440));
        var dp = new PathInfo { Source = new(1, 0), Target = new(1, 7), Technology = 10, Rotation = 2, Available = 1 };
        var hdmi = new PathInfo { Source = new(2, 0), Target = new(2, 7), Technology = 5, Rotation = 1, Available = 1 };
        string Source(Key key) => key == dp.Source ? leftName.ToLowerInvariant() : rightName;
        TargetName Target(Key key) => key == dp.Target ? new("  Панель  ", "path-A") : new("", "path-B");

        var healthy = SelectRoutes([dp, hdmi], [left, right],
            key => key == dp.Source ? throw new Win32Exception(31) : Source(key), Target);
        Check(healthy is [{ ScreenIndex: 1, Name: "Монитор", Details: "HDMI · 2560 × 1440" }]
            && healthy[0].Key == DisplayChoice.KeyFor("win", "path-B"),
            "Монитор · ошибка GDI 31 одного адаптера сохраняет соседний источник с тем же ID");
        var portrait = SelectRoutes([hdmi, dp], [left, right], Source,
            key => key == hdmi.Target ? throw new Win32Exception(31) : Target(key));
        Check(portrait is [{ ScreenIndex: 0, Name: "Панель", Rotation: 2, Details: "DP · 1080 × 1920" }]
            && portrait[0].Key == DisplayChoice.KeyFor("win", "PATH-a"),
            "Монитор · портрет слева, разный регистр GDI и отказ соседней цели");
        Check(left.Matches(left with { DeviceName = leftName.ToLowerInvariant() })
            && !left.Matches(left with { DeviceName = rightName })
            && !left.Matches(left with { Bounds = new(-1080, 0, 1080, 1920) })
            && !left.Matches(left with { Primary = true }),
            "Монитор · повторная проверка допускает смену регистра, исключает другой экран и смещение");

        int reads = 0;
        var clone = dp with { Target = new(1, 8), Available = 0 };
        var separate = SelectRoutes([dp, clone, hdmi], [left, right], key =>
        {
            if (key == dp.Source && ++reads > 1) throw new Win32Exception(31);
            return Source(key);
        }, key => key == clone.Target ? new("", "") : Target(key));
        Check(reads == 1 && separate is [{ ScreenIndex: 1 }],
            "Монитор · имя запрашивается один раз на источник, недоступная ветвь не скрывает клон");
        var next = hdmi with { Source = new(1, 1), Target = new(1, 8) };
        Check(SelectRoutes([dp, next], [left, right], Source, key => Target(key) with { Friendly = "Панель" })
                is [{ Name: "Панель" }, { Name: "Панель" }],
            "Монитор · два разных ID одного адаптера с одинаковым названием модели допустимы");
        Check(SelectRoutes([dp, hdmi], [left, right], key => key == dp.Source ? leftName : leftName.ToLowerInvariant(),
                Target).Length == 0
            && SelectRoutes([dp], [left, right with { DeviceName = leftName.ToLowerInvariant(), Primary = true }],
                Source, Target).Length == 0
            && SelectRoutes([dp], [left with { DeviceName = " " }], _ => " ", Target).Length == 0,
            "Монитор · неоднозначные и пустые имена GDI исключены с обеих сторон");
        Check(SelectRoutes([dp, hdmi], [left, right], Source,
                key => new("Экран", key == dp.Target ? "path-A" : "PATH-a")).Length == 0
            && SelectRoutes([dp, hdmi], [left, right with { Primary = true }], Source,
                _ => new("Экран", "shared")).Length == 0
            && SelectRoutes([dp], [left], Source, _ => new("Экран", "")).Length == 0
            && SelectRoutes([dp], [left], Source, _ => new("Экран", " \t")).Length == 0,
            "Монитор · совпадение путей без учёта регистра, в том числе с основным, и пустой путь");

        bool Accepted(Desktop screen, PathInfo path) =>
            SelectRoutes([path], [screen], Source, Target) is [var match] && match.Rotation == path.Rotation;
        Check(!Accepted(left with { Primary = true }, dp)
            && !Accepted(left with { Bounds = new(-5, -5, 10, 10) }, dp)
            && !Accepted(left with { Bounds = new(10, 10, 0, 1) }, dp)
            && !Accepted(left with { Bounds = new(10, 10, 1, -1) }, dp)
            && !Accepted(left with { Bounds = new(int.MaxValue, 0, 1, 1) }, dp)
            && !Accepted(left with { Bounds = new(0, int.MaxValue, 1, 1) }, dp)
            && !Accepted(left, dp with { Available = 0 }),
            "Монитор · основной, начало координат, неверные размеры, переполнение и недоступная цель");
        Check(Enumerable.Range(1, 4).All(r => Accepted(left, dp with { Rotation = (uint)r }))
            && Accepted(left with { Bounds = new(0, -1200, 1920, 1200) }, dp)
            && !Accepted(left, dp with { Rotation = 0 }) && !Accepted(left, dp with { Rotation = 5 }),
            "Монитор · четыре поворота Windows, экран над основным и недопустимые коды");

        foreach (var (technology, label) in new[] {
            (5, "HDMI"), (10, "DP"), (11, "eDP"), (15, "Miracast"), (16, "Непрямой проводной"),
            (17, "Виртуальный"), (18, "DP USB tunnel"), (-1, "Windows") })
        {
            var matches = SelectRoutes([dp with { Technology = technology }], [left], Source, Target);
            Check(matches.Length == 1 && matches[0].Details == $"{label} · 1080 × 1920",
                $"Монитор · технология Windows {technology} — {label}");
        }
    }
}
