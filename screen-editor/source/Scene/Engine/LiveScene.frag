#version 330 core

uniform sampler2D texture0;       // Dry sRGB background
uniform sampler2D frontLayer;     // Straight alpha, sRGB color
uniform sampler2D coverageMap;    // Linear UNORM: chamber, frost, emission
uniform sampler2D lightAtlas;     // Linear UNORM: cold, neutral, hot, inverse local lamp response
uniform sampler2D opticsMap;     // Linear UNORM: optics, with optional board data in the lower half
uniform vec4 chamber;             // Left/top, width/height in image pixels
uniform vec4 sceneState;          // Seconds, heat, quality, scene layers
uniform vec3 zoneIntensity;
uniform float waterActivity;     // 0..1 CPU activity, negative for temperature-driven callers
uniform float waterLevelHeat;    // 0..1 temperature scale for the water plane
uniform vec4 waveGains;           // Main, reflected, cross and capillary amplitude multipliers
uniform vec3 jungleIncident;      // Effect kind, normalized age, placement variant
uniform int jungleWeatherEnabled;
uniform vec4 jungleWeatherLight;  // Daylight, cloud cover, fog, thunder flash
uniform vec4 jungleWeatherMotion; // Rain, snow, hail, horizontal wind
uniform vec4 jungleWeatherSurface; // Wetness, snow cover, slush, wind strength
uniform vec2 jungleWeatherIceAndAir; // Ice glaze, outdoor air in degrees Celsius
uniform int thermalrightWeatherEnabled;
uniform vec3 thermalrightWeatherDirection; // Depth wind, solar progress, signed twilight
uniform int pm128HeatEnabled;
uniform vec4 pm128Heat[5]; // Linear RGB tint and smoothed intensity for each source
uniform int leafCount;
uniform vec4 leafExtent;          // Min x/y and max x/y across the source rectangles
uniform vec4 leafBounds[12];      // Source x, y, width, height in native pixels
uniform vec4 leafAxes[12];        // Stem attachment and tip, in the same image
uniform vec4 leafPose[12];        // Sway angle, bow, heat curl, handedness
uniform float leafOpacity[12];
uniform vec4 jungleMix[5];        // Packed by LiveSceneRenderer.UploadLayers
#define waterGain      jungleMix[0].x
#define heatGain       jungleMix[0].y
#define frostGain      jungleMix[0].z
#define lightGain      jungleMix[0].w
#define backgroundGain jungleMix[1].x
#define frontGain      jungleMix[1].y
#define emissionGain   jungleMix[1].z
#define shimmerGain    jungleMix[1].w
#define waveGain       jungleMix[2].x
#define refractGain    jungleMix[2].y
#define causticGain    jungleMix[2].z
#define bubblesGain    jungleMix[2].w
#define sprayGain      jungleMix[3].x
#define foamGain       jungleMix[3].y
#define lampGain       jungleMix[3].z
#define incidentGain   jungleMix[3].w
#define coreGain       jungleMix[4].x
#define haloGain       jungleMix[4].y
out vec4 finalColor;

const vec4 waveWeights = vec4(1.0, 0.63, 0.67, 0.35);

vec3 toLinear(vec3 s)
{
    return mix(pow((s + 0.055) / 1.055, vec3(2.4)), s / 12.92, lessThanEqual(s, vec3(0.04045)));
}

vec3 toSrgb(vec3 color)
{
    vec3 v = clamp(color, 0.0, 1.0);
    return mix(1.055 * pow(v, vec3(1.0 / 2.4)) - 0.055, v * 12.92, lessThanEqual(v, vec3(0.0031308)));
}

float hash(vec2 p)
{
    vec3 q = fract(vec3(p.xyx) * 0.1031);
    q += dot(q, q.yzx + 33.33);
    return fract((q.x + q.y) * q.z);
}

float noise(vec2 p)
{
    vec2 cell = floor(p), f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash(cell), hash(cell + vec2(1, 0)), f.x),
               mix(hash(cell + vec2(0, 1)), hash(cell + vec2(1, 1)), f.x), f.y);
}

vec3 plate(vec3 material)
{
    if (backgroundGain < 1.0) material *= backgroundGain;
    return material;
}

vec3 illuminate(vec3 material, vec4 weights, vec2 uv, float emission)
{
    float t = sceneState.x;
    float phase = uv.x * 12.0 + uv.y * 6.0;
    float shimmer = 1.0 + 0.082 * sin(phase - 0.83*t) + 0.043 * sin(1.6*phase + 1.17*t);
    shimmer = mix(1.0,shimmer,shimmerGain);
    vec3 zones = weights.rgb * zoneIntensity;
    vec3 light = zones.r * vec3(0.15, 0.60, 0.95)
               + zones.g * vec3(0.62, 0.84, 0.53)
               + zones.b * vec3(1.0, 0.26, 0.056);
    // Local bounce preserves material contrast. Small emissive details carry their own glow.
    float heat = sceneState.y;
    light *= mix(vec3(0.94, 1.0, 1.07), vec3(1.13, 0.97, 0.87), heat);
    vec3 filament = mix(vec3(0.028, 0.10, 0.14), vec3(0.24, 0.055, 0.012), heat * heat);
    emission *= emissionGain;
    vec3 surface = material + shimmer * (light * (0.043 + 0.53 * material)
                          + emission * (filament * (0.22 + 0.78 * heat * heat) + 0.095 * light));
    surface = mix(material,surface,lightGain);
    if (sceneState.w < 2.5 || weights.a >= 1.0 || waterActivity < 0.0) return surface;

    // The area light replaces part of the broad white reflection already present
    // in the dry plate. Its measured receivers carry the metal edges and occlusion.
    float hot = zoneIntensity.b;
    float drive = 0.12*zoneIntensity.g + hot;
    float receiver = (1.0-weights.a)*drive;
    receiver *= lampGain*lightGain;
    float luma = dot(material,vec3(0.2126,0.7152,0.0722));
    float boardHeat = hot*(1.0-smoothstep(0.451,0.475,uv.x));
    vec3 lamp = mix(vec3(1.0,0.45,0.098),vec3(1.0,0.15,0.019),hot);
    float hotCopper = boardHeat*smoothstep(0.26,0.85,receiver);
    lamp = mix(lamp,vec3(1.0,0.040,0.006),hotCopper);
    lamp += smoothstep(0.52,0.93,receiver)*(1.0-0.7*hotCopper)*vec3(0.0,0.24,0.08);
    surface *= 1.0-receiver*vec3(0.10,0.54,0.92);
    return surface + receiver*(0.27 + 0.70*sqrt(luma))*(1.0 + 0.57*hot + 1.13*boardHeat)*lamp;
}

vec3 dryBilinear(vec2 uv, ivec2 size)
{
    // Refraction moves off pixel centres. Decode all four texels before interpolating the dry plate.
    vec2 p = clamp(uv * vec2(size) - 0.5, vec2(0), vec2(size - 1));
    ivec2 a = ivec2(floor(p)), b = min(a + 1, size - 1);
    vec2 f = fract(p);
    return mix(mix(toLinear(texelFetch(texture0, a, 0).rgb),
                   toLinear(texelFetch(texture0, ivec2(b.x, a.y), 0).rgb), f.x),
               mix(toLinear(texelFetch(texture0, ivec2(a.x, b.y), 0).rgb),
                   toLinear(texelFetch(texture0, b, 0).rgb), f.x), f.y);
}

