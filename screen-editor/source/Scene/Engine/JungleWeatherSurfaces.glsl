// Jungle materials use the native 960 x 480 plate, with +y pointing down.
// The authored dry textures keep the material masks stable as daylight changes.
const vec2 jungleWeatherPlateSize = vec2(960.0, 480.0);

float jungleWeatherGrain(vec2 cell)
{
    vec3 p = fract(vec3(cell.xyx) * vec3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yzx + 33.33);
    return fract((p.x + p.y) * p.z);
}

float jungleWeatherMottle(vec2 point)
{
    vec2 cell = floor(point);
    vec2 f = fract(point);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(jungleWeatherGrain(cell), jungleWeatherGrain(cell + vec2(1, 0)), f.x),
               mix(jungleWeatherGrain(cell + vec2(0, 1)), jungleWeatherGrain(cell + 1.0), f.x), f.y);
}

vec3 jungleWeatherDryTexel(ivec2 point)
{
    ivec2 texel = clamp(point, ivec2(0), ivec2(jungleWeatherPlateSize) - 1);
    vec4 front = texelFetch(frontLayer, texel, 0);
    return mix(texelFetch(texture0, texel, 0).rgb, front.rgb, front.a * frontGain);
}

float jungleWeatherGreens(vec3 srgb)
{
    return smoothstep(0.025, 0.16, srgb.g - srgb.b)
         * smoothstep(-0.055, 0.055, srgb.g - srgb.r)
         * smoothstep(0.08, 0.27, srgb.g);
}

float jungleWeatherDropletGlint(vec2 point)
{
    vec2 cell = floor(point / 12.0);
    float seed = jungleWeatherGrain(cell);
    if (seed < 0.60) return 0.0;
    vec2 center = 12.0 * cell + 3.0 + 6.0 * vec2(
        jungleWeatherGrain(cell + 19.0), jungleWeatherGrain(cell - 27.0));
    float radius = mix(1.4, 2.5, seed);
    vec2 drop = (point - center) / vec2(radius, 1.23 * radius);
    float shell = 1.0 - smoothstep(0.42, 0.92, length(drop + vec2(0.22, 0.31)));
    float body = 1.0 - smoothstep(0.65, 1.12, length(drop));
    return body * shell * smoothstep(0.60, 0.92, seed);
}

vec3 jungleWeatherWetMaterial(vec3 color, float amount, float glint, float daylight)
{
    vec3 sky = mix(vec3(0.25, 0.58, 0.88), vec3(0.60, 0.79, 0.97), daylight);
    return color * (1.0 - 0.29 * amount) + sky * (amount * glint * mix(1.55, 1.0, daylight));
}

vec3 jungleWeatherSnowMaterial(vec3 color, vec2 point, float amount, float daylight)
{
    float grains = jungleWeatherMottle(point / 1.85);
    // Snow reflects more of the remaining light than the leaves under it.
    // The ambient lighting pass still sets its actual brightness.
    vec3 snow = mix(vec3(0.64, 0.77, 0.91), vec3(0.73, 0.80, 0.88), daylight);
    return mix(color, snow * mix(0.73, 1.16, grains), clamp(1.62 * amount, 0.0, 0.94));
}

