// All coordinates are on the native Jungle plate before the camera crop.
vec2 vrmArcKnot(float index, float variant, float age)
{
    float phase = index*1.83 + 1.7*variant;
    float deflection = 4.8*sin(phase) + 3.2*cos(3.21*index+variant);
    return vec2(304.0+deflection+1.2*sin(53.0*age+phase), 141.0+12.0*index);
}

float vrmArcDistance(vec2 pixel, float variant, float age)
{
    float knot = clamp(floor((pixel.y-141.0)/12.0), 0.0, 19.0);
    vec2 before = vrmArcKnot(knot-1.0,variant,age);
    vec2 from = vrmArcKnot(knot,variant,age);
    vec2 to = vrmArcKnot(knot+1.0,variant,age);
    vec2 after = vrmArcKnot(knot+2.0,variant,age);
    return min(segmentDistance(pixel,from,to), min(
        segmentDistance(pixel,before,from),segmentDistance(pixel,to,after)));
}

float vrmBranchDistance(vec2 pixel, float y, float bend)
{
    // Fan out from the power stages into the exposed copper between SMD components.
    vec2 a = vec2(304.0,y), b = vec2(320.0,y-6.0*bend);
    vec2 c = vec2(338.0,y-6.0*bend), d = vec2(358.0,y+12.0*bend);
    vec2 e = vec2(386.0,y+12.0*bend), f = vec2(411.0,y+30.0*bend);
    return min(min(segmentDistance(pixel,a,b),segmentDistance(pixel,b,c)),
           min(min(segmentDistance(pixel,c,d),segmentDistance(pixel,d,e)),segmentDistance(pixel,e,f)));
}

vec3 drawVrmDischarge(vec3 scene, vec2 pixel, float age, float variant)
{
    if (age <= 0.0 || age >= 1.0 || pixel.x < 164.0 || pixel.x > 452.0 || pixel.y < 63.0 || pixel.y > 435.0)
        return scene;

    float row = clamp((pixel.y-141.0)/240.0,0.0,1.0);
    float directionRow = mix(row,1.0-row,variant);
    float travel = -0.12+1.58*smoothstep(0.015,0.78,age);
    float wake = travel-directionRow;
    float sweep = smoothstep(-0.105,0.036,wake)*(1.0-smoothstep(0.11,0.45,wake));
    float boardFlash = smoothstep(0.10,0.28,age)*(1.0-smoothstep(0.63,0.87,age));
    float vertical = smoothstep(81.0,138.0,pixel.y)*(1.0-smoothstep(374.0,433.0,pixel.y));
    float horizontal = smoothstep(164.0,288.0,pixel.x)*(1.0-smoothstep(364.0,452.0,pixel.x));
    float luma = sqrt(max(0.0,dot(scene,vec3(0.2126,0.7152,0.0722))));
    // Light on nearby metal lasts a little longer than the white core at the moving front.
    float reflected = vertical*horizontal*(0.28*sweep+0.05*boardFlash)*(0.18+0.82*luma);
    float field = reflected;
    float core = 0.0;

    float x = abs(pixel.x-304.0);
    if (sweep > 0.0 && x < 30.0)
    {
        float distance = vrmArcDistance(pixel,variant,age);
        float edge = smoothstep(130.0,141.0,pixel.y)*(1.0-smoothstep(381.0,392.0,pixel.y));
        float terminal = pow(0.5+0.5*cos((pixel.y-153.0)*0.174533),10.0);
        core += sweep*edge*(1.0-smoothstep(0.46,1.48,distance))*(1.28+0.5*terminal);
        field += sweep*edge*((1.0-smoothstep(0.5,7.5,distance))*0.30
                 + terminal*(1.0-smoothstep(0.0,12.0,x))*0.34);
    }

    if (pixel.x >= 300.0 && pixel.x <= 448.0)
    {
        // Foreground braided cables receive bounced light but occlude sparks on the PCB.
        float occlusion = texelFetch(frontLayer,ivec2(pixel),0).a * frontGain;
        float exposed = 1.0-smoothstep(0.15,0.86,occlusion);
        for (int branch = 0; branch < 4; ++branch)
        {
            float branchRow = float(branch)/3.0;
            float y = mix(157.0,350.0,branchRow);
            if (abs(pixel.y-y) > 39.0) continue;
            float outward = clamp((pixel.x-304.0)/110.0,0.0,1.0);
            float arrival = 0.17+0.37*mix(branchRow,1.0-branchRow,variant)+0.15*outward;
            float localAge = age-arrival;
            float discharge = smoothstep(0.0,0.038,localAge)*(1.0-smoothstep(0.096,0.22,localAge));
            if (discharge <= 0.0) continue;
            float bend = mix(1.0,-1.0,mod(float(branch)+variant,2.0));
            float distance = vrmBranchDistance(pixel,y,bend);
            core += exposed*discharge*(1.0-smoothstep(0.36,1.10,distance))*mix(1.05,0.60,outward);
            field += discharge*(1.0-smoothstep(0.0,6.0,distance))*(0.10+0.18*exposed);
        }

        if (pixel.x >= 347.0 && exposed > 0.0)
        {
            // Continue into the traced PCB layout, including the contact points at the ends.
            vec2 boardUv = pixel/vec2(textureSize(texture0,0));
            vec3 trace = texture(opticsMap,opticsLayerUv(boardUv,0.5)).rgb;
            float localAge = age-(0.31+0.29*directionRow+0.1*trace.g);
            float pulse = smoothstep(0.0,0.075,localAge)*(1.0-smoothstep(0.13,0.27,localAge));
            core += pulse*exposed*trace.r*0.93;
            field += pulse*exposed*trace.b*0.31;
        }
    }

    float endFade = 1.0-smoothstep(0.86,0.997,age);
    return scene + endFade*(core*vec3(0.78,0.91,1.0)+field*vec3(0.46,0.68,1.0));
}