vec3 coolant(float h, float thaw)
{
    const vec3 blue = vec3(0.41, 0.54, 0.68);
    // Keep the 73 °C tint through the clear range, then ease into amber.
    const vec3 clearGlass = vec3(0.73, 0.68, 0.56);
    const vec3 gold = vec3(0.99, 0.64, 0.075);
    if (h < 0.79)
    {
        vec3 balanced = mix(blue, clearGlass, smoothstep(0.67, 0.79, max(0.77, h)));
        return mix(vec3(0.004, 0.026, 0.22), balanced, thaw);
    }
    if (h < 0.89) return mix(clearGlass, gold, smoothstep(0.79, 0.89, h));
    return mix(gold, vec3(0.99, 0.11, 0.004), smoothstep(0.89, 1.0, h));
}

float legacyPacket(float u, float phase, float group)
{
    float envelope = 0.5 + 0.5*cos(0.41*u - group);
    float carrier = cos(u - phase + 0.53*sin(0.29*u - group));
    return (0.16 + 0.84*envelope*envelope)*(carrier + 0.34*(2.0*carrier*carrier - 1.0));
}

float wavePacket(float phase, float group)
{
    return (0.57 + 0.43*cos(group))*(sin(phase) - 0.25*cos(2.0*phase));
}

float surfaceY(float x, float z, float t, float h, float level, float amplitude)
{
    float plane = level - z*(0.020 + 0.061*h);
    if (waterActivity >= 0.0)
    {
        if (waveGain <= 0.0) return plane;
        // Integer harmonics across the tank average to zero at each depth. Fixed phase clocks
        // let activity add waves without shifting the fill or jumping their phase.
        float u = 6.2831853*x;
        float ripple = 0.0018*(0.73*sin(3.0*u + 3.0*z - 0.72*t)
                             + 0.27*sin(7.0*u - 3.0*z + 1.23*t));
        ripple *= waveGain;
        if (amplitude <= 0.0) return plane - ripple;

        float direct = wavePacket(2.0*u + 3.5*z - 1.86*t, u + 0.8*z - 0.53*t);
        float reflected = wavePacket(-2.0*u + 3.5*z - 1.86*t, -u + 0.8*z - 0.53*t);
        float crossSea = wavePacket(3.0*u - 5.6*z + 1.43*t + 1.2, u + z + 0.41*t);
        float chop = sin(5.0*u - 7.0*z + 3.1*t + 1.12*sin(2.0*u + 8.0*z - 1.6*t));
        return plane - ripple - amplitude*(direct*waveGains.x + waveWeights.y*(reflected*waveGains.y)
                                         + waveWeights.z*(crossSea*waveGains.z) + waveWeights.w*(chop*waveGains.w));
    }

    // Preserve the temperature-only overload. Studio supplies activity and uses the path above.
    // z=0 is the front glass. The mirrored packet shares its phase with the incident
    // packet at the right wall, then travels back into the chamber.
    float direct = legacyPacket(14.0*x + 3.5*z, 1.75*t, 0.36*t);
    float reflected = legacyPacket(14.0*(2.0-x) + 3.5*z, 1.75*t, 0.36*t);
    float crossSea = legacyPacket(-10.4*x + 6.4*z + 1.2, 1.37*t, -0.28*t + 1.8);
    float chop = legacyPacket(24.0*x - 7.5*z, -2.55*t + 1.8, -0.64*t);
    float swell = direct + 0.63*reflected + 0.80*crossSea + 0.31*chop;
    return plane - (0.005 + 0.071*h*h)*swell;
}

float ribbon(float distancePx, float width)
{
    float d = distancePx / width;
    return 1.0 / (1.0 + d*d);
}

vec3 bubbles(vec2 p, float t, float pitch, float seed, vec3 dye, float density, vec3 behind)
{
    // A rising, staggered field. Every cell has its own centre, diameter and specular rim.
    vec2 grid = vec2(p.x / pitch, (p.y + t) / pitch);
    grid.x += 0.5 * mod(floor(grid.y) + seed, 2.0);
    vec2 cell = floor(grid), f = fract(grid);
    float present = smoothstep(0.96-density, 1.01-density, hash(cell+seed));
    if (present <= 0.0) return vec3(0);
    float r = hash(cell + seed + 39.2);
    vec2 centre = 0.28 + 0.44*vec2(hash(cell + seed + 4.5), hash(cell.yx + seed + 7.2));
    centre.x += 0.055*sin(seed + cell.y + t/37.0);
    vec2 d = (f - centre) * pitch;
    float radius = (0.98 + 5.64*pow(r,1.32)) * pitch / 34.0;
    float dist = length(d);
    if (dist > radius + 1.0) return vec3(0);
    vec2 dir = d / max(0.01,dist);
    float rim = 1.0 - smoothstep(0.13, 1.0, abs(dist - radius));
    float inner = 1.0 - smoothstep(radius-1.0, radius+0.45, dist);
    float cap = 1.0 - smoothstep(0.10, max(0.92, 0.44*radius), length(d + vec2(0.40, 0.55)*radius));
    float side = dot(dir, vec2(0.56,0.82));
    return present * (rim*(0.09*dye + max(side,0.0)*(0.22+0.86*dye)
                         + max(-side,0.0)*vec3(0.53,0.45,0.29))
                    + cap*vec3(1.10,1.06,0.88) - inner*0.53*behind);
}

vec2 opticsLayerUv(vec2 uv, float offset)
{
    // Clamp to pixel centres before sampling either half of the shared atlas.
    float halfTexel = 0.5 / float(textureSize(opticsMap, 0).y);
    return vec2(uv.x, offset + clamp(0.5*uv.y, halfTexel, 0.5-halfTexel));
}

vec3 opticsAt(vec2 uv)
{
    if (sceneState.w > 2.5)
        return texture(opticsMap, opticsLayerUv(uv,0.0)).rgb;
    if (sceneState.w > 1.5)
        return texture(opticsMap, uv).rgb;
    // A v1 pack has no depth survey. Keep its image stable with a shallow, flat optical path.
    return vec3(0.61, 0.27, 0.48);
}

float tracePulse(float phase, float tail)
{
    float age = fract(phase);
    return smoothstep(0.0,0.036,age)*(1.0-smoothstep(0.075,tail,age));
}

float boardActivity(float phase, float time, float heat, float charge)
{
    // Independent fixed clocks keep the fronts continuous as temperature changes.
    float forward = tracePulse(phase-0.32*time,0.22+0.07*heat);
    float returning = tracePulse(-phase-0.59*time+0.47,0.19);
    return max(forward,(0.23+0.68*charge)*returning);
}

float reflectedActivity(vec2 uv, float time, float heat, float charge)
{
    vec3 neighbour = texture(opticsMap,opticsLayerUv(uv,0.5)).rgb;
    return neighbour.r*boardActivity(neighbour.g,time,heat,charge);
}

