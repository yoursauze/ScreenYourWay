namespace SceneEngine.LiveScenes;

/// <summary>Applies the current Jungle wind to the scene's pinned leaf poses.</summary>
public static class JungleWeatherWind
{
    public static (float Angle, float Bow) Apply(float angle, float bow, float seconds, int index,
        float depth, float windX, float windStrength)
    {
        float strength = Math.Clamp(windStrength, 0f, 1f);
        float direction = Math.Clamp(windX, -1f, 1f);
        float exposure = 0.34f + 0.66f * Math.Clamp(depth, 0f, 1f);
        // The rig keeps moving in sheltered air even when the forecast reports calm.
        float idleMotion = 0.94f + 0.06f * strength * (2f - strength);
        float pressure = strength * exposure;

        // The primary blades hang down in image space. A rightward wind turns them
        // towards negative angles in the shader's pinned blade coordinates.
        double phase = seconds * 1.9 - direction * index * 0.63 + depth * 1.4;
        float ripple = (float)Math.Sin(phase);
        float flutter = (float)Math.Sin(seconds * (4.1 + 0.15 * (index % 5)) + index * 2.39);
        float turn = pressure * (-direction * (0.088f + 0.024f * ripple) + 0.018f * flutter);
        float bend = pressure * (-0.024f * direction + 0.014f * ripple + 0.007f * flutter);

        return (Math.Clamp(angle * idleMotion + turn, -0.34f, 0.34f),
            Math.Clamp(bow * idleMotion + bend, -0.09f, 0.09f));
    }
}
