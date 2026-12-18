float ladybugEllipse(vec2 point, vec2 radius)
{
    float edge = (length(point / radius) - 1.0) * min(radius.x, radius.y);
    return 1.0 - smoothstep(-0.65, 0.65, edge);
}

float ladybugStroke(vec2 point, vec2 a, vec2 b, float width)
{
    float edge = segmentDistance(point, a, b) - width;
    return 1.0 - smoothstep(-0.45, 0.55, edge);
}

vec3 ladybugShade(vec2 point, vec3 radius, vec3 pigment, vec2 right, vec2 forward, float lacquer)
{
    // Intersect an orthographic view ray with the upper half of the ellipsoid.
    vec2 xy = point / radius.xy;
    float z = sqrt(max(0.0, 1.0 - dot(xy, xy)));
    vec3 slope = vec3(xy, z) / radius;
    vec3 normal = normalize(vec3(right * slope.x + forward * slope.y, slope.z));
    vec3 key = normalize(vec3(-0.53, -0.65, 0.77));
    vec3 halfVector = normalize(key + vec3(0.0, 0.0, 1.0));
    float diffuse = max(dot(normal, key), 0.0);
    float gloss = pow(max(dot(normal, halfVector), 0.0), 27.0);
    float reflection = pow(max(dot(normal, normalize(vec3(0.56, 0.25, 0.8))), 0.0), 15.0);
    float bounce = pow(1.0 - clamp(normal.z, 0.0, 1.0), 3.0);
    return pigment * (vec3(0.22, 0.24, 0.25) + diffuse * vec3(0.92, 0.76, 0.57))
        + lacquer * (gloss * vec3(0.64, 0.57, 0.43) + reflection * vec3(0.060, 0.104, 0.092))
        + bounce * vec3(0.025, 0.023, 0.014);
}

