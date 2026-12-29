// Image-plane distances are in units of the 480 px frame height.
// The terrain and weather coordinates below are in planet radii.
const float radius = 2.16;
const float camera = 1.22;
const float focal = sqrt(camera * camera - 1.0);
const float cloudTop = 1.00115;
const vec3 axis = normalize(vec3(0.24, 1.0, -0.12));
const mat3 turn = mat3(0.0, 0.8, 0.6, -0.8, 0.36, -0.48, -0.6, -0.48, 0.64);

mat2 rotateBy(float a)
{
    float c = cos(a), s = sin(a);
    return mat2(c, s, -s, c);
}

vec3 spin(vec3 p, float angle)
{
    float c = cos(angle);
    return p * c + cross(axis, p) * sin(angle) + axis * dot(axis, p) * (1.0 - c);
}

// Integer interpolation lattice. One vector hash gives all corners of a face.
vec4 random4(uvec4 x)
{
    x ^= x >> 16u;
    x *= 0x7feb352du;
    x ^= x >> 15u;
    x *= 0x846ca68bu;
    return vec4(x ^ (x >> 16u)) * (1.0 / 4294967296.0);
}

float field(vec3 p)
{
    uvec3 i = uvec3(ivec3(floor(p)));
    vec3 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    const uint row = 317u, plane = 15731u;
    uvec4 h = i.x + i.y * row + i.z * plane + uvec4(0u, 1u, row, row + 1u);
    vec4 v = mix(random4(h), random4(h + plane), f.z);
    vec2 a = mix(v.xz, v.yw, f.x);
    return 2.0 * mix(a.x, a.y, f.y) - 1.0;
}

// Antialias the last octaves as the footprint elongates at the limb.
float detail(vec3 p, float footprint)
{
    float sum = 0.0, a = 1.0;
    for (int i = 0; i < 5; ++i)
    {
        if (footprint > 1.1) break;
        sum += a * field(p) * (1.0 - smoothstep(0.35, 1.1, footprint));
        p = turn * p * 2.07 + 13.7;
        a *= 0.54;
        footprint *= 2.07;
    }
    return sum;
}

float stars(vec2 p, float size, float rarity)
{
    vec2 cell = floor(p / size);
    uvec2 id = uvec2(ivec2(cell));
    vec4 r = random4(id.x + id.y * 1789u + uvec4(3u, 151u, 227u, 449u));
    vec2 d = (fract(p / size) - 0.18 - r.xy * 0.64) * size;
    float power = pow(r.z, rarity);
    float rr = dot(d, d);
    return power * (exp(-rr / (0.32 + r.w * 0.68)) + 0.075 * exp(-rr * 0.087));
}

vec3 cosmos(vec2 p)
{
    vec2 st = p * 480.0 + vec2(0.85, -0.22) * sceneTime;
    vec3 dust = vec3(st * 0.006, 7.3);
    float lane = dust.y + 0.82 * dust.x - 4.35 + 0.35 * field(dust);
    vec3 c = vec3(0.006, 0.011, 0.028);
    c += vec3(0.052, 0.065, 0.107) * exp(-lane * lane * 2.3)
       * max(0.0, 0.63 + 0.55 * detail(dust * 1.6, 0.01));
    c += vec3(0.57, 0.73, 1.0) * (0.32 * stars(st, 9.0, 3.5) + 1.36 * stars(st, 40.0, 3.0));
    c += vec3(0.92, 0.83, 0.68) * stars(st, 23.0, 5.0);
    return c;
}

