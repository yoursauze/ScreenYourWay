namespace JungleScreen;

// Feedback is local to one USB session. Count completed pictures only, never
// HID fragments, heartbeat replies, skipped duplicates or the preview renderer.
internal sealed class UsbFrameBudget(DisplayProfile profile)
{
    private readonly int maximum = profile.JpegQuality;
    internal DisplayProfile Encoding { get; private set; } = profile;
    internal string Rate { get; private set; } = "замер USB…";
    private int slow, fast, completed;
    private TimeSpan window;

    internal void Record(TimeSpan now, TimeSpan started, TimeSpan period, bool uploaded)
    {
        if (uploaded) completed++;
        var elapsed = now - window;
        if (elapsed >= TimeSpan.FromSeconds(2))
        {
            Rate = $"USB {completed / elapsed.TotalSeconds:F1} кадр/с";
            completed = 0;
            window = now;
        }
        if (!uploaded || Encoding.FixedPayload) return;

        // Hysteresis avoids reacting to a single delayed ACK or first upload.
        var duration = now - started;
        slow = duration > period * .85 ? slow + 1 : 0;
        fast = duration < period * .45 ? fast + 1 : 0;
        if (slow < 4 && fast < 60) return;
        int quality = Math.Clamp(Encoding.JpegQuality + (slow >= 4 ? -6 : 2),
            Math.Min(maximum, 48), maximum);
        slow = fast = 0;
        if (quality != Encoding.JpegQuality) Encoding = Encoding with { JpegQuality = quality };
    }
}
