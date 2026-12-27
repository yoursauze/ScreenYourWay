using System.Diagnostics;
using System.Drawing;

namespace JungleScreen;

internal sealed class StudioMusic : IDisposable
{
    private readonly bool demo;
    private readonly MusicPainter painter = new();
    private MusicSnapshot? sample;
    private MusicFeed? feed;
    private Task stopped = Task.CompletedTask;
    private MusicAccess access;
    private bool disposed;

    internal StudioMusic(bool demo) => this.demo = demo;
    internal bool Playing => (sample ?? feed?.Latest)?.Status == MusicStatus.Playing;

    // WPF resource lookup also works before Application.Run (the --capture path).
    private static readonly Lazy<MusicCover> DemoCover = new(() =>
    {
        const int side = MusicCover.Side;
        var assembly = typeof(StudioMusic).Assembly;
        var manager = new System.Resources.ResourceManager(assembly.GetName().Name + ".g", assembly);
        using var stream = manager.GetStream("media/afterglow.png", System.Globalization.CultureInfo.InvariantCulture)
            ?? throw new InvalidDataException("Нет демонстрационной обложки.");
        var bitmap = new System.Windows.Media.Imaging.BitmapImage();
        bitmap.BeginInit();
        bitmap.StreamSource = stream;
        bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = side;
        bitmap.DecodePixelHeight = side;
        bitmap.EndInit();
        var surface = new System.Windows.Media.Imaging.FormatConvertedBitmap(bitmap, System.Windows.Media.PixelFormats.Pbgra32, null, 0);
        var pixels = new byte[side * side * 4];
        surface.CopyPixels(pixels, side * 4, 0);
        return new MusicCover(pixels);
    });

    internal void SetEnabled(bool enabled) => SetAccess(enabled ? MusicAccess.Artwork : MusicAccess.Off);

    internal static MusicAccess Required(bool trigger, StudioWidget[] widgets)
    {
        var level = trigger ? MusicAccess.Playback : MusicAccess.Off;
        foreach (var widget in widgets)
        {
            if (widget.Kind != "music" || widget.Opacity == 0) continue;
            if (widget.ShowCover) return MusicAccess.Artwork;
            level = MusicAccess.Text;
        }
        return level;
    }

    internal void SetAccess(MusicAccess next)
    {
        if (disposed || access == next) return;
        // Carry only the playback bit across reader changes. Otherwise a trigger
        // that adds a music widget can repeatedly switch itself off and on.
        bool playing = Playing;
        if (feed is not null) stopped = feed.StopAsync();
        feed = null;
        sample = null;
        painter.Clear();
        access = next;
        if (next == MusicAccess.Off) return;
        if (demo)
        {
            sample = new(MusicStatus.Playing, new MusicTrack("Afterglow", "Nola", DemoCover.Value),
                new MusicTimeline(81, 214, 1, Stopwatch.GetTimestamp()));
        }
        else
        {
            feed = new MusicFeed(stopped, () => WindowsMusicReader.Create(next), playing);
        }
    }

    internal void Draw(Bitmap frame, Rectangle bounds, bool showCover = true)
    {
        if (access >= MusicAccess.Text)
            painter.Draw(frame, bounds, sample ?? feed!.Latest, demo, showCover);
    }

    public void Dispose()
    {
        SetEnabled(false);
        disposed = true;
    }
}

internal interface IMusicReader : IDisposable
{
    Task<MusicSnapshot> ReadAsync(CancellationToken token);
}

// One serial reader per controller. A new generation starts only after its predecessor
// releases its event subscription. WinRT cancellation callbacks never run inside Draw.
internal sealed class MusicFeed
{
    private readonly CancellationTokenSource stop = new();
    private readonly Task worker;
    private MusicSnapshot latest = MusicSnapshot.Empty;
    internal MusicSnapshot Latest => Volatile.Read(ref latest);

    internal MusicFeed(Task previous, Func<IMusicReader> create, bool playing = false)
    {
        if (playing) latest = new(MusicStatus.Playing);
        worker = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            await ListenAsync(create, stop.Token).ConfigureAwait(false);
        });
    }

    internal async Task StopAsync()
    {
        try { await stop.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { /* Cancellation callback on a disconnected COM object. */ }
        try { await worker.ConfigureAwait(false); }
        finally
        {
            Volatile.Write(ref latest, MusicSnapshot.Empty);
            stop.Dispose();
        }
    }

    private async Task ListenAsync(Func<IMusicReader> create, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var reader = create();
                while (!token.IsCancellationRequested)
                {
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(4));
                        var snapshot = await reader.ReadAsync(timeout.Token).ConfigureAwait(false);
                        timeout.Token.ThrowIfCancellationRequested();
                        Volatile.Write(ref latest, snapshot);
                    }
                    await Task.Delay(900, token).ConfigureAwait(false);
                }
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                Volatile.Write(ref latest, MusicSnapshot.Unavailable);
                try { await Task.Delay(5000, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