// Distort the pressure field before adding fine billows. The same weather
// function is evaluated at the view ray and at the shadow ray's shell hit.
float weather(vec3 p, float pixel, bool shadow)
{
    p = spin(p, 0.00565 * sceneTime + 0.003 * air.x);
    vec3 local = p;
    vec3 delta = p - vec3(-0.033, 0.289, 0.9567);
    float d2 = dot(delta, delta);
    float storm = exp(-d2 * 1030.0);
    float twist = (4.47 + 0.27 * sin(sceneTime * 0.23)) * storm;
    p.xy += rotateBy(twist) * delta.xy - delta.xy;

    vec3 q = p * 24.5;
    vec3 shear = vec3(field(q + 7.2), field(q - 32.0), field(q + 81.6));
    q += shear * 0.6 + 0.105 * vec3(field(q * 3.3), field(q * 3.3 - 24.7), 0.0);
    float front = field(q) + 0.52 * field(turn * q * 2.2);
    q.y *= 1.54;
    float whorl = field(turn * q * 3.7);
    float cover = 0.142 + front + 0.36 * whorl + (air.z - 0.5) * 0.44;
    cover += 0.77 * storm - 1.45 * exp(-d2 * 108000.0);
    vec3 billows = turn * (local * 452.0 + q * 2.5 + 2.75 * shear);
    float cirrus = field(turn * (q * vec3(1.7, 6.6, 2.8)) + 14.3);
    float fine = shadow ? field(billows) : detail(billows, pixel * 406.0);
    return cover + 0.445 * fine + 0.17 * cirrus;
}

// Population follows lowlands and coasts. Thin, irregular transport corridors
// connect clusters of points at two scales and share a broader amber halo.
vec3 settlements(vec3 p, float h, float pixel)
{
    float towns = field(66.0 * p) + 0.69 * field(p * 162.0) + 0.44 * field(383.0 * p);
    float coast = 1.0 - smoothstep(0.0, 0.23, h);
    float populated = smoothstep(0.0, 0.85, towns + 0.37 * coast)
                    * (1.0 - smoothstep(0.48, 1.04, h));
    // Broaden the narrow road profile at approximately constant integrated light.
    float links = field(turn * p * 104.0) + 0.14 * field(p * 368.0);
    float road = 0.75 * exp(-176.0 * links * links);
    float blocks = field(p * 765.0);

    // Filter before thresholding. Rotation moves points across the spin axis,
    // so the coarser octave can retain full resolution along the axis.
    vec3 broad = turn * (730.0 * p + (1760.0 - 730.0) * dot(p, axis) * axis);
    float fine = 1.0 - smoothstep(0.25, 1.0, pixel * 1760.0);
    // Preserve noise variance through the transition so the lights stay on.
    vec2 weights = normalize(vec2(1.0 - fine, fine));
    float points = dot(weights, vec2(field(broad), field(turn * p * 1760.0)));
    float lampsOn = smoothstep(0.32, 0.93, points + 0.6 * blocks + 0.3 * road);
    float light = populated * (0.13 + 0.17 * blocks + 0.41 * road + 2.0 * lampsOn);
    light += 0.18 * populated * (0.7 + 0.56 * field(p * 325.0));
    light = mix(light, 0.34 * populated, smoothstep(0.00055, 0.0016, pixel));
    return vec3(1.0, 0.53, 0.099) * max(light, 0.0) + vec3(0.0, 0.09, 0.114) * light * light;
}

