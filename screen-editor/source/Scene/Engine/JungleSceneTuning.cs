namespace SceneEngine.LiveScenes;

public static class JungleSceneTuning
{
    // Celsius to the artistic temperature scale for the Ryzen Jungle scene.
    private static readonly (float Celsius, float Heat)[] TemperatureCurve =
    [
        (20, 0), (35, 0.16f), (47, 0.32f), (55, 0.43f), (61, 0.55f),
        (68, 0.67f), (73, 0.77f), (79, 0.89f), (87, 1)
    ];

    public static (float Heat, float Cold, float Neutral, float Hot) Thermal(float celsius)
    {
        celsius = float.IsFinite(celsius) ? celsius : 67;
        float heat = TemperatureCurve[^1].Heat;
        for (int i = 1; i < TemperatureCurve.Length; i++)
        {
            var (end, to) = TemperatureCurve[i];
            if (celsius > end)
                continue;

            var (start, from) = TemperatureCurve[i - 1];
            float fraction = Math.Clamp((celsius - start) / (end - start), 0, 1);
            heat = from + (to - from) * fraction;
            break;
        }

        float hot = 0.32f * SmoothStep(celsius, 70, 81) + 0.68f * SmoothStep(celsius, 77, 90);
        return (heat, 1 - SmoothStep(celsius, 37, 55),
            SmoothStep(celsius, 43, 59) * (1 - SmoothStep(celsius, 59, 76)), hot);
    }

    public static float Activity(float? loadPercent) => loadPercent is float load && float.IsFinite(load)
        ? SmoothStep(load, 10, 64)
        : 0;

    private static float SmoothStep(float value, float min, float max)
    {
        float t = Math.Clamp((value - min) / (max - min), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