vec3 boardLighting(vec3 surface, vec2 uv, ivec2 size)
{
    if (sceneState.w < 2.5 || (coreGain <= 0.0 && haloGain <= 0.0))
        return surface;
    vec3 pattern = texture(opticsMap,opticsLayerUv(uv,0.5)).rgb;
    if (pattern.r + pattern.b <= 0.0)
        return surface;

    float h = sceneState.y, t = sceneState.x;
    float charge = zoneIntensity.b;
    vec3 standby = mix(vec3(0.018,0.67,1.0),vec3(0.58,0.72,0.78),smoothstep(0.20,0.71,h));
    vec3 warm = mix(vec3(1.0,0.44,0.055),vec3(1.0,0.079,0.009),charge);
    vec3 colour = mix(standby,warm,smoothstep(0.0,0.54,charge));

    float contact = smoothstep(0.42,0.85,noise(uv*vec2(size)/29.0 + vec2(0.47,-0.29)*t));
    float activity = boardActivity(pattern.g,t,h,charge);
    float core = pattern.r*(0.17+0.11*h + (0.65+0.25*h)*activity + 0.13*contact);

    // Receivers close to a conductive trace pick up the travelling pulse.
    // The artist's spill mask bounds every reflected contribution.
    float spillActivity = pattern.r*activity;
    if (pattern.b > 0.016)
    {
        vec2 radius = vec2(4.0)/vec2(size);
        spillActivity = max(spillActivity,0.79*max(
            max(reflectedActivity(uv+vec2(radius.x,0),t,h,charge),
                reflectedActivity(uv-vec2(radius.x,0),t,h,charge)),
            max(reflectedActivity(uv+vec2(0,radius.y),t,h,charge),
                reflectedActivity(uv-vec2(0,radius.y),t,h,charge))));
    }
    float reflection = pattern.b*(0.035+0.026*h + 0.042*contact + 0.23*spillActivity);
    if (waterActivity >= 0.0)
    {
        float boardHeat = zoneIntensity.b*(1.0-smoothstep(0.451,0.475,uv.x));
        core *= 1.0+0.92*boardHeat;
        reflection += boardHeat*pattern.b*(0.072+0.29*spillActivity);
    }
    vec3 traceColour = mix(colour,vec3(1.0,0.76,0.55),0.25*activity*activity);
    return surface + (core*coreGain)*traceColour + (reflection*haloGain)*colour*(0.68 + 0.75*surface);
}

float distanceFromChamber(vec2 pixel)
{
    vec2 d = abs(pixel-chamber.xy-0.5*chamber.zw)-0.5*chamber.zw;
    return length(max(d,0.0))+min(max(d.x,d.y),0.0);
}

vec3 incandescent(vec3 material, vec2 pixel, vec3 optics, float localHot)
{
    // Apply the local response separately to each depth, before water transmission
    // and foreground composition. The polished ridges retain photographic grain and glints.
    bool legacy = waterActivity < 0.0;
    float onset = legacy ? 0.77 : 0.64;
    if (sceneState.w < 1.5 || sceneState.y <= onset || zoneIntensity.b <= 0.0) return material;
    float drive = smoothstep(onset,legacy ? 0.985 : 0.965,sceneState.y)*zoneIntensity.b*heatGain;
    float nearFrame = 1.0-smoothstep(20.0,44.0,distanceFromChamber(pixel));
    float metal = smoothstep(0.43,0.84,optics.g);
    float rim = nearFrame * metal * (1.0-smoothstep(0.16,0.72,optics.r));
    float luma = dot(material, vec3(0.2126,0.7152,0.0722));
    float polish = smoothstep(0.025,0.58,luma);
    float warm = drive*smoothstep(0.035,0.68,localHot);
    vec3 emitter = material*vec3(1.04,0.39,0.17) +
                   mix(vec3(0.26,0.012,0.0016),vec3(0.72,0.145,0.013),polish);
    float receiver = (1.0-rim)*max(1.0-smoothstep(0.04,0.17,optics.r),
                                   1.0-smoothstep(0.08,0.42,optics.g));
    vec3 bounce = drive*receiver*localHot*(0.015+0.11*luma)*vec3(1.0,0.097,0.020);
    return mix(material,emitter,warm*rim)+bounce;
}

// A crest ejects a small cluster from one world-space anchor. Each droplet follows
// a ballistic arc; all three return to the surface before the next event in the cell.
vec2 spray(vec2 pixel, float t, float h, float zLimit, float level, float amplitude)
{
    float laneWidth = 42.0;
    float lane = floor(pixel.x / laneWidth);
    float clock = 0.67*t + hash(vec2(lane, 8.1));
    float age = fract(clock);
    float seed = hash(vec2(lane, floor(clock)));
    float z = 0.16 + 0.47*seed;
    if (age >= 0.82 || seed < 0.20 || z > zLimit) return vec2(0.0);
    float birth = t - age/0.67;
    float originX = (lane + 0.5 + 0.19*(seed-0.5))*laneWidth;
    float originY = surfaceY(originX/chamber.z, z, birth, h, level, amplitude)*chamber.w;
    vec2 drops = vec2(0.0);
    for (int i=0; i<3; ++i)
    {
        float s = hash(vec2(float(i)+seed*47.0, lane));
        float u = age/(0.56 + 0.25*s);
        float side = (s - 0.5)*23.0 + (seed - 0.5)*12.0;
        vec2 center = vec2(originX + side*u, originY - (7.0+16.0*s)*4.0*u*(1.0-u));
        vec2 d = pixel - center;
        d.y *= 0.79 + 0.19*sin(3.14159*u);
        float radius = 0.85 + 1.65*s;
        float opacity = smoothstep(0.0, 0.10, u) * (1.0-smoothstep(0.80, 1.0, u));
        drops.x = max(drops.x, opacity*(1.0-smoothstep(radius-0.6, radius+0.6, length(d))));
        drops.y = max(drops.y, opacity*(1.0-smoothstep(0.2, radius, length(d+vec2(0.42,0.51)*radius))));
    }
    return drops;
}

float crystal(vec2 p, float pitch);
vec2 iceFacets(vec2 p);

