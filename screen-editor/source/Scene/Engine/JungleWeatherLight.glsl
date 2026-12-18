vec3 jungleNightLamp(vec2 pixel, vec2 center, vec3 tint, float exposed, float material)
{
    vec2 offset = pixel - center;
    float lensDistance = length(offset * vec2(0.75, 1.22));
    float lens = 1.0 - smoothstep(0.6, 2.25, lensDistance);
    float halo = 1.0 - smoothstep(1.0, 10.0, lensDistance);
    // The closest metal face picks up light to the left of the contact.
    float reflectionDistance = length((offset + vec2(8.0, 0.0)) * vec2(0.66, 1.0));
    float reflection = 1.0 - smoothstep(2.0, 23.0, reflectionDistance);
    return tint * (exposed * (0.54 * lens + 0.039 * halo * halo)
                 + 0.090 * reflection * reflection * material);
}

vec3 jungleNightChamberLight(vec3 color, vec2 pixel, vec2 uv, float metal, float heat)
{
    float inside = texture(coverageMap, uv).r;
    vec2 position = (pixel - chamber.xy) / chamber.zw;
    vec2 upper = position - vec2(0.09, 0.13);
    vec2 lower = position - vec2(0.91, 0.87);

    // Recessed emitters illuminate the opposite facets through the water and glass.
    float upperPool = 1.0 - smoothstep(0.06, 1.0, length(upper * vec2(0.92, 1.06)));
    float lowerPool = 1.0 - smoothstep(0.06, 1.0, length(lower * vec2(0.84, 1.14)));
    float upperRim = 1.0 - smoothstep(0.02, 0.22, length(upper * vec2(0.94, 1.44)));
    float lowerRim = 1.0 - smoothstep(0.02, 0.22, length(lower * vec2(0.88, 1.52)));
    vec3 upperTint = mix(vec3(0.75, 0.89, 1.0), vec3(1.0, 0.82, 0.65), heat);
    vec3 lowerTint = mix(vec3(0.69, 0.88, 1.0), vec3(1.0, 0.78, 0.61), heat);
    vec3 diffuse = 1.12 * upperPool * upperTint + 1.17 * lowerPool * lowerTint;
    vec3 reflections = (0.13 * upperRim * upperTint + 0.15 * lowerRim * lowerTint) * metal;
    return inside * (color * diffuse + reflections);
}

