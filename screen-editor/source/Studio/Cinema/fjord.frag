// The plate and the camera share a 2:1 frame. Y grows down, world up is +Y.
// Fjord.screenscene drives fillPower (aurora), waves and fall (snow).
// Wind advects the mist and flakes. GpuScene draws both passes of the buoy.
uniform float windTravel; // Integral of signed wind velocity in simulation time.
const float horizon = .604;
const float focal = .95;

vec3 plate(vec2 uv) { return textureLod(texture0, uv, 0.).rgb; }

vec3 hash3(vec2 cell) {
    vec3 p = fract(cell.xyx * vec3(.1031, .1030, .0973));
    p += dot(p, p.yzx + 33.33);
    return fract((p.xxy + p.yzz) * p.zyx);
}

float noise1(float x) {
    float i = floor(x), f = fract(x);
    return mix(hash3(vec2(i, 1.)).x, hash3(vec2(i + 1., 1.)).x, f*f*(3.-2.*f));
}

float noise2(vec2 p) {
    vec2 i = floor(p), f = fract(p);
    f = f*f*(3.-2.*f);
    return mix(mix(hash3(i).x, hash3(i+vec2(1,0)).x, f.x),
               mix(hash3(i+vec2(0,1)).x, hash3(i+1.).x, f.x), f.y);
}

// Coarse skyline of fjord.png in source pixels.
float skyline(float u) {
    const float ridge[65] = float[65](
        331.,319.,298.,295.,292.,281.,262.,268.,289.,274.,305.,314.,292.,327.,354.,372.,
        352.,380.,381.,366.,365.,383.,413.,419.,413.,423.,415.,431.,437.,442.,443.,447.,
        445.,433.,422.,425.,421.,420.,392.,354.,341.,332.,335.,324.,310.,296.,250.,236.,
        241.,244.,259.,244.,234.,228.,220.,242.,216.,170.,180.,191.,204.,208.,229.,251.,273.);
    float x = clamp(u, 0., 1.)*64.;
    int i = min(63, int(x));
    return mix(ridge[i], ridge[i+1], x-float(i))/887.;
}

// Use the original photograph to resolve the rocks in the uncertainty band.
float skyMask(vec2 uv, vec3 color) {
    float d = (uv.y-skyline(uv.x))*887.;
    if (abs(d) > 24.) return step(d, 0.);
    vec3 clear = plate(vec2(.49, min(.503, uv.y)));
    clear += vec3(.024,.043,.063) * max(0., 1.-2.4*uv.x);
    vec3 detail = color - plate(uv - vec2(.001,.002));
    float error = length(color-clear) + .62*length(detail);
    return 1. - smoothstep(.042, .102, error + d*.0016);
}

// A luminous sheet in the horizontal XZ plane, in units of 100 km. The
// magnetic field sweeps this folded curve up through the emitting altitudes.
vec2 fieldLine(float s, float t) {
    float a = 7.6*s + 2.10 + .34*sin(.23*t);
    float b = 13.8*s + .62 + .64*sin(.31*t);
    return vec2(3.68*s + 1.16*sin(a) + .18*sin(b),
                2.43 + 1.30*cos(3.6*s-.58) + .85*cos(a+.66)
                - .21*cos(b+.06) + .17*sin(24.*s+2.7+.45*t));
}