vec3 water(vec3 dry, vec2 pixel, vec2 uv, ivec2 size, float coverage, vec3 optics)
{
    vec2 local = pixel - chamber.xy;
    vec2 p = local / chamber.zw, texel = 1.0/vec2(size);
    float h = sceneState.y, t = sceneState.x;
    bool legacy = waterActivity < 0.0;
    float wallHeat = smoothstep(0.63, 0.99, h);
    float lava = smoothstep(0.85, 0.995, h)*heatGain;
    float agitation = smoothstep(0.05, 0.87, waterActivity);
    float hotFold = wallHeat*(legacy ? 1.0 : agitation)*heatGain;
    float aeration = legacy ? wallHeat : smoothstep(0.14, 0.72, waterActivity);
    float splash = legacy ? wallHeat : smoothstep(0.22, 0.81, waterActivity);
    float amplitude = 0.018*smoothstep(0.0, 0.11, waterActivity) + 0.063*agitation;
    amplitude *= waveGain;
    float thaw = smoothstep(0.075,0.225,h);
    vec3 dye = coolant(h, thaw);
    float fill = waterLevelHeat;
    float level = mix(0.84, 0.172, smoothstep(0.0, 0.98, fill*(0.42 + 0.58*fill)));
    // Keep the classic intersection band and widen it only for gains above its bound.
    float waveBound = dot(waveWeights*vec4(1.25, 1.25, 1.25, 1.0), waveGains);
    float spread = legacy ? 0.055 + 0.25*fill*fill : 0.025 + 0.061*fill + max(3.25, waveBound)*amplitude;
    if (p.y < level - spread - 0.085) return dry;

    float frontY = surfaceY(p.x, 0.0, t, fill, level, amplitude);
    float nearestY = frontY, hitZ = 0.0;
    float zLimit = optics.r;
    // Intersect the sightline with a single folded free surface. Only the narrow
    // surface band needs tracing. Stop at the local solid (lid, sidewall or rear plate).
    bool topBand = p.y < level + spread;
    if (topBand)
    {
        int steps = sceneState.z > 0.5 ? 7 : 4;
        float prevY = frontY, prevZ = 0.0;
        bool found = p.y >= frontY;
        for (int i=1; i<=steps; ++i)
        {
            float z = zLimit*float(i)/float(steps);
            float y = surfaceY(p.x, z, t, fill, level, amplitude);
            nearestY = min(nearestY, y);
            if (!found && p.y >= y)
            {
                hitZ = mix(prevZ, z, clamp((prevY-p.y)/max(prevY-y,0.00001),0.0,1.0));
                found = true;
            }
            prevY = y;
            prevZ = z;
        }
    }

    float depthPx = (p.y - nearestY)*chamber.w;
    float frontPx = (p.y - frontY)*chamber.w;
    float wet = smoothstep(-0.90, 0.90, depthPx);
    vec2 droplets = vec2(0);
    if (sprayGain > 0.0 && splash > 0.0 && topBand && frontPx < 3.0 && depthPx > -38.0)
        droplets = spray(local, t, fill, zLimit, level, amplitude) * (splash*sprayGain);
    vec3 airborne = mix(dry, dry*0.56 + dye*0.17 + vec3(0.19), droplets.x) + 0.63*droplets.y;
    if (depthPx <= -0.90) return mix(dry, airborne, coverage);

    float immersion = max(0.0, p.y-frontY);
    float frontLens = ribbon(frontPx - 1.7, 3.3);
    float glassDistance = optics.r*optics.r;
    vec2 flow = vec2(sin(16.2*p.y + 4.6*p.x - 0.93*t + sin(7.3*p.x + 0.71*t)),
                     cos(13.8*p.x - 4.9*p.y + 0.79*t + 0.8*sin(8.8*p.y - 0.56*t)));
    vec2 displaced;
    if (legacy)
    {
        float travel = glassDistance * (0.3 + 2.4*h + 5.7*frontLens) * (1.0 - 0.54*optics.g);
        displaced = uv + texel * (flow + vec2(0, frontLens)) * travel;
    }
    else
    {
        float travel = (0.18 + glassDistance) * (1.05 + 2.2*agitation + (2.8 + 2.2*agitation)*frontLens)
                                     * (1.0 - 0.41*optics.g);
        if (agitation > 0.0)
            flow += 0.52*agitation*vec2(sin(31.0*p.y - 17.0*p.x + 2.05*t),
                                        cos(27.0*p.x + 12.0*p.y - 2.53*t));
        float lens = (3.2 + 3.4*glassDistance)*frontLens;
        displaced = uv + texel * (flow*travel + vec2(0, lens));
    }
    float neighborDepth = opticsAt(displaced).r;
    float continuity = (1.0-smoothstep(0.035, 0.20, abs(neighborDepth-optics.r))) *
                       smoothstep(0.25, 0.97, texture(coverageMap,displaced).r);
    if (refractGain < 1.0) continuity *= refractGain;
    displaced = mix(uv, displaced, continuity);
    vec4 weights = texture(lightAtlas, vec2(displaced.x, displaced.y*0.5));
    vec3 refracted = illuminate(plate(dryBilinear(displaced, size)), weights, displaced, texture(coverageMap, displaced).b);
    refracted = incandescent(refracted,displaced*vec2(size),optics,weights.b);
    refracted = boardLighting(refracted,displaced,size);

    // Raised metal takes a shorter optical path. Directional bevel light and a short
    // contact shadow use the registered depth rather than moving the solid silhouette.
    vec2 dx = vec2(1.75*texel.x, 0), dy = vec2(0, 1.75*texel.y);
    vec2 grad = vec2(opticsAt(uv+dx).r-opticsAt(uv-dx).r, opticsAt(uv+dy).r-opticsAt(uv-dy).r);
    vec3 normal = normalize(vec3(grad*7.5, 1.0));
    vec3 key = normalize(vec3(-0.57, -0.72, 0.54));
    float bevel = dot(normal, key)-key.z;
    float contact = smoothstep(0.025, 0.32, optics.r-opticsAt(uv-texel*vec2(5,4)).r);
    float shoulder = smoothstep(0.43,0.61,optics.r)*(1.0-smoothstep(0.84,0.93,optics.r))*
                     smoothstep(0.52,0.85,optics.g)*smoothstep(0.015,0.14,length(grad));
    float shoulderHeat = smoothstep(legacy ? 0.78 : 0.65, legacy ? 0.985 : 0.97, h)*heatGain;
    refracted += vec3(0.26,0.032,0.004)*shoulder*weights.b*zoneIntensity.b*shoulderHeat;
    refracted *= 1.0 - 0.31*contact + (0.12+0.49*optics.g)*min(bevel,0.0);
    float path = (0.48 + 0.92*optics.r + 0.79*immersion)*(1.0-0.24*optics.g);
    float clarity = thaw*(1.0-smoothstep(0.86,0.98,h));
    vec3 transmission = exp(-(1.0-0.86*dye)*vec3(3.55,1.72,1.36)*path*(1.0-0.24*clarity));
    float wall = exp(-10.0*max(0.0,min(p.x,1.0-p.x))) + 0.64*smoothstep(0.74,1.0,p.y);
    vec3 liquid = refracted*transmission + dye*(0.007 + (0.014 + 0.024*wall)*path);
    liquid += optics.g*max(bevel,0.0)*(vec3(0.31,0.28,0.25)+dye*0.16);

    // The submerged CPU, sill and deeper back plate intercept different sections of
    // two broad refracted wavefronts. Parallel rays form a soft shoulder around a
    // narrow fold; where both folds focus, the brightest points approach white.
    vec2 receiver = p + vec2(0.105,-0.077)*optics.r;
    float currents = legacy ? 1.0 : agitation;
    float drift = 0.28*sin(0.32*t) + currents*0.67*sin(0.91*t);
    float mx = 7.8*receiver.x + 3.5*receiver.y + drift;
    float my = 13.5*receiver.x - 3.8*receiver.y - 0.65*drift;
    float a = sin(19.6*receiver.y + 3.1*receiver.x + 0.96*sin(mx) + 0.42*sin(my) + drift);
    float b = sin(17.3*receiver.y - 4.9*receiver.x + 1.24*sin(0.73*my) - 0.48*sin(mx) - drift);
    float fa = ribbon(a,0.051), fb = ribbon(b,0.047);
    float waistA = 0.5 + 0.5*cos(2.16*mx + 6.4*receiver.y - 0.87*sin(my));
    float waistB = 0.5 + 0.5*sin(1.66*my - 10.3*receiver.y + 0.59*sin(mx));
    float focusA = 0.052 + 0.95*waistA*waistA;
    float focusB = 0.038 + 0.91*waistB*waistB;
    float concentrated = fa*focusA + fb*focusB;
    float penumbra = 0.13*(ribbon(a,0.24)*focusA + ribbon(b,0.22)*focusB);
    float receiverLight = (0.37 + 0.37*wall + 0.45*optics.g)*(0.56 + 0.65*optics.r);
    receiverLight *= smoothstep(1.0,22.0,frontPx)*(1.0-0.62*contact);
    // The broad, brushed lid integrates light from several hot folds. Its bevel and
    // the rear plate still receive the sharper reflected streaks.
    float brushedLid = (1.0-smoothstep(0.025,0.095,abs(optics.r-0.50)))*smoothstep(0.62,0.86,optics.g);
    receiverLight *= 1.0 - hotFold*brushedLid*(0.72-0.31*waistA*waistB);
    vec3 causticColor = 0.96*dye + vec3(0.006,0.048,0.035);
    float nodes = fa*fb + fa*pow(waistA,24.0)*smoothstep(0.58,1.0,focusB)
                        + fb*pow(waistB,24.0)*smoothstep(0.55,1.0,focusA);
    liquid += (receiverLight*causticGain)*(causticColor*(0.82*concentrated + penumbra)
            + 1.32*nodes*(0.43 + 0.57*dye));
    liquid += wallHeat*heatGain*wall*(0.018 + 0.10*concentrated*causticGain)*dye;
    // Glowing folds and the nearby glass catch amber light over the darker red liquid.
    liquid += lava*receiverLight*(vec3(0.27,0.082,0.002)*concentrated*causticGain
                               + vec3(0.15,0.012,0.001)*wall);

    if (topBand)
    {
        float face = 1.0-smoothstep(-1.2, 1.6, frontPx);
        if (face > 0.0)
        {
            float height = surfaceY(p.x, hitZ, t, fill, level, amplitude);
            float sx = (surfaceY(p.x+0.004,hitZ,t,fill,level,amplitude)-height)/0.004;
            float sz = (surfaceY(p.x,hitZ+0.015,t,fill,level,amplitude)-height)/0.015;
            vec2 surfUv = vec2(p.x, hitZ);
            vec2 capillary = vec2(noise(surfUv*vec2(39,9)+vec2(0.72,-0.25)*t),
                                  noise(surfUv*vec2(54,13)-vec2(0.38,0.29)*t)) - 0.5;
            float ripples = legacy ? h : 0.12 + 0.55*agitation;
            vec3 n = normalize(vec3(sx*chamber.w/chamber.z + 0.32*ripples*capillary.x, 1.0,
                                    sz*3.8 + 0.41*ripples*capillary.y));
            float sky = smoothstep(-0.42,0.78, n.z + 0.57*n.x);
            float reflectedAngle = n.z + 0.65*n.x + 0.65*hitZ;
            float strip = ribbon(reflectedAngle-0.045,0.024);
            float keyCoverage = 0.12 + 0.88*smoothstep(-0.64,0.79,cos(12.2*p.x + 0.53*n.x));
            vec2 reflectedUv = uv + texel*vec2(7.4*n.x, -5.5-13.0*sky);
            vec3 reflection = plate(dryBilinear(reflectedUv, size));
            vec3 faceColor = mix(0.60*liquid, reflection*(0.026 + 0.72*dye)+dye*0.009, 0.34+0.28*sky)
                           + sky*dye*0.087 + strip*keyCoverage*(vec3(0.57,0.75,0.75)+0.45*dye);
            if (hotFold > 0.0)
            {
                // Steep facets see the lit copper overhead. The central reflected
                // band follows the surface normal while the flanks transmit the
                // image of the tank through a short, amber optical path.
                vec2 lampPixel = chamber.xy + chamber.zw*vec2(
                    clamp(p.x + 0.14*n.x,0.10,0.90), 0.060+0.049*n.z+0.022*n.x);
                vec2 lampUv = lampPixel*texel;
                vec3 lamp = illuminate(plate(toLinear(texture(texture0,lampUv).rgb)),
                    texture(lightAtlas,vec2(lampUv.x,0.5*lampUv.y)),lampUv,0.0);
                float lobe = ribbon(reflectedAngle+0.17,0.14);
                float bend = smoothstep(0.04,0.79,abs(n.x) + 0.56*abs(n.z));
                vec3 through = refracted*mix(vec3(0.61,0.40,0.27),vec3(0.75,0.30,0.12),bend);
                vec3 colour = through + (0.031 + 0.12*bend)*dye
                            + lamp*(0.085 + 0.58*lobe)*(0.52 + 0.48*keyCoverage)
                            + strip*keyCoverage*vec3(0.89,0.55,0.24);
                faceColor = mix(faceColor,colour,hotFold);
            }
            // Aerated islands and liquid windows break up the crest. Pattern advects along
            // the top surface, so occluded folds and splashes remain behind the front glass.
            float froth = noise(vec2(18.0*p.x-0.56*t, 5.2*hitZ+0.28*t))
                        + 0.34*noise(vec2(83.0*p.x+0.42*t, 16.0*hitZ-0.57*t));
            float breaking = smoothstep(legacy ? 0.50 : 0.28,legacy ? 1.16 : 0.96,abs(sx)+1.3*abs(sz));
            float film = noise(surfUv*vec2(147.0,31.0)+2.1*capillary+vec2(-0.42,0.25)*t);
            float foam = smoothstep(0.60,0.86,froth)*breaking*max(aeration,splash) *
                         (0.18 + 0.82*smoothstep(0.40,0.72,film));
            vec3 foamLight = mix(vec3(0.68,0.73,0.68)+0.14*dye,vec3(0.94,0.44,0.19),hotFold);
            faceColor = mix(faceColor, foamLight, 0.28*foam*foamGain);
            liquid = mix(liquid, faceColor, face);
        }
        float brokenLip = smoothstep(0.22,0.79, noise(vec2(12.0*p.x+0.43*t, 0.41*t)));
        float lipAngle = 0.52 + 0.48*cos(12.4*p.x + 1.5*sin(5.6*p.x-0.47*t) + 0.28*t);
        liquid *= 1.0-0.47*ribbon(frontPx-2.4,1.25);
        vec3 lipColor = mix(0.42+0.52*dye, vec3(1.0,0.48,0.055), lava);
        liquid += (0.19+0.70*lipAngle*lipAngle)*ribbon(frontPx,0.88)*lipColor;
        liquid += (0.095+0.38*brokenLip)*ribbon(depthPx,0.86)*(0.52 + 0.48*dye);
    }
    float floorFold = 0.5 + 0.5*sin(21.0*p.x + 1.6*sin(13.0*p.x + 0.3*t) - 0.6*t);
    floorFold = mix(0.50,floorFold,currents);
    liquid += dye*(0.07+0.18*floorFold)*ribbon((1.0-p.y)*chamber.w, 5.0+5.0*floorFold);
    if (frontPx > 0.0 && bubblesGain > 0.0)
    {
        float plume = 0.5+0.5*sin(22.0*p.x + 2.5*sin(6.8*p.x + 2.0*p.y + 0.44*t) + 2.3*p.y);
        vec2 circulation = vec2(3.5*sin(9.8*p.y + 0.64*t), 1.6*cos(8.4*p.x - 0.57*t));
        float density = 0.17 + 0.27*min(wall,1.0) + aeration*(0.19 + 0.30*plume);
        vec3 air = bubbles(local+circulation, t*10.0, 41.0, 4.7, dye, density, liquid);
        if (sceneState.z > 0.5)
            air += 0.52*bubbles(local-0.81*circulation+vec2(17,4), t*6.0, 19.0, 9.1, dye, 0.48*density, liquid);
        if (bubblesGain < 1.0) air *= bubblesGain;
        liquid += smoothstep(1.0,8.0,frontPx)*(0.40 + 0.60*optics.r)*air;
    }
    float freeze = (1.0-smoothstep(0.095,0.27,h))*frostGain;
    if (freeze > 0.0 && p.y > 0.85)
    {
        // A thin crust sits on the fixed sill and gathers toward the corners.
        float corner = 1.0-smoothstep(0.025,0.30,min(p.x,1.0-p.x));
        float pockets = noise(local/24.0);
        float crust = freeze*smoothstep(0.86,0.99,p.y+0.07*(pockets-0.5))*(0.20+0.80*corner);
        vec2 facets = iceFacets(local/17.0);
        float detail = 0.12+0.48*facets.x+0.70*crystal(local,20.0);
        vec3 ice = mix(vec3(0.12,0.23,0.36),vec3(0.70,0.88,1.0),facets.y);
        liquid = mix(liquid,ice,min(0.82,crust*detail));
    }
    return mix(dry, mix(airborne,liquid,wet), coverage);
}

