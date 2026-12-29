// Moonlit regatta. Screen Y points down, projected world Y points up.
const vec2 moon = vec2(.96, 1.36);
const float horizon = -.20;
const float pixel = 5.2 / 480.;

float sq(float x) { return x*x; }

vec3 seed(vec2 cell) {
    vec3 a = fract(cell.xyx * vec3(.1031,.1030,.0973));
    a += dot(a, a.yzx + 33.33);
    return fract((a.xxy + a.yzz) * a.zyx);
}

float field(vec2 p) {
    vec2 i = floor(p), f = fract(p);
    f = f*f*(3.-2.*f);
    return mix(mix(seed(i).x, seed(i+vec2(1,0)).x, f.x),
               mix(seed(i+vec2(0,1)).x, seed(i+1.).x, f.x), f.y);
}

float stars(vec2 p, float spacing) {
    vec2 cell = p/spacing;
    vec3 s = seed(floor(cell));
    vec2 d = (fract(cell)-.15-.70*s.xy)*(spacing/pixel);
    float hot = sq(sq(s.z));
    float blink = .80+.20*sin(sceneTime*(.6+s.y)+s.x*32.);
    float spark = exp2(-dot(d,d)/(.24+.65*hot));
    if (s.z>.973 && spacing>.2) {
        spark += .32*exp2(-min(sq(d.x),sq(d.y))*5.-.21*dot(d,d));
    }
    return spark*hot*blink;
}

// Compress features towards the limb. The dark maria and impact rims stay
// fixed on the disc while the high, thin clouds move across it.
vec3 lunarDisc(vec2 q, float r) {
    float z = sqrt(max(0.,1.-r*r));
    vec2 st = q/(.62+.38*z);
    float dust = field(37.*st);
    float basins = .57*field(3.2*st+2.7)+.28*field(8.*st)+.15*dust;
    float maria = smoothstep(.45,.67,basins+.04*st.y);
    vec2 cell = st*5.7;
    vec3 s = seed(floor(cell)+19.);
    vec2 d = fract(cell)-.28-.44*s.xy;
    float rim = length(d)-(.06+.16*sq(s.z));
    float craters = s.z*(.11*exp(-sq(rim*25.))-.13*smoothstep(0.,.08,-rim));
    float light = .92+.11*dust-.23*maria+craters+.05*st.y;
    vec3 rock = mix(vec3(1.,.986,.90),vec3(.76,.89,1.),.29+.65*maria);
    return rock*light+vec3(.14,.20,.25)*smoothstep(.88,1.,r);
}

vec3 sky(vec2 p) {
    vec2 q = (p-moon)/.95;
    float r = length(q);
    float edge = max(0.,r-1.);
    float h = p.y-horizon;
    vec3 c = mix(vec3(.20,.46,.61),vec3(.018,.035,.115),smoothstep(-.4,2.4,h));
    c += vec3(.13,.25,.29)*exp(-1.32*edge)+vec3(.21,.30,.32)*exp(-8.*edge);
    vec2 drift = p-vec2(.024*sceneTime,0.);
    float veil = field(drift*vec2(.87,4.)+1.7);
    float wisp = field(drift*vec2(2.4,13.)+vec2(-.017*sceneTime,veil));
    float belt = exp(-sq((p.y-.43*p.x-2.33+.36*veil)*2.1));
    c += vec3(.13,.20,.30)*belt*(.51*veil+.22*wisp);
    float dust = stars(p,.109)*(.32+.58*belt)+stars(p+.35,.33);
    c += vec3(.77,.90,1.)*dust*smoothstep(.25,1.35,h)*smoothstep(.98,1.26,r);
    if (r<1.01) c = mix(c,lunarDisc(q,r),1.-smoothstep(.993,1.007,r));
    float silk = smoothstep(.54,.91,.67*veil+.33*wisp);
    c = mix(c,vec3(.32,.54,.67),silk*.38*(1.-smoothstep(.6,1.9,h)));
    return c+vec3(.22,.22,.20)*exp(-h*4.);
}

// Angular ridges, then two overlapping wooded headlands. Each pine has
// a fixed root height so the branches do not lean with the rock face.
float ridge(float x) {
    vec2 h = fract((floor(x)+vec2(0.,1.))*.1031);
    h *= h+33.33;
    h = fract(2.*h*h);
    return mix(h.x,h.y,fract(x))-.5;
}

float cape(float x) { return max(.45-x,1.21*(x-1.05)); }

vec2 ledges(float x) {
    float u = cape(x)+.23*ridge(2.6*x);
    float mid = -.26+.55*smoothstep(1.70,2.06,u)+.49*smoothstep(2.52,3.04,u)
                +.61*smoothstep(3.28,4.23,u);
    float front = -.54+.73*smoothstep(3.25,3.75,u)+.86*smoothstep(4.01,4.39,u)
                  +.63*smoothstep(4.56,5.59,u);
    return vec2(mid,front)+.17*ridge(x*6.4)+.065*ridge(x*23.);
}

float forest(vec2 p, int layer) {
    float width = mix(.062,.166,float(layer));
    float i = floor(p.x/width);
    vec3 s = seed(vec2(i,21.+float(layer)));
    float x = (i+.36+.28*s.y)*width;
    float root = ledges(x)[layer];
    float v = (p.y-root)/(width*(1.15+3.1*sq(s.x)));
    float branch = (.52+.48*fract(v*5.))*(1.-v)*width*.46;
    float silhouette = branch-abs(p.x-x);
    return smoothstep(-.007,.007,silhouette)*smoothstep(-.25,.04,v)
         * smoothstep(.02,.23,root);
}