vec3 drawRadiatorLadybug(vec3 scene, vec2 pixel, float age, float variant)
{
    if (age >= 1.0 || any(lessThan(pixel, vec2(140.0, 26.0))) || any(greaterThan(pixel, vec2(279.0, 382.0))))
        return scene;

    // Start under the top leaf and follow the fins toward the chamfered lower edge.
    const float pi = 3.14159265;
    float seconds = age * 30.0;
    float travel = age + 0.009 * sin(3.0 * pi * age) * sin(pi * age);
    float drift = 6.0 + 6.0 * variant;
    vec2 center = vec2(167.0 + 75.0 * travel + drift * sin(pi * travel) + 4.0 * sin(2.0 * pi * travel),
                       55.0 + 302.0 * travel);
    float gait = seconds * 1.28;
    center.x += 0.52 * sin(gait * 2.0 * pi);
    vec2 offset = pixel - center;
    if (any(greaterThan(abs(offset), vec2(23.0))))
        return scene;

    vec2 forward = normalize(vec2(75.0 + pi * drift * cos(pi * travel) + 8.0 * pi * cos(2.0 * pi * travel), 302.0));
    vec2 right = vec2(forward.y, -forward.x);
    vec2 p = vec2(dot(offset, right), dot(offset, forward));
    p.x += 0.35 * sin(gait * 2.0 * pi) * p.y / 16.0;

    // A soft cast shadow and tighter contact shadow anchor the body to the metal.
    float castShadow = 1.0 - smoothstep(0.26, 1.07, length((p - vec2(2.1, 1.4)) / vec2(13.7, 18.1)));
    float contact = 1.0 - smoothstep(0.36, 1.07, length((p + vec2(-0.9, 1.6)) / vec2(9.6, 12.4)));
    vec3 surface = scene * (1.0 - 0.34 * castShadow - 0.24 * contact);

    // Plant three feet while the other three swing forward. Feet briefly lift during the swing.
    float legs = 0.0, legLight = 0.0;
    for (int pair = 0; pair < 3; pair++)
    {
        float row = float(pair) - 1.0;
        for (int side = 0; side < 2; side++)
        {
            float signX = 2.0 * float(side) - 1.0;
            float phase = fract(gait + 0.5 * float(pair + side));
            float swing = smoothstep(0.60, 1.0, phase);
            float reach = 3.1 - 6.2 * min(phase / 0.60, 1.0) + 6.2 * swing;
            float lift = sin(pi * swing);
            vec2 joint = vec2(signX * 6.0, 5.3 * row + 1.0);
            vec2 knee = vec2(signX * (10.6 - 0.85 * lift), joint.y + 1.25 * row + 0.5 * reach);
            vec2 foot = vec2(signX * (13.3 - 1.05 * abs(row) - 1.4 * lift), joint.y + 3.4 * row - 0.5 + reach);
            legs = max(legs, max(ladybugStroke(p, joint, knee, 0.75), ladybugStroke(p, knee, foot, 0.53)));
            vec2 litSide = p + vec2(0.20, 0.33);
            legLight = max(legLight, ladybugStroke(litSide, joint, knee, 0.36) * (0.5 + 0.5 * lift));
        }
    }
    vec2 antenna = vec2(abs(p.x), p.y);
    vec2 antennaBend = vec2(3.7 + 0.35 * sin(seconds * 5.7), 19.2);
    vec2 antennaTip = vec2(5.7 + 0.40 * sin(seconds * 5.7 + 0.7), 21.5);
    float feelers = max(ladybugStroke(antenna, vec2(1.8, 15.5), antennaBend, 0.43),
                        ladybugStroke(antenna, antennaBend, antennaTip, 0.32));
    surface = mix(surface, vec3(0.018, 0.014, 0.011) + legLight * vec3(0.098, 0.064, 0.033), max(legs, feelers));

    vec2 head = p - vec2(0.0, 13.2);
    vec3 headShape = vec3(4.4, 3.75, 2.0);
    float eyes = ladybugEllipse(vec2(abs(head.x) - 3.2, head.y - 0.8), vec2(0.95, 1.35));
    vec3 headPigment = mix(vec3(0.030, 0.024, 0.018), vec3(0.007, 0.006, 0.005), eyes);
    surface = mix(surface, ladybugShade(head, headShape, headPigment, right, forward, 0.33), ladybugEllipse(head, headShape.xy));

    vec2 collar = p - vec2(0.0, 8.8);
    vec3 collarShape = vec3(7.7, 5.6, 3.0);
    float cheeks = ladybugEllipse(vec2(abs(collar.x) - 4.65, collar.y - 2.1), vec2(1.67, 1.98));
    vec3 collarPigment = mix(vec3(0.028, 0.024, 0.020), vec3(0.49, 0.38, 0.20), cheeks);
    surface = mix(surface, ladybugShade(collar, collarShape, collarPigment, right, forward, 0.30), ladybugEllipse(collar, collarShape.xy));

    vec2 wing = p + vec2(0.0, 2.45);
    vec3 wingShape = vec3(10.2, 12.9, 6.2);
    vec2 sideWing = vec2(abs(wing.x), wing.y);
    float spots = ladybugEllipse(wing - vec2(0.0, 8.65), vec2(1.65, 1.45));
    spots = max(spots, ladybugEllipse(sideWing - vec2(5.4, 3.9), vec2(1.61, 1.96)));
    spots = max(spots, ladybugEllipse(sideWing - vec2(6.6, -1.5), vec2(1.55, 2.10)));
    spots = max(spots, ladybugEllipse(sideWing - vec2(3.85, -7.05), vec2(1.78, 1.78)));
    float seam = 1.0 - smoothstep(0.22, 0.84, sideWing.x);
    float red = smoothstep(-0.9, 1.0, (wing.y - 0.48 * wing.x) / 12.9);
    vec3 scarlet = mix(vec3(0.57, 0.016, 0.008), vec3(0.86, 0.073, 0.015), red);
    vec3 pigment = mix(scarlet * (1.0 - 0.68 * seam), vec3(0.011, 0.010, 0.008), spots);
    vec3 shell = ladybugShade(wing, wingShape, pigment, right, forward, 1.0 - 0.55 * seam);
    surface = mix(surface, shell, ladybugEllipse(wing, wingShape.xy));

    // The lower fin ends overlap the insect as it crawls into the dark gap.
    float lip = 285.0 + 0.70 * (pixel.x - 177.0);
    float behindFin = smoothstep(0.86, 0.93, age) * smoothstep(-1.0, 1.75, pixel.y - lip);
    float visibility = smoothstep(0.0, 0.037, age) * (1.0 - smoothstep(0.97, 1.0, age));
    return mix(scene, surface, visibility * (1.0 - behindFin));
}