float crystal(vec2 p, float pitch)
{
    vec2 cell = floor(p / pitch);
    float seed = hash(cell + 7.1);
    vec2 centre = 0.5 + 0.24*(vec2(seed, hash(cell + 11.6)) - 0.5);
    vec2 d = (fract(p / pitch) - centre)*pitch;
    float angle = 6.283185*hash(cell + 18.3);
    vec2 axis = vec2(cos(angle), sin(angle));
    vec2 q = vec2(dot(d,axis), dot(d,vec2(-axis.y,axis.x)));
    float lengthPx = pitch * (0.18 + 0.20*seed);
    float taper = max(0.0, 1.0 - abs(q.x)/lengthPx);
    float stem = (1.0 - smoothstep(0.06, 0.72, abs(q.y))) * taper;
    float reach = (0.21 + 0.27*seed)*lengthPx*taper;
    float spacing = 2.2 + 0.85*seed;
    float fork = abs(fract((q.x - 1.25*abs(q.y))/spacing) - 0.5)*spacing;
    float branches = (1.0-smoothstep(0.04, 0.60, fork)) *
                     (1.0-smoothstep(reach, reach+0.65, abs(q.y))) * taper;
    return max(stem, branches);
}

vec2 iceFacets(vec2 p)
{
    vec2 site = floor(p), f = fract(p);
    float nearest = 9.0, second = 9.0, facet = 0.0;
    for (int y=-1; y<=1; ++y)
    for (int x=-1; x<=1; ++x)
    {
        vec2 i = vec2(x,y), id = site+i;
        vec2 d = i + 0.13 + 0.74*vec2(hash(id),hash(id+17.8)) - f;
        float r = dot(d,d);
        if (r < nearest) { second = nearest; nearest = r; facet = hash(id+8.7); }
        else second = min(second, r);
    }
    return vec2(1.0-smoothstep(0.003,0.062,second-nearest), facet);
}