vec3 surface(vec3 n, vec3 view, vec3 light, float pixel, float sunX)
{
    float day = dot(n, light);
    float sunny = smoothstep(-0.02, 0.16, day);
    float diffuse = sqrt(smoothstep(-0.068, 0.18, day));
    vec3 warm = mix(vec3(1.12, 0.41, 0.19), vec3(1.0, 1.0, 1.03), smoothstep(-0.04, 0.13, day));

    // The fields live in the rotating planet's coordinates, without UV seams.
    float longitude = 1.248 + 0.0048 * sceneTime;
    vec3 p = spin(n, longitude);
    vec3 plate = 6.7 * p;
    plate += 0.22 * vec3(field(plate * 2.1), field(plate * 2.1 + 9.3), field(plate * 2.1 - 4.4));
    float h = detail(plate, pixel * 6.7) - 0.025 + 0.12 * field(50.0 * p);
    float rock = detail(p * 134.0, pixel * 134.0);
    h += 0.115 * rock + 0.041 * field(turn * p * 478.0);
    float land = smoothstep(-0.012, 0.013 + 24.0 * pixel, h);
    float mountain = smoothstep(0.074, 0.55, h + 0.12 * rock);
    float ridge = (1.0 - abs(rock)) * mountain;
    float slope = 0.0;
    if (mountain > 0.0 && diffuse > 0.0)
    {
        float facing = detail(p * 134.0 + 0.14 * spin(light, longitude), pixel * 134.0);
        slope = (abs(facing) - abs(rock)) * 1.67 * mountain;
    }
    vec3 earth = mix(vec3(0.153, 0.288, 0.208), vec3(0.52, 0.445, 0.338), mountain);
    earth = mix(earth, vec3(0.91, 0.9, 0.88), smoothstep(0.86, 1.19, h + 0.35 * ridge));
    earth *= clamp(0.84 + 0.34 * rock + slope, 0.27, 1.52);

    float shelf = exp(11.0 * min(h, 0.0));
    vec3 ocean = mix(vec3(0.011, 0.19, 0.413), vec3(0.055, 0.53, 0.59), shelf);
    // Glints on wave facets are stretched along the solar meridian.
    vec3 reflection = reflect(-view, n);
    vec2 facet = reflection.xz - vec2(sunX, -0.23);
    float chop = (0.73 * field(turn * p * 1236.0) + 0.36 * field(p * 673.0))
                * (1.0 - smoothstep(0.00042, 0.0011, pixel));
    facet += 0.028 * vec2(chop, rock);
    float shine = exp(-161.0 * facet.x * facet.x - 18.0 * facet.y * facet.y);
    ocean = mix(ocean, vec3(0.45, 0.39, 0.23), 0.72 * shine);
    ocean += vec3(1.0, 0.781, 0.536) * shine * (0.94 + 0.43 * chop) * lamps.x;
    vec3 ground = mix(ocean, earth, land);
    ground *= diffuse * mix(vec3(0.45, 0.62, 1.0), warm, sunny) * (0.885 + 0.105 * lamps.x);
    ground += vec3(0.013, 0.032, 0.066) * (1.0 + 0.22 * rock + 0.13 * mountain);

    // The two positive roots place the clouds on a higher sphere. A coarser
    // shadow sample costs less and softens the penumbra on the ground.
    float mu = dot(view, n);
    float shell = cloudTop * cloudTop - 1.0;
    vec3 top = n + view * (sqrt(mu * mu + shell) - mu);
    float density = weather(top / cloudTop, pixel, false);
    float cloud = smoothstep(-0.092, 0.84, density) * mix(0.67, 1.0, diffuse);
    float relief = 0.0;
    if (day > 0.0 && cloud < 1.0)
    {
        vec3 shadow = n + light * (sqrt(day * day + shell) - day);
        float shade = weather(shadow / cloudTop, pixel, true);
        ground *= 1.0 - 0.52 * smoothstep(0.08, 0.87, shade) * smoothstep(0.0, 0.05, day);
    }
    if (day > 0.0 && cloud > 0.0)
    {
        float ahead = weather(top / cloudTop + 0.00115 * light, pixel, false);
        relief = clamp(density - ahead, -0.46, 0.46) * smoothstep(0.0, 0.042, day);
    }
    if (day < 0.04 && land > 0.0)
        ground += settlements(p, h, pixel) * lamps.z * land * (1.0 - smoothstep(-0.055, 0.04, day));

    vec3 clouds = vec3(0.056, 0.103, 0.184) * (1.0 + 0.48 * relief);
    vec3 sunlight = mix(vec3(1.0, 0.535, 0.29), vec3(0.945, 0.98, 1.0), smoothstep(-0.02, 0.145, day));
    clouds += sunlight * smoothstep(-0.072, 0.085, day)
            * clamp(0.434 + 0.417 * density + 0.63 * relief, 0.22, 1.2);
    vec3 combined = mix(ground, clouds, cloud);
    float haze = exp(-4.2 * mu) * diffuse;
    return mix(combined, vec3(0.34, 0.585, 1.02), 0.293 * haze);
}