vec3 aurora(vec3 ray) {
    // Shear into field-aligned coordinates. All the altitudes along a given
    // field line then share the same fine particle streams.
    vec2 ground = ray.xz - ray.y*vec2(-.34,-.28);
    float inv = 1./length(ground);
    vec2 dir = ground*inv, side = vec2(dir.y,-dir.x);
    float rise = ray.y*inv;
    float t = sceneTime;
    float u = ground.x/ground.y;
    float flow = u + .08*noise1(5.*u+.12*t) + .016*noise1(22.*u-.19*t)
               + .007*noise2(vec2(17.*u,9.*rise-.27*t));
    float threads = .45*noise1(41.*flow-.29*t) + .30*noise1(93.*flow+.48*t)
                  + .25*noise1(274.*flow-.76*t);
    float rayStrength = .27 + 2.5*threads*threads;
    float folds = noise1(9.*u+.24*t);
    float edge = 1. + .094*(folds-.5) + .027*(noise1(36.*u-.25*t)-.5);
    float activity = (.49+1.1*noise1(u*4.-.17*t))*(.51+.96*folds);
    vec3 energy = vec3(0.);
    float column = 0.;
    const int steps = 56;
    vec2 a = fieldLine(-1.1,t);
    float da = dot(a,side);
    for (int i=1; i<=steps; ++i) {
        float s = 2.2*float(i)/float(steps)-1.1;
        vec2 b = fieldLine(s,t);
        float db = dot(b,side);
        float distanceToRay = max(min(da,db),-max(da,db));
        if (distanceToRay<.38) {
            // Integrate the transverse volume density w^2/(2*(d^2+w^2)^1.5)
            // over each segment. This stays finite even at grazing incidence.
            vec2 width = vec2(.042,.18);
            vec2 aa = sqrt(da*da+width*width), bb = sqrt(db*db+width*width);
            vec2 mass = .5*length(b-a)*(1.+(width*width-da*db)/(aa*bb))/(aa+bb);
            mass *= 1.-smoothstep(.24,.38,distanceToRay);
            vec2 p = mix(a,b,aa.x/(aa.x+bb.x));
            float height = rise*dot(p,dir)-edge + .048*sin(6.7*p.y-.27*t);
            float h = max(0.,height);
            float green = smoothstep(-.067,.037,height)*exp2(-h*10.);
            float blue = smoothstep(.05,.36,h)*exp2(-h*3.8);
            float halo = exp2(-abs(height)*6.5);
            float tint = .5+.5*sin(p.x*2.7 + p.y*3.6 + .22*t);
            vec3 lower = mix(vec3(.21,1.71,.66),vec3(.076,1.43,1.30),tint);
            vec3 upper = mix(vec3(.92,.38,1.28),vec3(.47,.21,.97),tint);
            vec3 ion = lower*green*mix(1.,rayStrength,.29) + upper*blue*rayStrength;
            float emission = .76+.24*sin(4.5*p.x+6.6*p.y+.5*t);
            energy += emission*(mass.x*ion + mass.y*halo*.39*lower);
            column += mass.x*exp2(-abs(height)*1.6);
        }
        a = b;
        da = db;
    }
    return 1. - exp(-energy * activity * (1.78*lamps.y)/(1.+.42*column));
}

// Project a camera ray onto the water in world space. Sum the analytic
// slopes of travelling waves, filtering out wavelengths below a pixel.
vec3 waveNormal(vec2 p, float footprint) {
    vec2 slope = vec2(0.);
    float k = 1.85;
    float t = sceneTime*(1.+.14*abs(air.x));
    for (int i=0; i<13; ++i) {
        float j = float(i);
        vec2 dir = normalize(vec2(.65*sin(2.4*j+1.6)+.14*air.x, 1.));
        float phase = k*dot(dir,p) + t*sqrt(1.9*k)*cos(j*3.81) + 13.7*j;
        float band = 1.-smoothstep(.63,2.4,k*footprint);
        slope += dir * (band*cos(phase)) * (.68+.066*j);
        k *= 1.494;
    }
    return normalize(vec3(-slope.x,1.,-slope.y) * vec3(.06*air.y,1.,.092*air.y));
}

float coast(float x) {
    // The pier is nearer than the shoreline on either side.
    return .630 + .014*smoothstep(.35,.47,x)
                + .012*smoothstep(.52,.61,x) - .011*smoothstep(.79,.96,x);
}