vec3 applyJungleWeatherSurfaces(vec3 color, vec2 uv, vec3 coverage, float wetness,
    float snowCover, float slush, float daylight, float ice)
{
    if (max(max(wetness, snowCover), max(slush, ice)) <= 0.0 || coverage.r > 0.0)
        return color;

    vec2 point = uv * jungleWeatherPlateSize;
    float leftVegetation = 1.0 - smoothstep(425.0, 451.0, point.x);
    if (leftVegetation == 0.0 && max(wetness, ice) <= 0.0) return color;

    float greens = leftVegetation > 0.0 ? jungleWeatherGreens(jungleWeatherDryTexel(ivec2(point))) : 0.0;
    float patch = jungleWeatherMottle(point / vec2(13.0, 8.0));

    if (max(wetness, ice) > 0.0)
    {
        // The exposed metal rim is a rounded rectangle outside chamber coverage.
        vec2 corner = abs(point - vec2(689.0, 237.0)) - vec2(185.0, 168.0);
        float rimDistance = length(max(corner, 0.0)) + min(max(corner.x, corner.y), 0.0) - 51.0;
        float rim = smoothstep(-20.0, -13.0, rimDistance) * (1.0 - smoothstep(-1.0, 2.0, rimDistance));
        float glancing = 1.0 - smoothstep(0.0, 8.0, abs(rimDistance + 5.0));
        float plant = greens * leftVegetation;
        float ribs = smoothstep(105.0, 123.0, point.x) * (1.0 - smoothstep(218.0, 245.0, point.x));
        float ribGlint = ribs * (1.0 - plant) * smoothstep(0.21, 0.64, dot(color, vec3(0.2126, 0.7152, 0.0722)));
        float rivulets = jungleWeatherMottle(point / vec2(4.2, 44.0));
        float runoff = smoothstep(0.50, 0.85, rivulets) * smoothstep(0.32, 0.82, wetness);
        float sheen = glancing * rim * mix(0.08, 0.28, patch) + plant * patch * 0.11;
        sheen += runoff * (0.24 * rim + 0.39 * ribGlint);
        float drops = jungleWeatherDropletGlint(point) * (0.44 * plant + 0.64 * rim + 0.30 * ribGlint);
        float wetFilm = max(plant, max(0.66 * rim, 0.65 * ribGlint));
        float retained = wetness * smoothstep(0.0, mix(0.30, 0.62, patch), wetness);
        color = jungleWeatherWetMaterial(color, retained * wetFilm, sheen + drops, daylight);

        if (ice > 0.0)
        {
            float crust = ice * (0.84 * rim * glancing + 0.35 * plant * patch);
            float grain = jungleWeatherMottle(point / vec2(3.0, 8.0));
            vec3 frozenFilm = color * vec3(0.79, 1.01, 1.19) + vec3(0.10, 0.25, 0.42) * grain;
            color = mix(color, frozenFilm, crust);
        }
    }

    if (snowCover > 0.0 && greens > 0.0)
    {
        float aboveNear = jungleWeatherGreens(jungleWeatherDryTexel(ivec2(point) - ivec2(0, 4)));
        float aboveFar = jungleWeatherGreens(jungleWeatherDryTexel(ivec2(point) - ivec2(0, 7)));
        float above = mix(aboveNear, min(aboveNear, aboveFar), 0.55);
        float crest = smoothstep(-0.05, 0.52, greens - above);
        float branching = mix(0.53, 1.0, smoothstep(0.23, 0.75, patch));
        float bank = mix(crest, 1.0, smoothstep(0.35, 0.88, patch) * 0.23);
        float cap = snowCover * greens * bank * branching * leftVegetation;
        color = jungleWeatherSnowMaterial(color, point, 1.10 * cap, daylight);
    }

    if (slush > 0.0 && point.y > 421.0 && point.x > 192.0 && point.x < 450.0)
    {
        // The ground below the radiator and under the vine catches the melt.
        float lowGround = smoothstep(421.0, 466.0, point.y + 12.0 * (patch - 0.5));
        float bank = smoothstep(192.0, 235.0, point.x) * leftVegetation;
        float grit = jungleWeatherMottle(point / vec2(5.5, 3.0));
        float melt = slush * lowGround * bank;
        float islands = smoothstep(0.29, 0.73, patch + 0.25 * grit) * (1.0 - 0.63 * greens);
        vec3 dirtyIce = mix(vec3(0.062, 0.100, 0.134), vec3(0.25, 0.28, 0.27), daylight);
        color = mix(color * (1.0 - 0.20 * melt), dirtyIce * mix(0.69, 1.31, grit),
            0.72 * melt * islands);
    }
    return color;
}