vec3 frozen(vec3 surface, vec2 pixel, float eligibility, vec3 optics, float detail, float bevel)
{
    float freeze = 1.0-smoothstep(0.018, 0.49, sceneState.y);
    float drift = 0.64*noise(pixel/31.0) + 0.36*noise(pixel/8.5);
    float arrival = 0.12 + 0.75*optics.b + 0.22*(drift-0.5);
    float cover = eligibility * smoothstep(arrival-0.13, arrival+0.13, freeze)
                * smoothstep(0.0,0.075,freeze);
    if (cover <= 0.0) return surface;

    vec2 warp = vec2(noise(pixel/55.0), noise(pixel.yx/49.0+5.4));
    vec2 facets = iceFacets(pixel/25.0 + 1.15*warp);
    float grains = hash(floor(pixel));
    float needles = crystal(pixel, 18.0) + 0.53*crystal(pixel+vec2(27.2,10.5),10.5);
    float luma = dot(surface, vec3(0.2126,0.7152,0.0722));
    float rim = (1.0-smoothstep(14.0,45.0,abs(distanceFromChamber(pixel)))) *
                smoothstep(0.37,0.80,optics.g)*(1.0-smoothstep(0.50,0.87,optics.r));
    float scatter = smoothstep(0.01,0.52,luma);
    vec3 ice = mix(vec3(0.09,0.19,0.25),vec3(0.76,0.90,0.97),scatter);
    float patch = smoothstep(0.46,0.71,drift+0.10*(facets.y-0.5));
    float powder = patch*(0.15*grains*grains + 0.65*needles);
    // Clear terraces retain their original values. Frost follows the registered
    // depth breaks, and only catches on lit veins and textured crests farther away.
    float lit = smoothstep(0.012,0.15,luma);
    float environment = lit*patch*(0.13*detail+0.18*needles+0.043*facets.x);
    float joint = max(bevel,0.76*detail);
    float rimIce = 0.024 + 0.65*joint*(0.68+0.32*drift) + 0.28*powder + 0.08*patch*facets.x;
    if (rim > 0.10)
    {
        // Small pockets in the upper-left and lower-right joints collect larger
        // branching plates. Their scale and spacing follow the native-pixel rim.
        vec2 p = (pixel-chamber.xy)/chamber.zw;
        vec2 upper = (p-vec2(0.042,0.025))/vec2(0.21,0.132);
        vec2 lower = (p-vec2(0.975,0.986))/vec2(0.195,0.148);
        float pockets = exp(-dot(upper,upper)) + exp(-dot(lower,lower));
        float grainsHere = smoothstep(0.27,0.62,0.72*noise(pixel/16.0)+0.28*drift);
        float branches = crystal(pixel+7.5*warp,30.0) + 0.74*crystal(pixel.yx+31.7,16.0);
        float tips = min(1.0,pockets)*grainsHere*smoothstep(0.03,0.63,branches);
        rimIce = min(0.96,rimIce+1.05*tips+0.24*pockets*facets.x*grainsHere);
        ice += tips*vec3(0.35,0.36,0.34);
    }
    float opacity = mix(environment,rimIce,rim);
    ice += rim*joint*(0.09+0.13*powder);
    return mix(surface,ice,cover*opacity);
}

