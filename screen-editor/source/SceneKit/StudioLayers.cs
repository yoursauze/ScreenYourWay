using SceneEngine.LiveScenes;

namespace JungleScreen;

internal static class StudioLayers
{
    private static readonly string[] Leaves =
    [
        "leaf01", "leaf02", "leaf03", "leaf04", "leaf05", "leaf06",
        "leaf07", "leaf08", "leaf09", "leaf10", "leaf11", "leaf12"
    ];

    internal static readonly string[] Keys =
    [
        "water", "foliage", "pulses", "heat", "frost", "lighting",
        "background", "front", "waves", "waveDirect", "waveReflected", "waveCrossSea", "waveChop",
        "refraction", "caustics", "bubbles", "spray", "foam", "sway", "pulseCore", "pulseHalo",
        "emission", "lamp", "shimmer", "spark", "beetle", "dew", .. Leaves
    ];

    // The controller resolves bindings first. Never retain a mutable document between frames.
    internal static void Apply(LiveSceneRenderer renderer, StudioLayout layout)
    {
        float Gain(string key)
        {
            double value = layout.Value(key, 1);
            return double.IsFinite(value) ? (float)Math.Clamp(value, 0, 1) : 1;
        }

        float pulses = Gain("pulses");
        float foliage = Gain("foliage");
        Span<float> opacity = stackalloc float[Leaves.Length];
        for (int i = 0; i < opacity.Length; i++)
            opacity[i] = foliage * Gain(Leaves[i]);

        renderer.SetJungleLayers(new JungleLayerMix
        {
            Water = Gain("water"), Heat = Gain("heat"), Frost = Gain("frost"), Lighting = Gain("lighting"),
            Background = Gain("background"), Front = Gain("front"), Sway = Gain("sway"),
            Waves = Gain("waves"),
            WaveScale = new(Gain("waveDirect"), Gain("waveReflected"), Gain("waveCrossSea"), Gain("waveChop")),
            Refraction = Gain("refraction"), Caustics = Gain("caustics"), Bubbles = Gain("bubbles"),
            Spray = Gain("spray"), Foam = Gain("foam"),
            Core = pulses * Gain("pulseCore"), Halo = pulses * Gain("pulseHalo"),
            Emission = Gain("emission"), Lamp = Gain("lamp"), Shimmer = Gain("shimmer"),
            Spark = Gain("spark"), Beetle = Gain("beetle"), Dew = Gain("dew")
        }, opacity);
    }
}