vec3 applyJungleWeatherLeaf(vec3 color, vec2 uv, vec2 leafUv, float wetness,
    float snowCover, float daylight, float ice)
{
    if (max(max(wetness, snowCover), ice) <= 0.0) return color;

    // uv is the undeformed source position, so glints and snow follow blade sway.
    vec2 home = uv * jungleWeatherPlateSize;
    float patch = jungleWeatherMottle(home / vec2(11.0, 6.0));
    if (wetness > 0.0)
    {
        float retained = wetness * smoothstep(0.0, mix(0.24, 0.65, patch), wetness);
        float upper = 1.0 - smoothstep(0.15, 0.80, leafUv.y);
        float sheen = upper * mix(0.015, 0.13, patch) + 0.43 * jungleWeatherDropletGlint(home);
        color = jungleWeatherWetMaterial(color, retained, sheen, daylight);
    }

    if (ice > 0.0)
    {
        float glaze = ice * patch * (1.0 - smoothstep(0.21, 0.86, leafUv.y));
        color = mix(color, color * vec3(0.80, 0.98, 1.24) + vec3(0.088, 0.18, 0.27), 0.65 * glaze);
    }

    if (snowCover > 0.0)
    {
        // Probe alpha in the lower layer of frontLayer, where the moving blades live.
        // The source-pixel probe finds the upward-facing cutout edge on curved leaves.
        ivec2 atlas = ivec2(clamp(home, vec2(0), jungleWeatherPlateSize - 1.0));
        int bladeRow = int(jungleWeatherPlateSize.y);
        float nearAlpha = texelFetch(frontLayer, ivec2(atlas.x, bladeRow + max(0, atlas.y - 4)), 0).a;
        float farAlpha = texelFetch(frontLayer, ivec2(atlas.x, bladeRow + max(0, atlas.y - 7)), 0).a;
        float edge = 1.0 - mix(nearAlpha, min(nearAlpha, farAlpha), 0.60);
        float upperHalf = 1.0 - smoothstep(0.33, 0.83, leafUv.y);
        float brokenCap = smoothstep(0.18, 0.70, patch);
        float cap = snowCover * brokenCap * upperHalf * (0.84 * edge + 0.16 * brokenCap);
        color = jungleWeatherSnowMaterial(color, home, cap, daylight);
    }
    return color;
}

