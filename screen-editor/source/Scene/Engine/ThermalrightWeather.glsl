// The dry foreground already includes the braided cables and the leaves. Use the
// authored foliage and emission masks to keep wind and frost off the wire geometry.
float thermalrightFoliage(float coverage)
{
    return smoothstep(0.06, 0.36, coverage);
}

float thermalrightFreeLeaf(vec2 pixel)
{
    // The two hanging leaves end over open background, away from the cable run.
    vec2 left = (pixel - vec2(72.0, 348.0)) / vec2(46.0, 58.0);
    vec2 right = (pixel - vec2(334.0, 684.0)) / vec2(55.0, 78.0);
    return 1.0 - smoothstep(0.40, 1.0, min(dot(left, left), dot(right, right)));
}

vec4 thermalrightWindFoliage(vec4 front, vec2 uv, vec2 size, float coverage)
{
    float foliage = thermalrightFoliage(coverage);
    float leaves = foliage * smoothstep(0.36, 0.87, front.a);
    float freeLeaf = thermalrightFreeLeaf(uv * size);
    if (max(leaves, freeLeaf) <= 0.0) return front;

    float t = sceneState.x;
    bool weather = thermalrightWeatherEnabled != 0;
    float wind = weather ? jungleWeatherSurface.w : 0.0;
    float windX = weather ? jungleWeatherMotion.w : 0.0;
    float windZ = weather ? thermalrightWeatherDirection.x : 0.0;
    float phase = 14.0 * uv.y - 4.5 * uv.x;
    float wave = sin(phase - 1.12 * t + windZ);
    float flutter = sin(1.73 * t + 1.63 * phase);
    // A brief draft passes over the large leaf below the clamp, then settles.
    float age = mod(t, 101.0) - 37.0;
    float draft = 0.0;
    if (abs(age) < 1.5)
    {
        vec2 nearLeaf = (uv - vec2(0.61, 0.80)) / vec2(0.38, 0.23);
        draft = (1.0 - smoothstep(0.0, 1.0, dot(nearLeaf, nearLeaf))) *
                (1.0 - smoothstep(0.0, 1.5, abs(age))) * sin(4.5 * age + phase);
    }
    float bend = (0.62 + 0.38 * wave) * windX;
    float bow = (0.42 * windZ + 0.22 * flutter) * (0.77 + 0.23 * wave);
    vec2 idle = vec2(5.2 * wave + 0.95 * flutter + 3.4 * draft, 2.35 * flutter - 1.12 * draft);
    vec2 driven = wind * vec2(3.4 * bend + 0.50 * wave, 2.5 * bow);
    vec2 movedUv = uv - max(leaves, freeLeaf) * (idle + driven) / size;
    vec4 moved = texture(frontLayer, movedUv);
    float movedLeaf = thermalrightFoliage(texture(coverageMap, movedUv).g);
    float sameLeaf = movedLeaf * smoothstep(0.52, 0.95, moved.a);
    float edge = freeLeaf * max(foliage, movedLeaf) *
                 (1.0 - smoothstep(0.37, 0.88, min(front.a, moved.a)));
    float sheen = leaves * ((0.040 + 0.027 * wind) * wave + 0.017 * wind * windZ * bend + 0.017 * draft);
    vec3 rgb = mix(front.rgb, moved.rgb, max(leaves * sameLeaf, edge)) * (1.0 + sheen);
    return vec4(rgb, mix(front.a, moved.a, edge));
}

float thermalrightCablePath(float height)
{
    float topBend = (height - 0.12) / 0.17;
    float midBend = (height - 0.51) / 0.22;
    return 0.61 + 0.19 * exp(-topBend * topBend) - 0.33 * exp(-midBend * midBend);
}

float thermalrightCableBands(vec2 uv)
{
    // Upper faces of the cable combs and the broad metal clamp.
    float upper = (uv.y - 0.149 - 0.19 * (uv.x - 0.75)) / 0.014;
    float middle = (uv.y - 0.400 - 0.14 * (uv.x - 0.24)) / 0.013;
    float lower = (uv.y - 0.642 + 0.13 * (uv.x - 0.42)) / 0.018;
    return max(exp(-upper * upper), max(exp(-middle * middle), exp(-lower * lower)));
}