// In blade coordinates x runs along the midrib, y across it. The small
// rotation is pinned at the attachment. The two sides project to different
// widths when one margin folds towards the viewer in hot air.
vec2 jungleBladeOffset(vec2 q, float bladeLength, vec4 pose, float reach)
{
    float u = clamp(q.x/bladeLength,0.0,1.0);
    float pin = smoothstep(3.0,clamp(0.20*bladeLength,7.0,17.0),q.x);
    float flex = u*(2.0-u);
    float edge = clamp(q.y/max(5.0,0.27*bladeLength),-1.0,1.0);
    float turn = pose.x*flex;
    vec2 rotation = vec2(-q.y*turn-0.5*q.x*turn*turn, q.x*turn-0.5*q.y*turn*turn);
    vec2 curl = vec2(-0.051*bladeLength*u*u,
        -q.y*(0.08+0.115*abs(edge)+0.058*edge*pose.w)*flex + 0.026*bladeLength*pose.w*u*u);
    vec2 delta = pin*(rotation + pose.z*curl + vec2(0,pose.y*bladeLength*(4.0*u*(1.0-u))));
    return delta*min(1.0,reach/max(length(delta),0.001));
}

bool inBlade(ivec2 p, ivec4 rect)
{
    return all(greaterThanEqual(p,rect.xy)) && all(lessThan(p,rect.xy+rect.zw));
}

vec4 bladeTexel(ivec2 p, ivec4 rect, int height)
{
    if (!inBlade(p,rect)) return vec4(0);
    vec4 texel = texelFetch(frontLayer,p+ivec2(0,height),0);
    return vec4(toLinear(texel.rgb)*texel.a,texel.a);
}

float bladeAlpha(ivec2 p, ivec4 rect, int height)
{
    return inBlade(p,rect) ? texelFetch(frontLayer,p+ivec2(0,height),0).a : 0.0;
}

#include "JungleWeatherSurfaces.glsl"

vec3 drawJungleLeaves(vec3 scene, vec2 pixel, ivec2 size)
{
    const float maxReach = 26.0;
    const float atlasMargin = maxReach + 1.0;
    if (any(lessThan(pixel,leafExtent.xy-atlasMargin)) || any(greaterThan(pixel,leafExtent.zw+atlasMargin)))
        return scene;

    for (int i=0; i<leafCount; ++i)
    {
        if (leafOpacity[i] <= 0.0) continue;
        vec4 bounds = leafBounds[i];
        // Longer blades can sweep farther. Include a bilinear texel beyond the cap.
        float reach = clamp(0.20*max(bounds.z,bounds.w),12.0,maxReach);
        float boundsMargin = reach + 1.0;
        if (any(lessThan(pixel,bounds.xy-boundsMargin)) || any(greaterThan(pixel,bounds.xy+bounds.zw+boundsMargin)))
            continue;
        vec4 attachment = leafAxes[i], pose = leafPose[i];
        float bladeLength = length(attachment.zw-attachment.xy);
        vec2 axis = (attachment.zw-attachment.xy)/bladeLength;
        vec2 across = vec2(-axis.y,axis.x);
        vec2 d = pixel-attachment.xy;
        vec2 target = vec2(dot(d,axis),dot(d,across)), q = target;
        for (int k=0; k<3; ++k)
            q = target-jungleBladeOffset(q,bladeLength,pose,reach);
        vec2 home = pixel + axis*(q.x-target.x) + across*(q.y-target.y);
        ivec2 a = ivec2(floor(home-0.5));
        ivec4 rect = ivec4(bounds);
        vec2 f = fract(home-0.5);
        // Filter just the moving cutout in premultiplied linear light. Taps outside
        // its own rectangle are transparent, even if another leaf touches that rect.
        vec4 leaf = mix(mix(bladeTexel(a,rect,size.y),bladeTexel(a+ivec2(1,0),rect,size.y),f.x),
                        mix(bladeTexel(a+ivec2(0,1),rect,size.y),bladeTexel(a+1,rect,size.y),f.x),f.y);
        if (leaf.a < 0.0001) continue;
        vec2 sourceUv = home/vec2(size);
        vec4 light = texture(lightAtlas,vec2(sourceUv.x,0.5+0.5*sourceUv.y));
        vec3 blade = illuminate(leaf.rgb/leaf.a,light,pixel/vec2(size),0.0);
        float along = clamp(q.x/bladeLength,0.0,1.0);
        float lateral = clamp(q.y/max(5.0,0.27*bladeLength),-1.0,1.0);
        blade *= 1.0+along*(2.2*pose.y*lateral + 0.12*pose.z*lateral*pose.w);
        float frost = (1.0-smoothstep(0.15,0.42,sceneState.y))*frostGain;
        if (frost > 0.0 || pose.z > 0.0)
        {
            ivec2 p = ivec2(floor(home));
            int band = int(clamp(round(0.039*bladeLength),2.0,5.0));
            float margin = 1.0-min(min(bladeAlpha(p+ivec2(band,0),rect,size.y),bladeAlpha(p-ivec2(band,0),rect,size.y)),
                                   min(bladeAlpha(p+ivec2(0,band),rect,size.y),bladeAlpha(p-ivec2(0,band),rect,size.y)));
            float variation = noise(home/8.5+float(i)*13.3);
            float luma = dot(blade,vec3(0.2126,0.7152,0.0722));
            float bladeOnly = smoothstep(3.0,12.0,q.x);
            if (pose.z > 0.0)
            {
                float rolled = 0.5+0.5*lateral*pose.w;
                float dryEdge = bladeOnly*pose.z*(0.045*along + margin*(0.15+0.27*variation+0.10*rolled));
                blade = mix(blade,vec3(luma),0.13*bladeOnly*pose.z);
                blade = mix(blade,luma*vec3(1.52,0.87,0.34),dryEdge);
                blade *= 1.0-0.095*bladeOnly*pose.z*smoothstep(0.20,0.65,luma);
                blade += light.b*zoneIntensity.b*pose.z*vec3(0.022,0.0022,0.0004);
            }
            if (frost > 0.0)
            {
                float needles = crystal(home+float(i)*17.0,12.0);
                float flecks = smoothstep(0.36,0.70,variation)*(0.24+0.52*needles);
                float ice = frost*bladeOnly*(margin*flecks + 0.06*needles*smoothstep(0.07,0.32,luma));
                blade = mix(blade,vec3(0.38,0.61,0.70)+0.36*luma,ice);
            }
        }
        if (jungleWeatherEnabled != 0)
            blade = applyJungleWeatherLeaf(blade,sourceUv,clamp((home-bounds.xy)/bounds.zw,0.0,1.0),
                jungleWeatherSurface.x,jungleWeatherSurface.y,jungleWeatherLight.x,jungleWeatherIceAndAir.x);
        scene = mix(scene,blade,leaf.a*leafOpacity[i]);
    }
    return scene;
}