// This is the outside of the window, in front of both the coolant and the CPU lid.
// The moving foliage is composited above it. All positions are on the authored plate.
vec3 applyJungleWeatherGlass(vec3 color, vec2 point, float chamberCoverage)
{
    float rain = jungleWeatherMotion.x;
    float wetness = jungleWeatherSurface.x;
    float cover = jungleWeatherSurface.y;
    float ice = jungleWeatherIceAndAir.x;
    if (max(max(rain, wetness), max(cover, ice)) <= 0.0 ||
        point.x < 449.0 || point.x > 948.0 || point.y < 14.0 || point.y > 466.0)
        return color;

    vec2 corner = abs(point - vec2(689.0, 237.0)) - vec2(185.0, 168.0);
    float edge = length(max(corner, 0.0)) + min(max(corner.x, corner.y), 0.0) - 51.0;
    float glass = (1.0 - smoothstep(-13.0, -2.0, edge)) * smoothstep(0.02, 0.67, chamberCoverage);
    float lip = smoothstep(-30.0, -15.0, edge) * (1.0 - smoothstep(-3.0, 7.0, edge));
    float up = 1.0 - smoothstep(54.0, 211.0, point.y);
    float day = jungleWeatherLight.x;

    // The center takes heat from the CPU, while the top and side edges stay exposed.
    // Render heat is already smoothed by the scene; the outdoor input is the same
    // observation used for precipitation and exterior surfaces.
    vec2 fromLid = (point - vec2(694.0, 249.0)) / vec2(233.0, 205.0);
    float warmth = smoothstep(0.31, 0.94, sceneState.y) * (1.0 - smoothstep(0.12, 1.12, length(fromLid)));
    float belowFreezing = 1.0 - smoothstep(-4.0, 2.0, jungleWeatherIceAndAir.y);
    float melt = clamp(warmth * mix(1.28, 0.78, belowFreezing), 0.0, 1.0);
    float frozen = max(ice * max(0.80 * lip, (0.27 + 0.23 * up) * glass),
        cover * (0.90 * up * lip + 0.33 * up * glass));
    if (frozen > 0.0)
    {
        float bank = jungleWeatherMottle(point / vec2(19.0, 8.0));
        float grain = jungleWeatherMottle(point / vec2(3.7, 2.2));
        float crust = smoothstep(0.31, 0.84, 0.60 * bank + 0.40 * grain + 0.26 * lip);
        float frost = clamp(1.35 * frozen * crust * (1.0 - 0.89 * melt), 0.0, 0.76);
        vec3 frostTint = mix(vec3(0.23, 0.41, 0.62), vec3(0.60, 0.73, 0.88), day);
        color = mix(color, max(0.66 * color, frostTint * mix(0.53, 1.0, grain)), frost);
    }

    float liquid = max(rain * (1.0 - 0.56 * ice), 0.22 * wetness) + 0.28 * cover * melt;
    if (liquid <= 0.0 || glass <= 0.0) return color;

    float time = sceneState.x;
    float wind = jungleWeatherMotion.w * jungleWeatherSurface.w;
    float shower = smoothstep(0.22, 0.78, rain);
    // Each lane has a fixed seed and a soft-tailed track. A head enters above the
    // rim and wraps below it, keeping the track continuous through the viewport.
    float lane = floor(point.x / 16.0);
    vec2 key = vec2(lane, 622.0);
    float seed = jungleWeatherGrain(key);
    float route = jungleWeatherGrain(key + 43.0);
    float speed = mix(25.0, 83.0, shower) * mix(0.64, 1.30, route);
    const float trackLength = 680.0;
    float falling = mod(time * speed + trackLength * jungleWeatherGrain(key - 17.0), trackLength) - 80.0;
    float trail = mix(18.0, 68.0, shower) * mix(0.62, 1.20, seed);
    float tail = (falling - point.y) / trail;
    float sway = wind * 2.4 * sin(0.014 * point.y + 6.28319 * route);
    float center = lane * 16.0 + mix(4.0, 12.0, route) + sway;
    if (sceneState.z > 0.5)
        center += 0.55 * sin(0.12 * point.y + 16.0 * seed);
    float tangent = point.x - center;
    float active = smoothstep(seed * 0.85, seed * 0.85 + 0.18, liquid);
    float streak = smoothstep(-0.045, 0.0, tail) * (1.0 - smoothstep(0.08, 1.0, tail));
    float head = 1.0 - smoothstep(1.1, 3.9, abs(falling - point.y));
    float width = mix(0.86, 1.93, head) * mix(0.78, 1.16, shower);
    float drop = (1.0 - smoothstep(0.10, width + 0.55, abs(tangent))) * max(streak, head * 0.90);
    float highlight = (1.0 - smoothstep(0.22, 1.24, abs(tangent + 0.57))) * max(0.53 * streak, head);
    vec3 sky = mix(vec3(0.34, 0.54, 0.78), vec3(0.66, 0.80, 0.99), day);
    float presence = glass * active * (0.64 + 0.36 * shower);
    float beads = jungleWeatherDropletGlint(point) * wetness * (0.20 + 0.44 * up) * (1.0 - 0.50 * melt);
    return color * (1.0 - 0.27 * drop * presence) + sky * (0.82 * highlight * presence + 0.30 * beads * glass);
}