float harbor(float x) {
    return exp(-sq((x+3.08)*2.55))+.82*exp(-sq((x-3.63)*3.1));
}

vec3 shore(vec2 world) {
    vec2 p = vec2(world.x,world.y-horizon);
    float x = p.x, u = cape(x);
    float peaks = .32*ridge(1.8*x)+.14*ridge(5.2*x)+.05*ridge(20.*x);
    float farTop = .17+.52*peaks+(.19+.71*peaks)*max(0.,u)
                   +.37*max(0.,1.-abs(x+2.26)*1.7);
    vec3 c = vec3(.085,.20,.34)+vec3(.15,.23,.25)*exp(-max(0.,p.y)*3.);
    if (p.y>farTop-pixel) c = mix(c,sky(world),smoothstep(-pixel,pixel,p.y-farTop));
    if (u<1.52) return c;
    vec2 tops = ledges(x);
    float stone = ridge(x*14.-p.y*2.)+.5*ridge(x*38.+p.y);
    for (int i=0; i<2; ++i) {
        float front = float(i);
        float y = p.y-tops[i];
        float cover = 1.-smoothstep(-pixel,pixel,y);
        if (y>-.12 && y<.93) cover = max(cover,forest(p,i));
        vec3 rock = mix(vec3(.035,.095,.17),vec3(.010,.026,.057),front);
        rock += vec3(.04,.08,.105)*(stone+.45)*(.82-.44*front);
        rock += vec3(.07,.14,.16)*exp(-4.*abs(p.y))*(1.-.86*front);
        c = mix(c,rock,cover);
    }
    if (abs(p.y)<.46) {
        vec3 s = seed(vec2(floor(x*11.),5.));
        vec2 d = vec2(fract(x*11.)-.28-.44*s.z,(p.y-.05-.12*s.y)*11.);
        float glow = exp(-dot(d,d)*39.)+.21*exp(-dot(d,d)*3.);
        c += vec3(1.,.55,.16)*harbor(x)*(glow*1.7*s.x+.12*exp(-sq((p.y-.11)*7.)));
    }
    return c;
}

vec3 sea(vec2 p, float depth) {
    // At camera 0 the up vector is (0,1,-.32)/sqrt(1+.32^2).
    // Invert the mean plane, then offset the sampling depth once by the
    // GpuScene.surface displacement. No iterative surface intersection.
    float x = p.x, z = (air.w-p.y*sqrt(1.+.32*.32))/.32;
    float t = sceneTime*(1.+abs(air.x)*.35);
    vec3 phase = vec3(2.4*x+1.1*z-2.*t,3.3*z-x+2.5*t,6.*x+4.*z-4.*t);
    const vec3 amplitude = vec3(.32,.17,.07);
    const vec3 kz = vec3(1.1,3.3,4.);
    float rise = air.y*dot(amplitude,sin(phase));
    vec3 grad = air.y*amplitude*cos(phase+kz*(rise/.32));
    vec2 slope = vec2(dot(grad,vec3(2.4,-1.,6.)),dot(grad,kz));
    // Keep fine ripples below the pixel frequency even on steep slopes.
    z += .78*rise;
    float a = field(vec2(4.2*x-.32*t,2.7*z+.46*t));
    float b = field(vec2(9.4*x+1.4*z+.58*t,7.2*z-.83*t));
    float chop = .6*a+.4*b-.5;
    float facet = .48+.59*slope.y+.56*chop+.20*sin(16.*z+2.6*x-3.*t+6.*chop)
                  +.12*sin(31.*z-4.*x+4.4*t);
    float glint = smoothstep(.61,.84,facet);
    float scatter = .27+.73*smoothstep(0.,1.3,depth);
    float reflectedX = x+scatter*(1.7*slope.x+.86*chop);
    float path = exp(-sq((reflectedX-moon.x)/(.43+.23*depth)));
    float shine = exp(-sq((x-moon.x)*.74));
    float inlet = 1.-smoothstep(1.34,4.2,cape(reflectedX));
    vec3 c = mix(vec3(.014,.047,.112),vec3(.055,.34,.41),
                 clamp(.23+.47*facet+rise,0.,1.)*(.44+.56*inlet));
    c += vec3(.11,.24,.31)*inlet*exp(-2.2*depth);
    c += vec3(.18,.49,.59)*glint*(.27+.32*shine);
    c += vec3(.72,.88,.94)*path*(.13+.70*glint+.30*smoothstep(.76,.91,facet));
    c += vec3(.11,.24,.32)*shine*max(0.,facet);
    c += vec3(1.,.49,.12)*harbor(reflectedX)*(.07+.82*glint)*exp(-1.66*depth);
    return c;
}

vec3 landscape(vec2 uv) {
    vec2 p = (vec2(uv.x,1.-uv.y)-.5)*vec2(10.4,5.2);
    float u = cape(p.x);
    float bank = horizon-(.081+.036*ridge(9.*p.x))*smoothstep(1.98,2.6,u)
                 -.21*smoothstep(3.55,4.3,u);
    float depth = bank-p.y;
    vec3 c = vec3(0.);
    if (depth<pixel) c = shore(p);
    if (depth>0.) c = mix(c,sea(p,depth),smoothstep(0.,pixel,depth));
    float energy = max(0.,dot(lamps.xyz,vec3(.50,.29,.21)));
    float exposure = .92+.18*energy/(1.+energy);
    float vignette = 1.-.13*sq(p.x/5.2)-.08*sq(p.y/2.6);
    float grain = seed(floor(uv*vec2(960,480))).y-.5;
    return c*exposure*vignette+grain*.009;
}
