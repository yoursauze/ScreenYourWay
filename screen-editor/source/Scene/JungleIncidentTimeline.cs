using SceneEngine.LiveScenes;

namespace JungleScreen;

internal sealed class JungleIncidentTimeline(Random random)
{
    private const int MinimumDelaySeconds = 60;
    private const int MaximumDelaySeconds = 180;
    private const double IdleSeconds = 5;
    private const double SparkSeconds = 1.5;
    private const double BeetleSeconds = 30;
    private const double DewSeconds = 3.2;
    private const double FireflySeconds = 3.2;
    private const double BubbleSeconds = 2.4;

    private static readonly JungleIncidentKind? Firefly = OptionalKind("Firefly");
    private static readonly JungleIncidentKind? Bubble = OptionalKind("Bubble");

    private double? lastFrameAt;
    private double nextAt;
    private double startedAt;
    private double duration;
    private JungleIncident active;

    internal JungleIncident Advance(double now, JungleWeatherFrame weather = default)
    {
        if (lastFrameAt is not double previous || now - previous > IdleSeconds)
            Schedule(now);
        lastFrameAt = now;

        if (active.Kind != JungleIncidentKind.None)
        {
            float progress = (float)((now - startedAt) / duration);
            if (progress < 1)
                return active with { Progress = progress };

            Schedule(now);
        }

        if (now < nextAt)
            return default;

        startedAt = now;
        var (kind, seconds) = ChooseIncident(weather);
        duration = seconds;
        active = new(kind, 0, random.Next(2));
        return active;
    }

    private (JungleIncidentKind Kind, double Seconds) ChooseIncident(JungleWeatherFrame weather)
    {
        if (!weather.Enabled)
            return random.Next(2) == 0
                ? (JungleIncidentKind.Spark, SparkSeconds)
                : (JungleIncidentKind.Beetle, BeetleSeconds);

        // Fixed bands preserve Bubble's probability across weather. Unused bands go to Spark.
        int roll = random.Next(100);
        if (roll < 15 && Bubble is { } bubble)
            return (bubble, BubbleSeconds);

        if (roll is >= 15 and < 55 && BeetleAllowed(weather) &&
            (roll < 25 || weather is { AirTemperature: >= 17f, WindStrength: <= 0.35f, Rain: <= 0.24f }))
            return (JungleIncidentKind.Beetle, BeetleSeconds);

        if (roll is >= 55 and < 70 && DewAllowed(weather))
            return (JungleIncidentKind.Dew, DewSeconds);

        if (roll is >= 70 and < 90 && Firefly is { } firefly && FireflyAllowed(weather))
            return (firefly, FireflySeconds);

        return (JungleIncidentKind.Spark, SparkSeconds);
    }

    private static bool BeetleAllowed(JungleWeatherFrame weather) => weather is
    {
        AirTemperature: >= 12f, WindStrength: <= 0.55f, Rain: <= 0.40f,
        Snow: <= 0.12f, Hail: <= 0.04f, SnowCover: <= 0.20f
    };

    private static bool DewAllowed(JungleWeatherFrame weather) => weather is
    {
        AirTemperature: > 0f, WindStrength: <= 0.55f, Rain: <= 0.35f, Snow: <= 0.15f, Hail: <= 0.08f
    } && (weather.Wetness >= 0.35f || weather.SnowCover >= 0.12f);

    private static bool FireflyAllowed(JungleWeatherFrame weather) => weather is
    {
        Daylight: <= 0.24f, AirTemperature: >= 14f, WindStrength: <= 0.28f,
        Rain: <= 0.22f, Snow: <= 0.05f, Hail: <= 0.02f
    };

    private static JungleIncidentKind? OptionalKind(string name) =>
        Enum.TryParse<JungleIncidentKind>(name, out var kind) ? kind : null;

    private void Schedule(double now)
    {
        active = default;
        nextAt = now + random.Next(MinimumDelaySeconds, MaximumDelaySeconds + 1);
    }
}
