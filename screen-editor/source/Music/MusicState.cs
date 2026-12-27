using System.Diagnostics;
using System.Text;

namespace JungleScreen;

internal enum MusicStatus { Empty, Unavailable, Playing, Paused }
internal enum MusicAccess { Off, Playback, Text, Artwork }

// Only managed data crosses the boundary between the reader and the renderer.
internal sealed class MusicCover(byte[] pixels)
{
    internal const int Side = 192;
    internal byte[] Pixels { get; } = pixels; // Square premultiplied BGRA, immutable after publication.
}

internal sealed record MusicTrack(string Title, string Artist, MusicCover? Cover = null)
{
    internal static string Clean(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        var text = new StringBuilder(Math.Min(value.Length, 256));
        bool space = false;
        foreach (Rune rune in value.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune))
            {
                space = text.Length > 0;
                continue;
            }
            if (rune.Value is >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069)
                continue;
            if (space)
                text.Append(' ');
            space = false;
            text.Append(rune.ToString());
            if (text.Length >= 256)
                break;
        }
        return text.ToString();
    }
}

internal readonly record struct MusicTimeline(double Position, double Duration, double Rate, long SampledAt)
{
    internal static MusicTimeline Read(TimeSpan start, TimeSpan end, TimeSpan position,
        DateTimeOffset updated, DateTimeOffset now, bool playing, double? speed)
    {
        double seconds = end.TotalSeconds - start.TotalSeconds;
        if (seconds <= 0 || seconds > TimeSpan.FromDays(7).TotalSeconds)
            return default; // Streams often use 0 or a sentinel instead of a duration.

        double rate = playing ? speed is >= -16 and <= 16 ? speed.Value : 1 : 0;
        double age = (now - updated).TotalSeconds;
        double elapsed = position.TotalSeconds - start.TotalSeconds;
        if (age > 0 && age <= seconds)
            elapsed += rate * age;
        return new(Math.Clamp(elapsed, 0, seconds), seconds, rate, Stopwatch.GetTimestamp());
    }

    internal double At(long now, bool repeat = false)
    {
        double seconds = Position + Rate * Stopwatch.GetElapsedTime(SampledAt, now).TotalSeconds;
        return repeat && Duration > 0 ? seconds % Duration : Math.Clamp(seconds, 0, Duration);
    }
}

internal sealed record MusicSnapshot(MusicStatus Status, MusicTrack? Track = null, MusicTimeline Timeline = default)
{
    internal static readonly MusicSnapshot Empty = new(MusicStatus.Empty);
    internal static readonly MusicSnapshot Unavailable = new(MusicStatus.Unavailable);
}

internal readonly record struct MusicCandidate(object Session, bool Playing,
    Func<CancellationToken, Task<MusicTrack?>> ReadTrack, Func<MusicTimeline> ReadTimeline);

internal sealed class MusicSelection
{
    private object? selected;
    private MusicTrack? cached;
    private long refreshed;
    private int invalidated;

    internal object? Selected => selected;

    internal void Invalidate() => Interlocked.Exchange(ref invalidated, 1);

    // Input starts with the OS-preferred session. Stable sorting preserves that tie-breaker.
    internal async Task<MusicSnapshot> ReadAsync(IEnumerable<MusicCandidate> sessions, CancellationToken token,
        MusicAccess access = MusicAccess.Artwork)
    {
        if (access <= MusicAccess.Playback)
        {
            selected = null;
            cached = null;
            token.ThrowIfCancellationRequested();
            return access == MusicAccess.Playback && sessions.Any(s => s.Playing)
                ? new(MusicStatus.Playing) : MusicSnapshot.Empty;
        }
        bool changed = Interlocked.Exchange(ref invalidated, 0) != 0;
        bool playing = false;
        foreach (var candidate in sessions.OrderByDescending(s => s.Playing))
        {
            if (playing && !candidate.Playing)
                break; // An unrelated paused track is misleading when audio is active.
            playing = candidate.Playing;
            token.ThrowIfCancellationRequested();
            MusicTrack? track;
            if (!changed && ReferenceEquals(selected, candidate.Session) && cached is not null &&
                Stopwatch.GetElapsedTime(refreshed).TotalSeconds < (cached.Cover is null ? 5 : 30))
            {
                track = cached;
            }
            else
            {
                try
                {
                    track = await candidate.ReadTrack(token).ConfigureAwait(false);
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    continue; // A session can disappear while the next one is already playing.
                }
                token.ThrowIfCancellationRequested();
                if (track is null)
                    continue;
                refreshed = Stopwatch.GetTimestamp();
            }

            selected = candidate.Session;
            cached = track;
            MusicTimeline timeline = default;
            try { timeline = candidate.ReadTimeline(); }
            catch (Exception) when (!token.IsCancellationRequested) { /* Timeline is optional. */ }
            return new(playing ? MusicStatus.Playing : MusicStatus.Paused, track, timeline);
        }

        selected = null;
        cached = null;
        return playing ? new(MusicStatus.Playing) : MusicSnapshot.Empty;
    }
}