vec3 thermalrightSurface(vec3 color, vec2 uv, vec2 pixel, float cable, float foliage, float heat)
{
    float wet = jungleWeatherSurface.x;
    float snow = jungleWeatherSurface.y;
    float slush = jungleWeatherSurface.z;
    float ice = jungleWeatherIceAndAir.x;
    if (max(max(wet, snow), max(slush, ice)) <= 0.0) return color;

    float day = jungleWeatherLight.x;
    float band = thermalrightCableBands(uv) * cable;
    float flecks = jungleWeatherMottle(pixel / vec2(8.5, 5.7));
    float coolCable = cable * (1.0 - 0.46 * smoothstep(0.42, 0.95, heat));
    if (wet > 0.0)
    {
        vec2 run = vec2(pixel.x - 480.0 * thermalrightCablePath(uv.y), pixel.y);
        vec2 moving = run - vec2(0.0, mod(sceneState.x, 144.0) * 34.0);
        float shine = noise(moving / vec2(3.2, 41.0));
        float bead = jungleWeatherDropletGlint(moving) * cable + jungleWeatherDropletGlint(pixel) * foliage;
        float streak = smoothstep(0.52, 0.88, shine) * (0.19 * cable + 0.22 * foliage);
        float receiver = max(foliage * 0.84, cable * 0.61);
        float film = wet * receiver * (0.63 + 0.37 * flecks);
        color = jungleWeatherWetMaterial(color, film, streak + 0.65 * bead + 0.18 * band, day);
    }
    if (ice > 0.0)
    {
        float glaze = ice * (0.34 * coolCable + 0.34 * band + 0.36 * foliage);
        float streak = smoothstep(0.43, 0.86, noise(pixel / vec2(3.3, 15.0)));
        vec3 frozen = color * vec3(0.78, 1.03, 1.26) + vec3(0.06, 0.23, 0.43) * streak;
        color = mix(color, frozen, clamp(glaze * (0.55 + 0.45 * flecks), 0.0, 1.0));
    }
    if (max(snow, slush) > 0.0)
    {
        float above = thermalrightFoliage(texture(coverageMap, uv - vec2(0.0, 4.5 / 1280.0)).g);
        float leafRim = foliage * (0.23 + 0.69 * (1.0 - above));
        float grip = coolCable * (0.09 + 0.31 * band) + leafRim * 0.72;
        float pile = smoothstep(0.28, 0.81, flecks);
        color = jungleWeatherSnowMaterial(color, pixel, snow * grip * pile * (1.0 - 0.53 * slush), day);
        vec3 melt = mix(vec3(0.19, 0.28, 0.36), vec3(0.39, 0.48, 0.53), day);
        color = mix(color, melt, clamp(slush * grip * (0.22 + 0.47 * pile), 0.0, 1.0));
    }
    return color;
}

vec3 thermalrightDaylight(vec3 color, vec2 uv, float cable, float depth, float glow)
{
    float day = jungleWeatherLight.x, clouds = jungleWeatherLight.y;
    float mist = jungleWeatherLight.z, flash = jungleWeatherLight.w;
    float sun = thermalrightWeatherDirection.y, twilight = thermalrightWeatherDirection.z;
    float night = 1.0 - smoothstep(0.06, 0.60, day);
    vec2 breeze = vec2(jungleWeatherMotion.w, thermalrightWeatherDirection.x) * jungleWeatherSurface.w;
    float t = sceneState.x;
    vec2 cloudUv = uv * vec2(4.2, 2.7) + vec2(0.57, 0.26) + t * (vec2(0.016, -0.008) - 0.034 * breeze);
    float cloudPatch = smoothstep(0.32, 0.68, noise(cloudUv));
    float direct = (1.0 - smoothstep(0.33, 0.96, clouds)) * smoothstep(0.15, 0.62, day);
    float shaft = exp(-2.2 * abs(uv.x - mix(0.13, 0.88, sun) + (uv.y - 0.5) * 0.28));
    float exposure = mix(0.34 + 0.34 * cable, 0.98, day) * (1.0 - 0.28 * clouds * day);
    exposure *= 1.0 - 0.12 * clouds * (1.0 - clouds) * cloudPatch;
    vec3 sky = mix(vec3(0.70, 0.94, 1.13), vec3(1.0), day);
    vec3 lowSun = mix(vec3(0.93, 1.03, 1.22), vec3(1.24, 0.89, 0.66), smoothstep(-0.62, 0.62, twilight));
    sky = mix(sky, lowSun, abs(twilight) * 0.48);
    vec3 lit = color * sky * (exposure + 0.24 * direct * shaft);
    // A trace of temperature-dependent local light remains on the cable when the room goes dark.
    vec3 filament = mix(vec3(0.10, 0.24, 0.35), vec3(0.40, 0.17, 0.067), sceneState.y);
    lit += night * filament * (0.16 * cable * sqrt(dot(max(color, 0.0), vec3(0.2126, 0.7152, 0.0722))) + 0.15 * glow);
    if (mist > 0.0)
    {
        float drift = noise(uv * vec2(4.0, 5.3) - t * (0.024 * breeze + vec2(0.016, 0.006)));
        float shelf = (uv.y - 0.75 + 0.24 * (drift - 0.5)) * 4.4;
        float spread = 0.26 + 0.64 * exp(-shelf * shelf);
        vec3 fogLight = mix(vec3(0.053, 0.087, 0.13), vec3(0.32, 0.42, 0.49), day);
        lit = mix(lit, fogLight, mist * spread * (0.23 + 0.58 * depth));
    }
    lit += flash * (0.22 + 0.27 * cable + 0.28 * glow) * color * vec3(0.72, 0.91, 1.14);
    return lit;
}