float segmentDistance(vec2 point, vec2 start, vec2 end)
{
    vec2 line = end-start, offset = point-start;
    return length(offset-line*clamp(dot(offset,line)/dot(line,line),0.0,1.0));
}

#include "JungleElectricalSweep.glsl"
#include "JungleLadybug.glsl"
#include "JungleWeatherLight.glsl"
#include "JungleWeatherParticles.glsl"
#include "ThermalrightWeather.glsl"

vec3 cableReflection(vec2 uv, vec2 center, vec2 radius, vec4 source)
{
    vec2 offset = (uv-center)/radius;
    float falloff = 1.0-smoothstep(0.0, 1.0, dot(offset,offset));
    return source.rgb * source.a * falloff;
}

vec3 thermalrightCableHeat(vec3 visible, vec2 uv)
{
    // Keep the five pools on the cable run and its neighbouring hardware.
    vec3 light = cableReflection(uv,vec2(0.45,0.25),vec2(0.38,0.106),pm128Heat[0])
               + cableReflection(uv,vec2(0.30,0.56),vec2(0.34,0.142),pm128Heat[1])
               + cableReflection(uv,vec2(0.55,0.765),vec2(0.37,0.080),pm128Heat[2])
               + cableReflection(uv,vec2(0.48,0.405),vec2(0.23,0.087),pm128Heat[3])
               + cableReflection(uv,vec2(0.77,0.405),vec2(0.23,0.087),pm128Heat[4]);
    float material = sqrt(clamp(dot(visible,vec3(0.2126,0.7152,0.0722)),0.0,1.0));
    return visible + mix(0.045,0.255,material) * max(vec3(0.0),1.0-visible) * min(light,vec3(1.0));
}

vec3 drawJungleDew(vec3 color, vec2 pixel, float age, float variant)
{
    if (age <= 0.0 || age >= 1.0) return color;

    // Keep the bead on a vertical rail inside the glass, clear of the labels.
    vec2 start = mix(vec2(494.0, 123.0), vec2(880.0, 144.0), variant);
    vec2 offset = pixel - start;
    if (abs(offset.x) > 7.0 || offset.y < -9.0 || offset.y > 38.0) return color;

    float slide = smoothstep(0.35, 0.96, age);
    vec2 p = offset - vec2(0.0, 27.0 * slide);
    vec2 radii = vec2(2.45, 3.9 + 2.0 * sin(3.14159265 * slide));
    float silhouette = 1.0 - smoothstep(0.72, 1.13, length(p / radii));
    float glint = 1.0 - smoothstep(0.20, 1.25, length((p - vec2(-0.75, -1.75)) / vec2(1.5, 2.1)));
    float presence = smoothstep(0.0, 0.24, age) * (1.0 - smoothstep(0.83, 1.0, age));
    vec3 bead = color * (0.64 + 0.23 * smoothstep(-2.0, 3.0, p.y)) +
        vec3(0.46, 0.66, 0.78) * glint;
    return mix(color, bead, silhouette * presence);
}

void main()
{
    // glReadPixels starts at the bottom of the FBO; write the first PNG scanline there.
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    ivec2 size = textureSize(texture0, 0);
    vec2 uv = gl_FragCoord.xy / vec2(size);
    vec3 mask = texelFetch(coverageMap, pixel, 0).rgb;
    vec4 front = texelFetch(frontLayer, pixel, 0);
    if (frontGain < 1.0) front.a *= frontGain;
    if (sceneState.w < 0.0)
        front = thermalrightWindFoliage(front, uv, vec2(size), mask.g);
    vec4 bgWeights = texelFetch(lightAtlas, pixel, 0);
    vec3 back = illuminate(plate(toLinear(texelFetch(texture0, pixel, 0).rgb)),bgWeights,uv,mask.b);
    vec3 optics = vec3(0.0);
    if (sceneState.w > 0.5)
        optics = opticsAt(uv);
    back = incandescent(back,gl_FragCoord.xy,optics,bgWeights.b);
    back = boardLighting(back,uv,size);
    if (sceneState.w > 0.5 && mask.r > 0.0 && front.a < 1.0 && waterGain > 0.0)
        back = water(back, gl_FragCoord.xy, uv, size, mask.r*waterGain, optics);
    vec4 fgWeights = texelFetch(lightAtlas, pixel + ivec2(0, size.y), 0);
    vec3 face = illuminate(toLinear(front.rgb),fgWeights,uv,mask.b);
    face = incandescent(face,gl_FragCoord.xy,optics,fgWeights.b);
    vec3 visible = mix(back, face, front.a);
    // G marks the visible surface eligible for frost, including the front glass or bezel.
    if (sceneState.w > 0.5 && sceneState.y < 0.49 && frostGain > 0.0)
    {
        float detail = smoothstep(0.009,0.16,fwidth(dot(visible,vec3(0.2126,0.7152,0.0722))));
        float bevel = smoothstep(0.003,0.036,fwidth(optics.r));
        if (mask.g > 0.0)
            visible = frozen(visible, gl_FragCoord.xy, mask.g*frostGain, optics, detail, bevel);
    }
    if (jungleWeatherEnabled != 0)
    {
        visible = applyJungleWeatherSurfaces(visible,uv,mask,jungleWeatherSurface.x,jungleWeatherSurface.y,
            jungleWeatherSurface.z,jungleWeatherLight.x,jungleWeatherIceAndAir.x);
        visible = applyJungleWeatherGlass(visible,gl_FragCoord.xy,mask.r);
    }
    if (sceneState.w > 2.5 && jungleIncident.x > 0.5 && incidentGain > 0.0)
    {
        vec3 beforeIncident = visible;
        if (jungleIncident.x < 1.5)
            visible = drawVrmDischarge(visible,gl_FragCoord.xy,jungleIncident.y,jungleIncident.z);
        else if (jungleIncident.x < 2.5)
            visible = drawRadiatorLadybug(visible,gl_FragCoord.xy,jungleIncident.y,jungleIncident.z);
        else if (jungleIncident.x < 3.5)
            visible = drawJungleDew(visible,gl_FragCoord.xy,jungleIncident.y,jungleIncident.z);
        if (incidentGain < 1.0) visible = mix(beforeIncident,visible,incidentGain);
    }
    if (sceneState.w > 0.5 && leafCount > 0)
        visible = drawJungleLeaves(visible,gl_FragCoord.xy,size);
    if (jungleWeatherEnabled != 0)
    {
        visible = applyJungleWeatherLight(visible,uv,jungleWeatherLight.x,jungleWeatherLight.y,jungleWeatherLight.z,
            jungleWeatherLight.w);
        visible = applyJungleWeatherParticles(visible,uv,sceneState.x,jungleWeatherMotion.x,jungleWeatherMotion.y,
            jungleWeatherMotion.z,jungleWeatherMotion.w,jungleWeatherSurface.w,jungleWeatherLight.x);
    }
    if (thermalrightWeatherEnabled != 0)
        visible = applyThermalrightWeather(visible, front, mask, uv, gl_FragCoord.xy);
    if (pm128HeatEnabled != 0)
        visible = thermalrightCableHeat(visible, uv);
    finalColor = vec4(toSrgb(visible), 1.0);
}
