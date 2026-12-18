using System.Numerics;
using System.Runtime.InteropServices;
using Raylib_cs;
using Color = Raylib_cs.Color;
using Rectangle = Raylib_cs.Rectangle;

namespace SceneEngine.LiveScenes;

/// <summary>One hidden raylib context. Create, render and dispose on the same thread.</summary>
public sealed partial class LiveSceneRenderer : IDisposable
{
    private const int JungleCameraLeft = 42, JungleCameraTop = 15, JungleCameraWidth = 892;
    private static int contextClaimed;
    private readonly int ownerThread = Environment.CurrentManagedThreadId;
    private readonly string root;
    private readonly Dictionary<string, SceneMaps> scenes = new(StringComparer.Ordinal);
    private readonly Shader shader;
    private readonly int chamberLocation, stateLocation, lightLocation, waterActivityLocation, waveGainsLocation;
    private readonly int waterLevelHeatLocation;
    private readonly int jungleIncidentLocation;
    private readonly int jungleMixLocation, leafOpacityLocation;
    private JungleLayerMix layers = new();
    private readonly float[] leafOpacity = new float[FoliageLayout.MaxLeaves];
    private bool showLeaves = true;
    private readonly int weatherEnabledLocation, weatherLightLocation, weatherMotionLocation, weatherSurfaceLocation, weatherIceAndAirLocation;
    private readonly int thermalrightWeatherEnabledLocation, thermalrightWeatherDirectionLocation;
    private readonly int pm128HeatEnabledLocation, pm128HeatLocation;
    private readonly int frontLocation, maskLocation, atlasLocation, opticsLocation;
    private readonly int leafCountLocation, leafExtentLocation, leafBoundsLocation, leafAxesLocation, leafPoseLocation;
    private readonly Vector4[] leafPoses = new Vector4[FoliageLayout.MaxLeaves];
    private RenderTexture2D jungleCameraTarget;
    private bool disposed;

    public LiveSceneRenderer(string assetRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetRoot);
        root = Path.GetFullPath(assetRoot);
        string source = ReadShaderSource("LiveScene.frag")
            .Replace("#include \"JungleElectricalSweep.glsl\"", ReadShaderSource("JungleElectricalSweep.glsl"), StringComparison.Ordinal)
            .Replace("#include \"JungleLadybug.glsl\"", ReadShaderSource("JungleLadybug.glsl"), StringComparison.Ordinal)
            .Replace("#include \"JungleWeatherSurfaces.glsl\"", ReadShaderSource("JungleWeatherSurfaces.glsl"), StringComparison.Ordinal)
            .Replace("#include \"JungleWeatherLight.glsl\"", ReadShaderSource("JungleWeatherLight.glsl"), StringComparison.Ordinal)
            .Replace("#include \"JungleWeatherParticles.glsl\"", ReadShaderSource("JungleWeatherParticles.glsl"), StringComparison.Ordinal)
            .Replace("#include \"ThermalrightWeather.glsl\"", ReadShaderSource("ThermalrightWeather.glsl"), StringComparison.Ordinal);