// Include after the scene helpers. UV addresses the original top-left scene plate.
// The caller skips this pass when live weather is disabled or unavailable.
vec3 applyJungleWeatherLight(vec3 color, vec2 uv, float daylight, float cloudCover,
                            float fog, float thunderFlash)
{
    float day = clamp(daylight, 0.0, 1.0);
    float clouds = clamp(cloudCover, 0.0, 1.0);
    float mist = clamp(fog, 0.0, 1.0);
    float flash = clamp(thunderFlash, 0.0, 1.0);
    float time = sceneState.x;
    float heat = zoneIntensity.b;

    float blueHour = smoothstep(0.0, 0.21, day);
    float sunUp = smoothstep(0.21, 0.59, day);
    float highSun = smoothstep(0.54, 0.96, day);
    float lowSun = sunUp * (1.0 - highSun);
    float night = 1.0 - smoothstep(0.06, 0.58, day);
    float overcast = smoothstep(0.26, 0.91, clouds);
    float diffuseDay = day * (2.0 - day);
    vec3 optics = opticsAt(uv);
    vec3 board = vec3(0.0);
    if (night > 0.0 && sceneState.w > 2.5)
        board = texture(opticsMap, opticsLayerUv(uv, 0.5)).rgb;

    vec3 sky = mix(vec3(0.082, 0.15, 0.26), vec3(0.22, 0.36, 0.58), blueHour);
    sky = mix(sky, vec3(0.58, 0.53, 0.48), sunUp);
    sky = mix(sky, vec3(0.69, 0.73, 0.75), highSun);
    vec3 diffuseSky = mix(vec3(0.077, 0.15, 0.28), vec3(0.52, 0.70, 0.89), diffuseDay);
    sky = mix(sky, diffuseSky, overcast * 0.98);

    // A moving projection on the scene plate gives broken clouds spatial contrast.
    float shadow = smoothstep(0.12, 0.40, clouds) * (1.0 - smoothstep(0.71, 0.99, clouds));
    float skyBreak = 1.0;
    if (shadow > 0.0 && sunUp > 0.0)
    {
        vec2 cloudUv = uv * vec2(3.45, 2.45) + vec2(-0.022, 0.013) * time;
        float opening = 0.76 * noise(cloudUv) + 0.24 * noise(cloudUv * 2.1 + vec2(4.3, 2.6));
        float cloudFront = 0.48 + 0.22 * sin(0.047 * time);
        float veil = smoothstep(-0.17, 0.16, uv.x + 0.21 * uv.y - cloudFront);
        opening = mix(opening, 1.0 - veil, 0.39);
        skyBreak = smoothstep(0.38, 0.61, opening);
    }
    float shade = shadow * (1.0 - skyBreak) * sunUp;
    float direct = (1.0 - overcast) * mix(1.0, mix(0.07, 1.22, skyBreak), shadow);
    float fromAbove = 1.0 - smoothstep(0.07, 1.13, uv.y + 0.22 * (1.0 - uv.x));
    // A broad diagonal patch of sunlight catches the ram, rim and upper leaves.
    float sunPatch = 1.0 - smoothstep(0.06, 0.42, abs(uv.x - 0.27 - 0.71 * uv.y));
    float reach = mix(0.18, 0.64, fromAbove) + 0.46 * sunPatch;
    sky *= mix(vec3(1.0), vec3(0.62, 0.76, 0.93), shade);
    vec3 sun = highSun * vec3(0.83, 0.60, 0.31) + lowSun * vec3(0.82, 0.31, 0.071);
    sky += sun * direct * reach * (1.0 - 0.78 * mist);

    float luma = dot(color, vec3(0.2126, 0.7152, 0.0722));
    float metal = smoothstep(0.28, 0.86, optics.g);
    float paintDetail = smoothstep(0.02, 0.30, luma);
    float bakedWarmth = smoothstep(0.01, 0.20, color.r - color.b);
    float diffuse = overcast * (0.13 + 0.38 * metal + 0.24 * bakedWarmth);
    vec3 daylightColor = mix(color, vec3(luma), diffuse);
    vec3 lit = daylightColor * sky;
    lit += vec3(0.63, 0.81, 1.0) * (0.017 * overcast * diffuseDay * (1.0 - paintDetail));

    // Keep the existing animated traces legible. The optics map bounds the separate
    // warm receiver on the CPU lid and the upper chamber lip.
    vec2 coreUv = (uv - vec2(0.719, 0.40)) * vec2(1.0, 0.59);
    float cpuPool = 1.0 - smoothstep(0.035, 0.185, length(coreUv));
    vec2 lipUv = (uv - vec2(0.808, 0.13)) * vec2(0.78, 1.23);
    float lipPool = 1.0 - smoothstep(0.018, 0.155, length(lipUv));
    float cpuReceiver = metal * max(0.62 * cpuPool, lipPool);
    float traceReceiver = clamp(0.64 * board.r * coreGain + 0.44 * board.b * haloGain, 0.0, 1.0);
    vec3 localCpu = mix(vec3(0.57, 0.34, 0.15), vec3(0.71, 0.28, 0.10), heat);
    vec3 localBoard = mix(vec3(0.10, 0.35, 0.54), vec3(0.53, 0.20, 0.16), heat);
    lit += night * (color * (cpuReceiver * localCpu + traceReceiver * localBoard)
                 + 0.019 * traceReceiver * localBoard);

    // Preserve the chroma of existing incandescent and cold water features.
    float warmth = smoothstep(0.018, 0.28, color.r - color.b);
    float cold = zoneIntensity.r * smoothstep(0.015, 0.20, color.b - color.r);
    float thermal = max(heat * warmth, cold);
    lit = mix(lit, color * max(sky, vec3(0.72)), thermal * (0.31 + 0.43 * night));

    float lampPower = 1.0 - smoothstep(0.07, 0.32, day);
    if (lampPower > 0.0 && sceneState.w > 2.5 && uv.x > 0.065 && uv.x < 0.46 && uv.y > 0.045 && uv.y < 0.94)
    {
        ivec2 plateSize = textureSize(texture0, 0);
        vec2 pixel = uv * vec2(plateSize);
        ivec2 texel = ivec2(pixel);
        float foreground = texelFetch(frontLayer, texel, 0).a * frontGain;
        float exposed = 1.0 - smoothstep(0.12, 0.72, foreground);
        float detail = sqrt(max(luma, 0.0));
        float material = detail * (0.62 + 0.38 * traceReceiver);
        // Two power-stage contacts and a smaller indicator on the exposed PCB.
        vec3 lamps = jungleNightLamp(pixel, vec2(300.5, 159.5), vec3(1.0, 0.36, 0.073), exposed, material);
        lamps += jungleNightLamp(pixel, vec2(300.5, 279.5), vec3(0.82, 0.31, 0.061), exposed, material);
        lamps += jungleNightLamp(pixel, vec2(407.5, 267.5), vec3(0.68, 0.25, 0.052), exposed, material);

        // The measured receivers in the light atlas pick out fins and metal edges.
        float backReceiver = 1.0 - texelFetch(lightAtlas, texel, 0).a;
        float frontReceiver = 1.0 - texelFetch(lightAtlas, texel + ivec2(0, plateSize.y), 0).a;
        float receiver = mix(backReceiver, frontReceiver, foreground);
        float fins = 1.0 - smoothstep(0.07, 1.0, length((pixel - vec2(207.0, 207.0)) / vec2(148.0, 185.0)));
        float vrm = 1.0 - smoothstep(0.08, 1.0, length((pixel - vec2(290.0, 237.0)) / vec2(80.0, 164.0)));
        float pcb = 1.0 - smoothstep(0.09, 1.0, length((pixel - vec2(374.0, 240.0)) / vec2(110.0, 173.0)));
        float metalBounce = detail * (0.93 * fins * (0.28 + 0.72 * receiver)
                                    + 0.54 * vrm * (0.42 + 0.58 * receiver));
        float boardBounce = pcb * (0.19 * traceReceiver + 0.26 * detail * (0.36 + 0.64 * receiver));
        vec3 bounce = vec3(1.0, 0.59, 0.25) * (metalBounce + boardBounce)
                    * (1.0 - smoothstep(0.41, 0.46, uv.x));
        vec3 boardWithBounce = lit + (lamps + bounce) * lampPower;
        float highlight = max(boardWithBounce.r, max(boardWithBounce.g, boardWithBounce.b));
        float headroom = 1.0 - smoothstep(0.68, 0.96, highlight);
        lamps += bounce * (1.0 + 0.39 * headroom);
        lit += lamps * lampPower * (1.0 - 0.28 * mist);
    }
    if (lampPower > 0.0 && uv.x > 0.47)
    {
        vec3 chamberLight = jungleNightChamberLight(color, uv * vec2(textureSize(texture0, 0)), uv, metal, heat)
                          * lampPower * (1.0 - 0.12 * mist);
        // Leave red-channel headroom where the hot surfaces already glow on their own.
        float hotScale = min(0.80, max(0.935 - lit.r, 0.0) / max(chamberLight.r, 0.001));
        lit += chamberLight * mix(1.0, hotScale, smoothstep(0.55, 1.0, heat));
    }

    // Fog collects along the lower, deeper parts of the scene. The chrome rim
    // and nearby leaves retain their texture, including at maximum fog.
    if (mist > 0.0)
    {
        float drift = noise(uv * vec2(3.6, 6.0) + vec2(-0.041, 0.016) * time);
        float fogHeight = (uv.y - 0.71 + 0.26 * (drift - 0.5)) * 4.6;
        float upperHeight = (uv.y - 0.44 + 0.13 * (drift - 0.5)) * 11.0;
        float shelf = exp(-fogHeight * fogHeight) + 0.23 * exp(-upperHeight * upperHeight);
        float depth = max(0.64 * optics.r, 0.86 * (1.0 - smoothstep(0.24, 0.63, uv.x)));
        float scatter = mist * (0.14 + 0.71 * shelf) * depth * (1.0 - 0.57 * metal);
        vec3 mistColor = mix(vec3(0.047, 0.092, 0.16), vec3(0.37, 0.48, 0.55), diffuseDay);
        lit = mix(lit, mistColor, scatter);
    }

    // An instantaneous input from the caller lifts lit faces and metal glints.
    // There is no additive white floor across the black environment.
    float flashReceiver = (0.61 + 0.39 * metal) * (0.38 + 0.62 * fromAbove);
    lit += color * vec3(0.33, 0.50, 0.78) * flash * flashReceiver * (1.0 - 0.43 * day);
    return lit;
}
