using System.Runtime.Versioning;
using Windows.Graphics.Imaging;
using Windows.Media.Control;
using Windows.Storage.Streams;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Playback = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace JungleScreen;

internal static class WindowsMusicReader
{
    internal static IMusicReader Create(MusicAccess access)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            throw new PlatformNotSupportedException();
        return new Reader(access);
    }

    [SupportedOSPlatform("windows10.0.17763")]
    private sealed class Reader(MusicAccess access) : IMusicReader
    {
        private readonly MusicSelection selection = new();
        private Manager? manager;
        private Session? observed;

        public async Task<MusicSnapshot> ReadAsync(CancellationToken token)
        {
            manager ??= await Manager.RequestAsync().AsTask(token).ConfigureAwait(false);
            var current = manager.GetCurrentSession();
            var candidates = new List<MusicCandidate>();
            if (current is not null)
                Add(candidates, current);
            foreach (var session in manager.GetSessions())
                if (session != current)
                    Add(candidates, session);

            var snapshot = await selection.ReadAsync(candidates, token, access).ConfigureAwait(false);
            Observe(selection.Selected as Session);
            return snapshot;
        }

        private void Add(List<MusicCandidate> candidates, Session session)
        {
            try
            {
                var info = session.GetPlaybackInfo();
                if (info?.PlaybackStatus is not (Playback.Playing or Playback.Paused))
                    return;

                bool playing = info.PlaybackStatus == Playback.Playing;
                candidates.Add(new(session, playing, token => ReadTrackAsync(session, token), () =>
                {
                    var time = session.GetTimelineProperties();
                    return MusicTimeline.Read(time.StartTime, time.EndTime, time.Position,
                        time.LastUpdatedTime, DateTimeOffset.UtcNow, playing, info.PlaybackRate);
                }));
            }
            catch (Exception) { /* Stale session. Continue with the remaining players. */ }
        }

        private void Observe(Session? next)
        {
            if (next == observed)
                return;
            if (observed is not null)
            {
                try { observed.MediaPropertiesChanged -= OnChanged; }
                catch (Exception) { /* The player may already have exited. */ }
                observed = null;
            }
            if (next is not null)
            {
                try
                {
                    next.MediaPropertiesChanged += OnChanged;
                    observed = next;
                }
                catch (Exception)
                {
                    // A missing event channel must not suppress readable metadata.
                    selection.Invalidate();
                }
            }
        }

        private void OnChanged(Session sender, MediaPropertiesChangedEventArgs args) => selection.Invalidate();

        public void Dispose() => Observe(null);

        private async Task<MusicTrack?> ReadTrackAsync(Session session, CancellationToken token)
        {
            // Subscribe before the first read so a skip during thumbnail decoding is not missed.
            Observe(session);
            var media = await session.TryGetMediaPropertiesAsync().AsTask(token).ConfigureAwait(false);
            if (media is null)
                return null;
            return await BuildTrackAsync(media.Title, media.Artist, media.AlbumArtist,
                () => media.Thumbnail, token, access == MusicAccess.Artwork).ConfigureAwait(false);
        }
    }

    [SupportedOSPlatform("windows10.0.17763")]
    internal static async Task<MusicTrack?> BuildTrackAsync(string? title, string? artist, string? albumArtist,
        Func<IRandomAccessStreamReference?> getThumbnail, CancellationToken token, bool artwork = true)
    {
        token.ThrowIfCancellationRequested();
        title = MusicTrack.Clean(title);
        artist = MusicTrack.Clean(artist);
        if (artist.Length == 0)
            artist = MusicTrack.Clean(albumArtist);
        if (title.Length == 0 && artist.Length == 0)
            return null;

        MusicCover? cover = null;
        try
        {
            if (artwork && getThumbnail() is { } thumbnail)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                using var stream = await thumbnail.OpenReadAsync().AsTask(timeout.Token).ConfigureAwait(false);
                cover = await ReadCoverAsync(stream, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // Metadata is useful even if the image is corrupt, unsupported or slow.
        }
        return new(title, artist, cover);
    }

    [SupportedOSPlatform("windows10.0.17763")]
    internal static async Task<MusicCover?> ReadCoverAsync(IRandomAccessStream stream, CancellationToken token)
    {
        if (stream.Size is 0 or > 8 * 1024 * 1024)
            return null;

        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(token).ConfigureAwait(false);
        uint width = decoder.PixelWidth, height = decoder.PixelHeight;
        if (width is 0 or > 8192 || height is 0 or > 8192 || (ulong)width * height > 24_000_000)
            return null;

        const uint side = MusicCover.Side;
        uint shorter = Math.Min(width, height);
        if (Math.Max(width, height) > 8 * shorter)
            return null;
        uint w = width * side / shorter, h = height * side / shorter;
        var transform = new BitmapTransform
        {
            ScaledWidth = w,
            ScaledHeight = h,
            Bounds = new BitmapBounds { X = (w - side) / 2, Y = (h - side) / 2, Width = side, Height = side },
            InterpolationMode = BitmapInterpolationMode.Fant
        };
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)
            .AsTask(token).ConfigureAwait(false);
        byte[] pixels = data.DetachPixelData();
        return pixels.Length == side * side * 4 ? new MusicCover(pixels) : null;
    }
}
