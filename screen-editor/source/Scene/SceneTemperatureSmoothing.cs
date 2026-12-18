using System.Diagnostics;

namespace JungleScreen;

internal sealed class SceneTemperatureSmoothing
{
    private const float IdleTemperature = 67;
    private static readonly long SampleInterval = Stopwatch.Frequency / 2;
    private static readonly long WaterWindow = 5 * Stopwatch.Frequency;
    private readonly TemperatureTransition visual = new(1.5);
    private readonly TemperatureTransition water = new(5);
    private readonly List<float> waterSamples = new(10);
    private long nextSample;
    private long? windowEnd;

    internal (float Visual, float Level) Advance(float? celsius, bool live, long now)
    {
        float? reading = celsius is float value && float.IsFinite(value) ? Math.Clamp(value, 20, 100) : null;
        if (!live || reading is null)
        {
            waterSamples.Clear();
            windowEnd = null;
            nextSample = 0;
            visual.MoveTo(IdleTemperature, now);
            water.MoveTo(IdleTemperature, now);
            if (!live)
                return (reading ?? IdleTemperature, reading ?? IdleTemperature);
            return (visual.At(now), water.At(now));
        }

        visual.MoveTo(reading.Value, now);
        if (windowEnd is long end && now >= end)
        {
            if (waterSamples.Count > 0)
            {
                waterSamples.Sort();
                float median = (waterSamples[waterSamples.Count / 2] + waterSamples[(waterSamples.Count - 1) / 2]) / 2;
                water.MoveTo(median, end);
                waterSamples.Clear();
            }
            windowEnd = now + WaterWindow - (now - end) % WaterWindow;
        }
        if (now >= nextSample)
        {
            waterSamples.Add(reading.Value);
            windowEnd ??= now + WaterWindow;
            nextSample = now + SampleInterval;
        }

        return (visual.At(now), water.At(now));
    }

    private sealed class TemperatureTransition(double duration)
    {
        private float from = IdleTemperature;
        private float target = IdleTemperature;
        private long changedAt = Stopwatch.GetTimestamp();

        internal float At(long now)
        {
            float t = (float)Math.Clamp(Stopwatch.GetElapsedTime(changedAt, now).TotalSeconds / duration, 0, 1);
            return from + (target - from) * t * t * (3 - 2 * t);
        }

        internal void MoveTo(float next, long now)
        {
            if (next == target)
                return;
            from = At(now);
            target = next;
            changedAt = now;
        }
    }
}

internal sealed class WaterActivity
{
    private long? lastFrameAt;
    private float activity;

    internal float Advance(float target, long now)
    {
        if (lastFrameAt is long previous)
        {
            double elapsed = Stopwatch.GetElapsedTime(previous, now).TotalSeconds;
            double timeConstant = target > activity ? 0.20 : 0.43;
            activity += (target - activity) * (float)(1 - Math.Exp(-elapsed / timeConstant));
        }
        lastFrameAt = now;
        return activity;
    }
}