vec3 fjord(vec2 uv, vec3 ray, float bank) {
    float depth = -ray.y;
    vec2 p = ray.xz/depth;
    vec3 n = waveNormal(p, focal/(480.*depth*depth));
    vec3 r = reflect(ray,n);
    vec2 mirror = vec2(.5,horizon) + vec2(.5,-1.)*focal*r.xy/max(r.z,.25);
    vec2 offset = mirror - vec2(uv.x,2.*horizon-uv.y);
    float fresnel = .021 + .979*pow(1.-clamp(dot(n,-normalize(ray)),0.,1.),5.);
    vec2 lookup = uv + offset * vec2(.60,-.33);
    lookup.y = max(bank+.006,lookup.y);
    vec2 footprint = vec2(.00072,.0035)*(1.+air.y*3.);
    vec3 water = .5*plate(lookup)+.25*(plate(lookup+footprint)+plate(lookup-footprint));
    // Unresolved capillary waves scatter light across the reflected ridge.
    float spread = .047 + .13*air.y;
    float sky = smoothstep(-spread,spread,skyline(mirror.x)-mirror.y);
    // Preserve the photographed window colours. Break their long gold paths
    // into glints using the same facets that reflect the mountains and aurora.
    float gain = sqrt(lamps.z/1.2); // rimPower, at unity in the gallery preset
    float gold = smoothstep(.08,.58,water.r-water.b);
    float glint = smoothstep(-.045,.055,n.z);
    water = mix(water, vec3(.048,.10,.20), gold*max(0.,1.-gain));
    water *= 1.+gold*(.38*(lamps.z-1.)+.7*(glint-.5));
    water += vec3(1.,.48,.08)*gold*glint*.13*gain;
    vec3 glow = plate(vec2(lookup.x, mix(bank+.005,lookup.y,.62)));
    water += vec3(1.,.49,.12)*max(0.,glow.r-glow.b)*.26*lamps.z*glint;
    float distant = smoothstep(.03,.14,depth);
    vec3 land = .25*(plate(mirror+footprint*4.)+plate(mirror-footprint*4.)
                   + plate(mirror+footprint*1.5)+plate(mirror-footprint*1.5));
    land = min(land,vec3(.46,.60,.83))*vec3(.45,.48,.56);
    water = mix(water,land,.31*distant*(1.-gold)*gain);
    water *= .93+.25*fresnel;
    if (gain>0. && sky>0. && r.y>0. && r.z>.25) {
        vec3 light = aurora(r) * sky * (.40+.50*fresnel)*gain;
        water += (1.-water)*light;
    }
    return water;
}

float mist(vec2 uv) {
    float x = uv.x-.007*windTravel;
    float haze = noise2(vec2(x*7.,uv.y*44.));
    float wisps = noise2(vec2(x*21.,uv.y*118.)+vec2(.047*sceneTime,0.));
    float height = (uv.y-.596+.020*(haze-.5))*26.;
    float village = smoothstep(.44,.55,uv.x)*(1.-smoothstep(.75,.86,uv.x));
    return exp(-height*height) * (.17*haze+.12*wisps)*(1.-.91*village);
}

float snow(vec2 uv) {
    if (lamps.w<.5 || air.z<=0.) return 0.;
    float light = 0.;
    for (int i=0; i<5; ++i) {
        float z = float(i);
        float scale = exp2(.65*z);
        float speed = .48+.08*z;
        float t = sceneTime*speed;
        vec2 p = uv*vec2(960,480)/(27.*scale) - vec2(.66*speed*windTravel,t);
        p.x += .18*sin(2.*t+z*13.+uv.y*4.);
        vec3 seed = hash3(floor(p)+z*51.);
        vec2 center = .21+.58*seed.xy + vec2(.12,.06)*sin(t*3.+seed.yx*53.);
        vec2 delta = (fract(p)-center)*(27.*scale);
        delta.x -= .12*air.x*delta.y;
        delta.y *= .89;
        float radius = .69+scale*(.18+.36*seed.x);
        float alpha = smoothstep(-.055,.055,air.z-seed.z)*smoothstep(0.,.04,air.z);
        float focus = .23+.35*seed.y-.13*smoothstep(2.,4.,z);
        light += alpha * exp(-dot(delta,delta)/(radius*radius)) * focus;
    }
    return light;
}

vec3 landscape(vec2 uv) {
    vec3 ray = vec3(2.*uv.x-1.,horizon-uv.y,focal);
    float bank = coast(uv.x);
    vec3 color = plate(uv);
    if (uv.y>bank) {
        color = mix(color,fjord(uv,ray,bank),smoothstep(bank,bank+.024,uv.y));
    } else {
        float sky = skyMask(uv,color);
        if (sky>0.) color += sky*(1.-color)*aurora(ray);
    }
    if (abs(uv.y-.596)<.15) color = mix(color,vec3(.36,.57,.72),mist(uv));
    return mix(color,vec3(.81,.93,1.),min(.72,snow(uv)));
}
