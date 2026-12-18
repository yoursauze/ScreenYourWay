// Native Jungle coordinates keep thickness and anti-aliasing consistent at 960 x 480.
vec2 jungleWeatherCell(vec2 pixel, vec2 pitch, float seconds, float speed, float lean,
                      float lifetime, vec2 offset, out vec3 seed, out float visibility)
{
    const float rows = 128.0;
    float fall = mod(seconds, rows * pitch.y / speed) * speed;
    vec2 track = pixel + offset - vec2(0.0, fall);
    float row = mod(floor(track.y / pitch.y), rows);
    float age = fract(mod(seconds, rows * lifetime) / lifetime + fract((row + offset.y) * 0.61803399));
    // Each falling row has its own short sideways drift and fades at the reset.
    // Changing the wind adjusts that bounded drift even after hours of scene time.
    float travel = lean * speed * lifetime;
    track.x -= travel * (age - 0.5);
    float ends = smoothstep(0.0, 0.14, age) * (1.0 - smoothstep(0.86, 1.0, age));
    visibility = mix(1.0, ends, smoothstep(0.3, 2.2, abs(travel)));
    vec2 tiled = track / pitch;
    vec2 key = mod(floor(tiled), rows) + offset;
    vec3 random = fract(vec3(key.xyx) * vec3(0.1031, 0.1030, 0.0973));
    random += dot(random, random.yxz + 33.33);
    seed = fract((random.xxy + random.yzz) * random.zyx);
    // Leave room around each jittered centre for its whole antialiased profile.
    vec2 delta = (fract(tiled) - 0.5 - (seed.xy - 0.5) * vec2(0.60, 0.43)) * pitch;
    delta.x -= lean * delta.y;
    return delta;
}

float jungleWeatherPopulation(float seed, float amount, float coverage)
{
    return smoothstep(seed, seed + 0.13, amount * coverage);
}

float jungleRainLayer(vec2 pixel, float seconds, float amount, float wind, bool nearLayer)
{
    vec3 seed;
    float visibility;
    float shower = smoothstep(0.14, 0.72, amount);
    float lean = wind * mix(0.24, nearLayer ? 1.27 : 0.88, shower);
    vec2 delta = jungleWeatherCell(pixel, nearLayer ? vec2(35.0, 60.0) : vec2(20.0, 36.0),
        seconds, nearLayer ? 260.0 : 172.0, lean,
        nearLayer ? 0.39 : 0.51, nearLayer ? vec2(19.0, 31.0) : vec2(3.0, 7.0), seed, visibility);
    float fineRain = 0.14 * smoothstep(0.035, 0.19, amount) * (1.0 - shower);
    float density = jungleWeatherPopulation(seed.z, amount + fineRain, nearLayer ? 0.82 : 0.72) * visibility;
    if (density <= 0.0) return 0.0;

    float lengthPx = mix(nearLayer ? 6.5 : 4.0, nearLayer ? 27.0 : 15.0, shower) * (0.68 + 0.32 * seed.y);
    float along = clamp(delta.y / lengthPx + 0.5, 0.0, 1.0);
    float coreWidth = mix(nearLayer ? 0.54 : 0.38, nearLayer ? 0.99 : 0.69, shower) * (0.69 + 0.31 * along);
    float side = 1.0 - smoothstep(coreWidth * 0.35, coreWidth + 0.55, abs(delta.x));
    float tip = 1.0 - smoothstep(0.5 * lengthPx - 0.6, 0.5 * lengthPx + 0.8, abs(delta.y));
    return side * tip * mix(0.26, 1.0, along) * density * (0.54 + 0.46 * seed.x);
}

float jungleSnowLayer(vec2 pixel, float seconds, float amount, float wind, float wet, bool nearLayer)
{
    vec3 seed;
    float visibility;
    vec2 delta = jungleWeatherCell(pixel, nearLayer ? vec2(57.0, 58.0) : vec2(39.0, 41.0),
        seconds, nearLayer ? 44.0 : 29.0, wind * (nearLayer ? 1.17 : 0.83),
        nearLayer ? 0.96 : 0.87, nearLayer ? vec2(41.0, 29.0) : vec2(13.0, 17.0), seed, visibility);
    float density = jungleWeatherPopulation(seed.z, amount, nearLayer ? 0.84 : 0.79) * visibility;
    if (density <= 0.0) return 0.0;

    float sway = mod(seconds, 8.0) * (nearLayer ? 2.35619449 : 1.57079633);
    delta.x -= sin(sway + 6.28318531 * seed.y) * (nearLayer ? 3.5 : 2.1) * mix(1.0, 0.33, wet);
    delta.y += 0.48 * cos(sway + 6.28318531 * seed.x) * (1.0 - wet);
    float gust = smoothstep(0.30, 0.80, abs(wind));
    float radius = (nearLayer ? mix(1.4, 3.15, seed.x) : mix(0.78, 1.52, seed.x)) * mix(1.0, 0.78, wet);
    float distanceToCore = length(delta * vec2(1.0, mix(0.95 + 0.38 * seed.y, 0.58, wet)));
    float core = 1.0 - smoothstep(radius * 0.28, radius + 0.67, distanceToCore);
    float sparkle = mix(0.52, 1.0, seed.y);
    // Nearby flakes pick up a short trail at the height of a gust. Its axis follows
    // the same slanted track as the flake instead of painting fixed diagonals.
    float trail = 0.0;
    if (nearLayer && gust > 0.0)
    {
        float lengthPx = mix(3.4, 10.3, gust) * mix(0.64, 1.0, seed.y);
        float shoulder = 1.0 - smoothstep(0.58 * radius, radius + 0.55, abs(delta.x));
        trail = shoulder * smoothstep(-lengthPx, -0.7, delta.y) * (1.0 - smoothstep(-1.4, 0.1, delta.y));
    }
    return max(core, 0.66 * trail * gust) * density * sparkle;
}