        if (Interlocked.CompareExchange(ref contextClaimed, 1, 0) != 0)
            throw new InvalidOperationException("A LiveSceneRenderer already owns the graphics context.");
        bool opened = false;
        try
        {
            if (Raylib.IsWindowReady())
                throw new InvalidOperationException("Raylib already has an active window.");
            Raylib.SetConfigFlags(ConfigFlags.HiddenWindow);
            Raylib.InitWindow(16, 16, "Live scenes (offscreen)");
            opened = Raylib.IsWindowReady();
            if (!opened)
                throw new InvalidOperationException("Could not initialize the hidden OpenGL window.");

            shader = Raylib.LoadShaderFromMemory(null!, source);
            if (shader.Id == 0 || shader.Id == Rlgl.GetShaderIdDefault())
                throw new InvalidDataException("Could not compile the embedded LiveScenes shader.");

            chamberLocation = Uniform("chamber");
            stateLocation = Uniform("sceneState");
            lightLocation = Uniform("zoneIntensity");
            waterActivityLocation = Uniform("waterActivity");
            waterLevelHeatLocation = Uniform("waterLevelHeat");
            waveGainsLocation = Uniform("waveGains");
            jungleIncidentLocation = Uniform("jungleIncident");
            jungleMixLocation = Uniform("jungleMix[0]");
            leafOpacityLocation = Uniform("leafOpacity[0]");
            Array.Fill(leafOpacity, 1f);
            weatherEnabledLocation = Uniform("jungleWeatherEnabled");
            weatherLightLocation = Uniform("jungleWeatherLight");
            weatherMotionLocation = Uniform("jungleWeatherMotion");
            weatherSurfaceLocation = Uniform("jungleWeatherSurface");
            weatherIceAndAirLocation = Uniform("jungleWeatherIceAndAir");
            thermalrightWeatherEnabledLocation = Uniform("thermalrightWeatherEnabled");
            thermalrightWeatherDirectionLocation = Uniform("thermalrightWeatherDirection");
            pm128HeatEnabledLocation = Uniform("pm128HeatEnabled");
            pm128HeatLocation = Uniform("pm128Heat[0]");
            frontLocation = Uniform("frontLayer");
            maskLocation = Uniform("coverageMap");
            atlasLocation = Uniform("lightAtlas");
            opticsLocation = Uniform("opticsMap");
            leafCountLocation = Uniform("leafCount");
            leafExtentLocation = Uniform("leafExtent");
            leafBoundsLocation = Uniform("leafBounds[0]");
            leafAxesLocation = Uniform("leafAxes[0]");
            leafPoseLocation = Uniform("leafPose[0]");
        }
        catch
        {
            if (opened)
            {
                if (shader.Id != 0 && shader.Id != Rlgl.GetShaderIdDefault())
                    Raylib.UnloadShader(shader);
                Raylib.CloseWindow();
            }
            Volatile.Write(ref contextClaimed, 0);
            throw;
        }
    }

    public void Render(string sceneId, float timeSeconds, float heat, float cold, float neutral,
        float hot, int quality, Span<byte> rgba) =>
        RenderCore(sceneId, timeSeconds, heat, cold, neutral, hot, quality, null, rgba, default);

    public void Render(string sceneId, float timeSeconds, float heat, float cold, float neutral,
        float hot, int quality, Span<byte> rgba, JungleWeatherFrame weather) =>
        RenderCore(sceneId, timeSeconds, heat, cold, neutral, hot, quality, null, rgba, default, weather: weather);

    /// <summary>Render the cable scene with linear RGB tint and intensity for CPU, GPU, PSU and the two DIMMs.</summary>
    public void RenderPm128(float timeSeconds, float heat, float cold, float neutral, float hot,
        int quality, Span<byte> rgba, JungleWeatherFrame weather, Span<Vector4> reflections)
    {
        if (reflections.Length != 5)
            throw new ArgumentException("Expected five heat sources.", nameof(reflections));
        RenderCore("thermalright", timeSeconds, heat, cold, neutral, hot, quality, null, rgba, default,
            weather: weather, pm128Heat: reflections);
    }

    /// <summary>Render the scene with Jungle water motion driven by normalized CPU activity.</summary>
    public void Render(string sceneId, float timeSeconds, float heat, float cold, float neutral,
        float hot, int quality, float waterActivity, Span<byte> rgba) =>
        RenderCore(sceneId, timeSeconds, heat, cold, neutral, hot, quality, waterActivity, rgba, default);

    /// <summary>Render the CPU-driven Jungle water with independently scaled wave heights.</summary>
    public void Render(string sceneId, float timeSeconds, float heat, float cold, float neutral,
        float hot, int quality, float waterActivity, Span<byte> rgba, JungleWaveLevels waveLevels) =>
        RenderCore(sceneId, timeSeconds, heat, cold, neutral, hot, quality, waterActivity, rgba, waveLevels);

    /// <summary>Render a specific point in an optional Jungle incident.</summary>
    public void Render(string sceneId, float timeSeconds, float heat, float cold, float neutral,
        float hot, int quality, float waterActivity, Span<byte> rgba, JungleWaveLevels waveLevels, JungleIncident incident) =>
        RenderCore(sceneId, timeSeconds, heat, cold, neutral, hot, quality, waterActivity, rgba, waveLevels, incident);

    public void Render(string sceneId, float timeSeconds, float heat, float cold, float neutral,
        float hot, int quality, float waterActivity, Span<byte> rgba, JungleWaveLevels waveLevels, JungleIncident incident,
        JungleWeatherFrame weather) =>
        RenderCore(sceneId, timeSeconds, heat, cold, neutral, hot, quality, waterActivity, rgba, waveLevels, incident, weather);

    public void Render(string sceneId, float timeSeconds, float heat, float cold, float neutral,
        float hot, int quality, float waterActivity, Span<byte> rgba, JungleWaveLevels waveLevels, JungleIncident incident,
        JungleWeatherFrame weather, float waterLevelHeat) =>
        RenderCore(sceneId, timeSeconds, heat, cold, neutral, hot, quality, waterActivity, rgba, waveLevels, incident, weather,
            waterLevelHeat);

    internal void SetJungleLayers(in JungleLayerMix mix, ReadOnlySpan<float> opacity)
    {
        RequireOwner();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (opacity.Length != leafOpacity.Length)
            throw new ArgumentException("Expected one gain per Jungle leaf slot.", nameof(opacity));

        layers = mix;
        opacity.CopyTo(leafOpacity);
        showLeaves = opacity.ContainsAnyExcept(0f);
    }

    private void UploadLayers(bool jungle, JungleIncidentKind kind)
    {
        // Keep this packing aligned with the named gains at the top of LiveScene.frag.
        JungleLayerMix m = jungle ? layers : new();
        Span<Vector4> values = stackalloc Vector4[]
        {
            new(m.Water, m.Heat, m.Frost, m.Lighting),
            new(m.Background, m.Front, m.Emission, m.Shimmer),
            new(m.Waves, m.Refraction, m.Caustics, m.Bubbles),
            new(m.Spray, m.Foam, m.Lamp, m.Visibility(kind)),
            new(m.Core, m.Halo, 0, 0)
        };
        Raylib.SetShaderValueV(shader, jungleMixLocation, values, ShaderUniformDataType.Vec4, values.Length);
    }

    private void RenderCore(string sceneId, float timeSeconds, float heat, float cold, float neutral,
        float hot, int quality, float? waterActivity, Span<byte> rgba, JungleWaveLevels waveLevels,
        JungleIncident incident = default, JungleWeatherFrame weather = default, float? waterLevelHeat = null,
        Span<Vector4> pm128Heat = default)
    {
        RequireOwner();
        ObjectDisposedException.ThrowIf(disposed, this);
        var (width, height) = sceneId switch
        {
            "jungle" => (960, 480),
            "thermalright" => (480, 1280),
            "cougar" => (1920, 462),
            _ => throw new ArgumentOutOfRangeException(nameof(sceneId))
        };
        if (rgba.Length != width * height * 4)
            throw new ArgumentException($"Expected exactly {width * height * 4} RGBA bytes for {sceneId}.", nameof(rgba));
        if (!float.IsFinite(timeSeconds))
            throw new ArgumentOutOfRangeException(nameof(timeSeconds));
        if (quality is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(quality));
        var state = new Vector4(timeSeconds, Unit(heat, nameof(heat)), quality,
            sceneId switch { "thermalright" => -1, "jungle" => 1, _ => 0 });
        var light = new Vector3(Unit(cold, nameof(cold)), Unit(neutral, nameof(neutral)), Unit(hot, nameof(hot)));
        var gains = sceneId == "jungle" && waterActivity.HasValue
            ? new Vector4(JungleWaveLevels.PercentageFor(waveLevels.Direct), JungleWaveLevels.PercentageFor(waveLevels.Reflected),
                JungleWaveLevels.PercentageFor(waveLevels.CrossSea), JungleWaveLevels.PercentageFor(waveLevels.Chop)) / 100f
            : Vector4.One;
        // A negative uniform selects the original temperature-driven water for existing callers.
        float activity = waterActivity is { } value ? Unit(value, nameof(waterActivity)) : -1f;
        float levelHeat = waterLevelHeat is float level ? Unit(level, nameof(waterLevelHeat)) : state.Y;
        bool frameJungle = sceneId == "jungle";
        if (frameJungle)
            gains *= layers.WaveScale;
        bool thermalrightWeather = sceneId == "thermalright" && weather.Enabled;
        Vector3 incidentState = frameJungle && incident.Kind != JungleIncidentKind.None
            ? new((int)incident.Kind, Unit(incident.Progress, nameof(incident.Progress)), Math.Clamp(incident.Variant, 0, 1))
            : Vector3.Zero;

        if (!scenes.TryGetValue(sceneId, out var scene))
        {
            scene = new SceneMaps(Path.Combine(root, sceneId), width, height, sceneId == "jungle");
            scenes.Add(sceneId, scene);
        }
        // -1 selects the PM128 foreground. Jungle uses 1 for the flat fallback,
        // 2 for optics and 3 to add the board layer to the optics atlas.
        if (scene.Optics.Id != 0)
            state.W = scene.HasBoard ? 3 : 2;
        Raylib.BeginTextureMode(scene.Target);
        try
        {
            Raylib.BeginShaderMode(shader);
            try
            {
                Raylib.SetShaderValue(shader, chamberLocation, scene.Chamber, ShaderUniformDataType.Vec4);
                Raylib.SetShaderValue(shader, stateLocation, state, ShaderUniformDataType.Vec4);
                Raylib.SetShaderValue(shader, lightLocation, light, ShaderUniformDataType.Vec3);
                Raylib.SetShaderValue(shader, waterActivityLocation, activity, ShaderUniformDataType.Float);
                Raylib.SetShaderValue(shader, waterLevelHeatLocation, levelHeat, ShaderUniformDataType.Float);
                Raylib.SetShaderValue(shader, waveGainsLocation, gains, ShaderUniformDataType.Vec4);
                Raylib.SetShaderValue(shader, jungleIncidentLocation, incidentState, ShaderUniformDataType.Vec3);
                UploadLayers(frameJungle, incident.Kind);
                Raylib.SetShaderValue(shader, weatherEnabledLocation, frameJungle && weather.Enabled ? 1 : 0, ShaderUniformDataType.Int);
                Raylib.SetShaderValue(shader, thermalrightWeatherEnabledLocation, thermalrightWeather ? 1 : 0, ShaderUniformDataType.Int);
                Raylib.SetShaderValue(shader, pm128HeatEnabledLocation, pm128Heat.IsEmpty ? 0 : 1, ShaderUniformDataType.Int);
                if (!pm128Heat.IsEmpty)
                    Raylib.SetShaderValueV(shader, pm128HeatLocation, pm128Heat, ShaderUniformDataType.Vec4, pm128Heat.Length);
                if ((frameJungle || thermalrightWeather) && weather.Enabled)
                {
                    Raylib.SetShaderValue(shader, weatherLightLocation,
                        new Vector4(weather.Daylight, weather.CloudCover, weather.Fog, weather.ThunderFlash), ShaderUniformDataType.Vec4);
                    Raylib.SetShaderValue(shader, weatherMotionLocation,
                        new Vector4(weather.Rain, weather.Snow, weather.Hail, weather.WindX), ShaderUniformDataType.Vec4);
                    Raylib.SetShaderValue(shader, weatherSurfaceLocation,
                        new Vector4(weather.Wetness, weather.SnowCover, weather.Slush, weather.WindStrength), ShaderUniformDataType.Vec4);
                    Raylib.SetShaderValue(shader, weatherIceAndAirLocation,
                        new Vector2(weather.IceGlaze, weather.AirTemperature), ShaderUniformDataType.Vec2);
                }
                if (thermalrightWeather)
                    Raylib.SetShaderValue(shader, thermalrightWeatherDirectionLocation,
                        new Vector3(weather.WindZ, weather.SolarProgress ?? 0.5f, weather.Twilight), ShaderUniformDataType.Vec3);
                SetJungleFoliage(frameJungle && showLeaves ? scene.Foliage : null, state.X, state.Y, scene.HasBoard, weather);
                Raylib.SetShaderValueTexture(shader, frontLocation, scene.Front);
                Raylib.SetShaderValueTexture(shader, maskLocation, scene.Mask);
                Raylib.SetShaderValueTexture(shader, atlasLocation, scene.Atlas);
                if (scene.Optics.Id != 0)
                    Raylib.SetShaderValueTexture(shader, opticsLocation, scene.Optics);
                Raylib.DrawTexture(scene.Base, 0, 0, Color.White);
            }
            finally
            {
                Raylib.EndShaderMode(); // Flush this quad before reading the bound FBO.
            }
            if (!frameJungle)
                ReadPixels(width, height, rgba);
        }
        finally
        {
            Raylib.EndTextureMode();
        }
        if (frameJungle)
            ReadFramedJungle(scene.Target.Texture, width, height, rgba);
        Raylib.PollInputEvents();
    }

    private void ReadFramedJungle(Texture2D source, int width, int height, Span<byte> rgba)
    {
        if (jungleCameraTarget.Id == 0)
        {
            var target = Raylib.LoadRenderTexture(width, height);
            if (target.Id == 0 || !Rlgl.FramebufferComplete(target.Id))
            {
                if (target.Id != 0)
                    Raylib.UnloadRenderTexture(target);
                throw new InvalidOperationException("Could not create the Jungle framing target.");
            }
            Raylib.SetTextureFilter(source, TextureFilter.Bilinear);
            jungleCameraTarget = target;
        }

        float cropHeight = JungleCameraWidth * (float)height / width;
        // The right-weighted crop keeps the scene aspect ratio. Its first scanline is at GL y=0,
        // so flip the source to keep the readback in that order.
        var crop = new Rectangle(JungleCameraLeft, JungleCameraTop, JungleCameraWidth, -cropHeight);
        var destination = new Rectangle(0, 0, width, height);
        Raylib.BeginTextureMode(jungleCameraTarget);
        try
        {
            Raylib.DrawTexturePro(source, crop, destination, Vector2.Zero, 0, Color.White);
            Rlgl.DrawRenderBatchActive();
            ReadPixels(width, height, rgba);
        }
        finally
        {
            Raylib.EndTextureMode();
        }
    }

    private static unsafe void ReadPixels(int width, int height, Span<byte> rgba)
    {
        // The first scanline is the top of the scene at GL y=0.
        fixed (byte* pixels = rgba)
            glReadPixels(0, 0, width, height, 0x1908 /* RGBA */, 0x1401 /* UNSIGNED_BYTE */, pixels);
    }

    [DllImport("opengl32.dll", ExactSpelling = true)]
    private static extern unsafe void glReadPixels(int x, int y, int width, int height, uint format, uint type, byte* data);

    private void SetJungleFoliage(FoliageLayout? layout, double seconds, float heat, bool hasBoard, JungleWeatherFrame weather)
    {
        Raylib.SetShaderValue(shader, leafCountLocation, layout?.Count ?? 0, ShaderUniformDataType.Int);
        if (layout is null)
            return;

        float warm = SmoothStep(0.12f, 0.68f, heat);
        float dry = SmoothStep(0.69f, 0.99f, heat) * layers.Heat;
        bool hasAirflow = hasBoard || layout.HasDepth;
        for (int i = 0; i < layout.Count; i++)
        {
            Vector4 axis = layout.Axes[i];
            double placement = (axis.X * 0.00613 + axis.Y * 0.00577) % 1.0;
            // Spread neighbouring blades around the air cycle; geometry adds individual
            // variation without giving two leaves almost identical phase and frequency.
            double seed = (i + 0.18 + 0.64 * placement) / layout.Count;
            double phase = seed * Math.Tau;
            double drift = Breeze(seconds * (0.235 + 0.116 * seed) + 4.9 * seed, (uint)(i + 1));
            double sweep = 0.50 * Math.Sin(seconds * (0.91 + 0.53 * seed) + phase) +
                           0.22 * Math.Sin(seconds * (1.73 - 0.38 * seed) - 1.7 * phase) + 0.28 * drift;
            double flutter = Math.Sin(seconds * (1.28 + 0.67 * seed) + 2.81 * phase + 0.72 * drift);
            float flexibility = 0.41f + 0.59f * warm;
            double angle = 0.084 * sweep;
            double bow = 0.017 * flutter + 0.010 * drift;
            if (hasAirflow)
            {
                float depth = layout.Depths[i];
                // Offset a shared gust by position so it crosses the scene rather than moving every leaf together.
                double air = Breeze(seconds * 0.39 - axis.X * 0.0047 + axis.Y * 0.0028 + depth * 0.57, 91);
                double flicker = Math.Sin(seconds * (2.1 + 0.57 * seed) - 1.6 * phase + 0.36 * air);
                // Give free tips a longer, slower sweep. The forward leaves catch more
                // air, and the bow lags the sweep so the blade flexes through the turn.
                angle = (0.265 + 0.175 * depth) * (0.94 * sweep + 0.42 * air + 0.07 * flicker);
                bow = (0.036 + 0.038 * depth) * (0.66 * flutter + 0.34 * drift - 0.27 * air);
                flexibility = 0.78f + 0.22f * warm;
            }

            float leafAngle = (float)(angle * flexibility);
            float leafBow = (float)(bow * flexibility);
            if (weather.Enabled)
                (leafAngle, leafBow) = JungleWeatherWind.Apply(leafAngle, leafBow, (float)seconds, i,
                    layout.Depths[i], weather.WindX, weather.WindStrength);

            float handedness = seed < 0.5 ? -1 : 1;
            leafPoses[i] = new Vector4(leafAngle * layers.Sway, leafBow * layers.Sway,
                dry * (0.86f + (float)seed * 0.14f),
                handedness);
        }
        Raylib.SetShaderValue(shader, leafExtentLocation, layout.Extent, ShaderUniformDataType.Vec4);
        Raylib.SetShaderValueV(shader, leafOpacityLocation, leafOpacity.AsSpan(), ShaderUniformDataType.Float, layout.Count);
        Raylib.SetShaderValueV(shader, leafBoundsLocation, layout.Bounds.AsSpan(), ShaderUniformDataType.Vec4, layout.Count);
        Raylib.SetShaderValueV(shader, leafAxesLocation, layout.Axes.AsSpan(), ShaderUniformDataType.Vec4, layout.Count);
        Raylib.SetShaderValueV(shader, leafPoseLocation, leafPoses.AsSpan(), ShaderUniformDataType.Vec4, layout.Count);
    }

    private static float SmoothStep(float low, float high, float x)
    {
        float u = Math.Clamp((x - low) / (high - low), 0, 1);
        return u * u * (3 - 2 * u);
    }

    private static double Breeze(double time, uint seed)
    {
        double whole = Math.Floor(time);
        uint cell = unchecked((uint)(long)(whole % 4294967296.0));
        double u = time - whole;
        u *= u * (3 - 2 * u);
        return Gust(cell) * (1 - u) + Gust(unchecked(cell + 1)) * u;

        double Gust(uint n)
        {
            n = unchecked((n ^ (seed * 2246822519u)) * 747796405u + 2891336453u);
            n = unchecked(((n >> (int)((n >> 28) + 4)) ^ n) * 277803737u);
            return ((n >> 22) ^ n) * (2.0 / uint.MaxValue) - 1.0;
        }
    }

    private static string ReadShaderSource(string name)
    {
        using var stream = typeof(LiveSceneRenderer).Assembly.GetManifestResourceStream($"SceneEngine.LiveScenes.{name}")
            ?? throw new InvalidDataException($"The LiveScenes shader resource '{name}' is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private int Uniform(string name)
    {
        int location = Raylib.GetShaderLocation(shader, name);
        return location >= 0 ? location : throw new InvalidDataException($"Missing LiveScenes shader uniform '{name}'.");
    }

    private static float Unit(float value, string name) => float.IsFinite(value)
        ? Math.Clamp(value, 0, 1)
        : throw new ArgumentOutOfRangeException(name);

    private void RequireOwner()
    {
        if (Environment.CurrentManagedThreadId != ownerThread)
            throw new InvalidOperationException("Use the thread that created this LiveSceneRenderer.");
    }

    public void Dispose()
    {
        RequireOwner();
        if (disposed)
            return;
        disposed = true;
        if (jungleCameraTarget.Id != 0)
            Raylib.UnloadRenderTexture(jungleCameraTarget);
        foreach (var scene in scenes.Values)
            scene.Dispose();
        scenes.Clear();
        Raylib.UnloadShader(shader);
        Raylib.CloseWindow();
        Volatile.Write(ref contextClaimed, 0);
    }
}
