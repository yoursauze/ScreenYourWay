namespace SceneEngine.LiveScenes;

public readonly record struct JungleWaveLevels(int Direct = 0, int Reflected = 0, int CrossSea = 0, int Chop = 0)
{
    public JungleWaveLevels Normalize() => new(ValidLevel(Direct), ValidLevel(Reflected), ValidLevel(CrossSea), ValidLevel(Chop));

    public static int PercentageFor(int level) => level switch
    {
        1 => 82,
        2 => 91,
        3 => 109,
        _ => 100
    };

    private static int ValidLevel(int level) => level is >= 0 and <= 3 ? level : 0;
}