vec3 sunrise(vec2 d, float altitude, float rise)
{
    float r = length(d);
    float above = smoothstep(-0.002, 0.005, altitude);
    float exposed = 0.58 + rise * 0.66;
    vec3 color = vec3(1.0, 0.45, 0.16) * (0.52 * exp(-6.8 * r) + 1.63 * exp(-17.0 * r));
    color += vec3(1.0, 0.855, 0.61) * (2.84 * exp(-33.0 * r));
    color += vec3(0.95, 0.37, 0.071) * exp(-abs(altitude) * 23.0 - abs(d.x) * 3.3);
    color += vec3(0.86, 0.64, 0.45) * exp(-abs(d.y) * 225.0 - abs(d.x) * 4.1) * 0.66;
    float beams = pow(abs(cos(6.0 * atan(d.y, d.x + 0.000001) + 0.6)), 26.0);
    color += vec3(1.0, 0.8, 0.57) * beams * exp(-r * 19.0) * 0.37;
    color *= (0.54 + 0.445 * lamps.x) * exposed * (0.68 + 0.32 * above);
    color += vec3(4.0, 3.3, 2.6) * (1.0 - smoothstep(0.015, 0.029, r)) * above;
    return color;
}

vec3 landscape(vec2 uv)
{
    vec2 p = vec2(2.0 * uv.x, uv.y);
    vec2 center = vec2(0.55 + 0.047 * sin(0.062 * sceneTime), 2.38 + 0.014 * sin(0.14 * sceneTime));
    vec2 q = vec2(p.x - center.x, center.y - p.y) / radius;
    float altitude = (length(q) - 1.0) * radius;
    // Eclipse drives the solar elevation with world.waves, even with no water mesh.
    float rise = air.y;
    float sunX = 0.045 + 0.028 * sin(sceneTime * 0.072);
    vec2 sun = center + vec2(sunX, -sqrt(1.0 - sunX * sunX)) * radius;
    sun.y -= mix(-0.016, 0.06, rise);
    vec3 light = normalize(vec3(-0.65, 0.78, -0.156 + 0.038 * (rise - 0.5)));
    vec3 color;
    if (altitude <= 0.0)
    {
        // Analytic ray/sphere intersection, camera at (0, 0, camera).
        float z = sqrt(max(1.0 - dot(q, q), 0.0));
        vec3 n = vec3(q * focal, 1.0 + z * camera) / (camera + z);
        vec3 view = normalize(vec3(-q, focal));
        float pixel = focal / ((camera + z) * radius * 480.0 * max(0.25, sqrt(z)));
        color = surface(n, view, light, pixel, sunX);
    }
    else color = cosmos(p);

    // The optical depth falls faster on the space side of the limb.
    float lit = 1.0 - smoothstep(0.91, 2.09, p.x);
    float haze = (0.33 + 0.67 * lit) * (0.64 + 0.36 * lamps.y);
    float path = abs(altitude);
    float glow = exp(-path * (altitude > 0.0 ? 40.0 : 10.0));
    color *= smoothstep(0.0, 0.006, path);
    color = mix(color, vec3(0.053, 0.31, 0.704), clamp(glow * haze, 0.0, 1.0));
    color += haze * (vec3(0.076, 0.34, 0.64) * exp(-path * 80.0)
                   + vec3(0.33, 0.42, 0.37) * exp(-path * 215.0));
    vec2 delta = p - sun;
    float arc = exp(-3.2 * abs(delta.x) - abs(altitude) * 77.0);
    color = mix(color, vec3(1.19, 0.78, 0.37), 0.59 * arc);
    color += sunrise(delta, altitude, rise);
    vec2 edge = uv - 0.5;
    color *= 1.0 - 0.53 * dot(edge, edge);
    // A soft shoulder preserves the gold-to-white roll-off of the sun and cities.
    vec3 bright = max(color - 0.74, vec3(0.0));
    return min(color, vec3(0.74)) + 0.26 * bright / (0.26 + bright);
}