vec3 thermalrightPrecipitation(vec3 color, vec2 pixel, float cable, float depth)
{
    float rain = jungleWeatherMotion.x, snow = jungleWeatherMotion.y, hail = jungleWeatherMotion.z;
    if (max(max(rain, snow), hail) <= 0.0) return color;

    float day = jungleWeatherLight.x;
    float gust = jungleWeatherSurface.w;
    float windZ = thermalrightWeatherDirection.x;
    float wind = gust * (jungleWeatherMotion.w + 0.17 * windZ);
    float t = sceneState.x;
    vec2 background = pixel + vec2(37.0 + 26.0 * windZ * gust, 19.0);
    float behind = depth * (0.76 + 0.24 * windZ * gust);
    float near = 0.67 - 0.31 * cable;
    if (rain > 0.0)
    {
        float fine = smoothstep(0.02, 0.18, rain) * (1.0 - smoothstep(0.25, 0.51, rain));
        float lines = 0.43 * behind * jungleRainLayer(background, t, rain, wind, false)
                    + 0.65 * near * jungleRainLayer(pixel, t, rain, wind, true);
        vec3 waterLight = mix(vec3(0.27, 0.46, 0.64), vec3(0.68, 0.80, 0.92), day);
        float frozen = jungleWeatherIceAndAir.x * (1.0 - smoothstep(-2.5, 2.0, jungleWeatherIceAndAir.y));
        waterLight = mix(waterLight, vec3(0.53, 0.83, 0.99), 0.70 * frozen);
        color = mix(color, max(color, waterLight), lines * (1.0 + 0.31 * fine) * (1.0 - 0.29 * hail));
    }
    if (snow > 0.0)
    {
        float wet = max(smoothstep(0.0, 0.50, rain), jungleWeatherSurface.z);
        float dots = 0.54 * behind * jungleSnowLayer(background, t, snow, wind, wet, false)
                    + 0.93 * near * jungleSnowLayer(pixel, t, snow, wind, wet, true);
        vec3 flakes = mix(vec3(0.60, 0.76, 0.93), vec3(0.88, 0.94, 0.99), day);
        color = mix(color, max(color, flakes), dots * (1.0 - 0.13 * wet));
    }
    if (hail > 0.0)
    {
        float pellets = jungleHailLayer(pixel, t, hail, wind);
        vec3 frozen = mix(vec3(0.53, 0.72, 0.95), vec3(0.79, 0.90, 1.0), day);
        color = mix(color, max(color, frozen), (0.51 * near + 0.36 * behind) * pellets);
    }
    return color;
}

vec3 applyThermalrightWeather(vec3 color, vec4 front, vec3 mask, vec2 uv, vec2 pixel)
{
    float foliage = thermalrightFoliage(mask.g);
    float path = 1.0 - smoothstep(0.12, 0.265, abs(uv.x - thermalrightCablePath(uv.y)));
    float cable = path * smoothstep(0.27, 0.91, front.a) * (1.0 - 0.76 * foliage);
    float depth = 1.0 - 0.81 * smoothstep(0.12, 0.76, front.a);
    color = thermalrightSurface(color, uv, pixel, cable, foliage, sceneState.y);
    color = thermalrightDaylight(color, uv, cable, depth, mask.b);
    return thermalrightPrecipitation(color, pixel, cable, depth);
}
