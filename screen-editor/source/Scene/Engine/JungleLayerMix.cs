using System.Numerics;

namespace SceneEngine.LiveScenes;

// One renderer-local snapshot. Keep the unconfigured renderer identical to Atlas.
internal readonly record struct JungleLayerMix()
{
    internal float Water { get; init; } = 1;
    internal float Heat { get; init; } = 1;
    internal float Frost { get; init; } = 1;
    internal float Lighting { get; init; } = 1;
    internal float Background { get; init; } = 1;
    internal float Front { get; init; } = 1;
    internal float Waves { get; init; } = 1;
    internal Vector4 WaveScale { get; init; } = Vector4.One;
    internal float Refraction { get; init; } = 1;
    internal float Caustics { get; init; } = 1;
    internal float Bubbles { get; init; } = 1;
    internal float Spray { get; init; } = 1;
    internal float Foam { get; init; } = 1;
    internal float Sway { get; init; } = 1;
    internal float Core { get; init; } = 1;
    internal float Halo { get; init; } = 1;
    internal float Emission { get; init; } = 1;
    internal float Lamp { get; init; } = 1;
    internal float Shimmer { get; init; } = 1;
    internal float Spark { get; init; } = 1;
    internal float Beetle { get; init; } = 1;
    internal float Dew { get; init; } = 1;

    internal float Visibility(JungleIncidentKind kind) => kind switch
    {
        JungleIncidentKind.Spark => Spark,
        JungleIncidentKind.Beetle => Beetle,
        JungleIncidentKind.Dew => Dew,
        _ => 1
    };
}