float jungleHailLayer(vec2 pixel, float seconds, float amount, float wind)
{
    vec3 seed;
    float visibility;
    vec2 delta = jungleWeatherCell(pixel, vec2(49.0, 58.0), seconds, 310.0, wind * 0.49,
        0.44, vec2(31.0, 47.0), seed, visibility);
    float density = jungleWeatherPopulation(seed.z, amount, 0.80) * visibility;
    if (density <= 0.0) return 0.0;

    float radius = mix(1.5, 3.15, seed.x);
    vec2 shape = abs(vec2(delta.x + delta.y * (seed.y - 0.5), delta.y));
    float facet = max(max(shape.x, shape.y * 0.86), dot(shape, vec2(0.72, 0.75)));
    float pellet = 1.0 - smoothstep(radius * 0.78, radius + 0.55, facet);
    float glint = 1.0 - smoothstep(0.22, radius, length(delta + vec2(0.49, 0.56)));
    float trail = (1.0 - smoothstep(0.19, 1.18, abs(delta.x))) *
        smoothstep(-radius * 3.4, -radius * 0.55, delta.y) * (1.0 - smoothstep(-radius, 0.0, delta.y));
    return density * (pellet * (0.65 + 0.35 * glint) + trail * 0.37);
}

vec3 applyJungleWeatherParticles(vec3 color, vec2 uv, float seconds, float rain, float snow,
                                float hail, float windX, float windStrength, float daylight)
{
    if (max(max(rain, snow), hail) <= 0.0) return color;

    vec2 pixel = uv * vec2(960.0, 480.0);
    float wind = windX * windStrength;
    float localLight = smoothstep(0.025, 0.32, dot(color, vec3(0.2126, 0.7152, 0.0722)));
    // Leave softer particles in front of the CPU block and the lower-left readouts.
    float block = smoothstep(525.0, 600.0, pixel.x) * (1.0 - smoothstep(820.0, 905.0, pixel.x))
        * smoothstep(75.0, 140.0, pixel.y) * (1.0 - smoothstep(355.0, 438.0, pixel.y));
    float readouts = (1.0 - smoothstep(165.0, 205.0, pixel.x)) * smoothstep(274.0, 317.0, pixel.y);
    float foreground = 1.0 - 0.44 * max(block, readouts);
    if (rain > 0.0)
    {
        float behind = jungleRainLayer(pixel, seconds, rain, wind, false);
        float ahead = jungleRainLayer(pixel, seconds, rain, wind, true);
        vec3 waterLight = mix(vec3(0.26, 0.43, 0.61), vec3(0.68, 0.79, 0.88), daylight);
        float fineRain = smoothstep(0.035, 0.19, rain) * (1.0 - smoothstep(0.28, 0.50, rain));
        float suspendedDrops = fineRain * (1.0 - smoothstep(0.19, 0.47, uv.x))
            * smoothstep(0.03, 0.19, uv.y) * (1.0 - smoothstep(0.41, 0.69, uv.y));
        vec3 scatter = mix(vec3(0.055, 0.095, 0.14), vec3(0.32, 0.40, 0.46), daylight);
        color = mix(color, max(color, scatter), 0.10 * suspendedDrops);
        float streaks = (0.20 * behind + 0.43 * foreground * ahead) * mix(0.70, 1.0, localLight);
        color = mix(color, max(color, waterLight), streaks * (1.0 + 0.32 * fineRain) * mix(1.0, 0.70, hail));
    }
    if (snow > 0.0)
    {
        float wet = smoothstep(0.0, 0.45, rain);
        float behind = jungleSnowLayer(pixel, seconds, snow, wind, wet, false);
        float ahead = jungleSnowLayer(pixel, seconds, snow, wind, wet, true);
        vec3 snowLight = mix(vec3(0.64, 0.80, 0.98), vec3(0.90, 0.94, 0.99), daylight);
        float flakes = (0.36 * behind + 0.78 * foreground * ahead) * mix(0.86, 1.0, localLight)
            * mix(1.0, 0.86, wet);
        color = mix(color, max(color, snowLight), flakes);
    }
    if (hail > 0.0)
    {
        float pellets = jungleHailLayer(pixel, seconds, hail, wind);
        vec3 iceLight = mix(vec3(0.58, 0.81, 0.98), vec3(0.81, 0.93, 1.0), daylight);
        color = mix(color, max(color, iceLight), 0.73 * foreground * pellets);
    }
    return color;
}
