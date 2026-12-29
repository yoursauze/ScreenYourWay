// After the rain. Coordinates below are pixels on the 960 x 480 camera plate.
const vec2 frame = vec2(960., 480.);
const vec3 amber = vec3(1., .62, .23);
const vec3 cyan = vec3(.16, .79, 1.);

float sq(float x) { return x*x; }
float spot(vec2 d) { return exp2(-dot(d,d)); }

vec3 random3(vec2 cell)
{
    vec3 h = fract(cell.xyx * vec3(.1031, .1030, .0973));
    h += dot(h,h.yxz + 33.33);
    return fract((h.xxy + h.yzz)*h.zyx);
}

float noise2d(vec2 p)
{
    vec2 i = floor(p), f = fract(p);
    f = f*f*(3.-2.*f);
    return mix(mix(random3(i).x, random3(i+vec2(1,0)).x, f.x),
               mix(random3(i+vec2(0,1)).x, random3(i+1.).x, f.x), f.y);
}

// Keep the canopy, coat and feet in focus, including their bright outline.
float traveller(vec2 p)
{
    float x = p.x-302.;
    float canopy = max(172.+.011*sq(x)-p.y, p.y-211.+.09*x);
    float width = 29.-13.*smoothstep(312.,325.,p.y);
    float coat = max(abs(p.x-298.)-width, max(207.-p.y,p.y-357.));
    return 1.-smoothstep(-1.,4.,min(canopy,coat));
}

// Shear into the wind frame. Each moving cell carries one persistent particle.
// The streak integrates a short exposure, with a softer focus near the lens.
float shower(vec2 p, vec2 spacing, float speed, float slope, float blur, float seed)
{
    p.x -= slope*(p.y-210.);
    float lane = floor(p.x/spacing.x);
    vec3 flow = random3(vec2(lane,seed));
    float v = speed*(.78+.44*flow.y);
    p.y += spacing.y*flow.x - sceneTime*v;
    vec2 grid = p/spacing;
    vec3 drop = random3(floor(grid)+seed);
    vec2 delta = (fract(grid) - vec2(.07+.86*drop.x,.24+.52*drop.y))*spacing;
    float along = delta.y/(v*(.011+.005*drop.x));
    float trail = (1.-smoothstep(.3,1.,abs(along)))*(.8+.24*along);
    float visible = smoothstep(drop.z,drop.z+.16,air.z+.1);
    return visible*trail*exp2(-sq(delta.x/blur));
}

vec3 rainLight(vec2 p, float beam, float neon, float shop)
{
    float eave = mix(44.,82.,smoothstep(224.,394.,p.x))-max(0.,p.x-394.)*.88;
    float sky = smoothstep(143.,166.,p.x)*smoothstep(eave-2.,eave+5.,p.y);
    float far = shower(p,vec2(11,21),245.,air.x*.080,.51,17.);
    float mid = shower(p,vec2(21,40),476.,air.x*.112,.70,43.);
    float near = shower(p,vec2(42,80),890.,air.x*.147,1.44,81.);
    float fine = far*(1.-smoothstep(268.,319.,p.y));
    float drops = mid*(1.-smoothstep(330.,385.,p.y));
    float close = near*(1.-smoothstep(435.,500.,p.y));
    vec3 lit = vec3(.16,.23,.32) + cyan*neon*.65 + vec3(1.,.52,.23)*shop;
    vec3 cone = vec3(1.,.76,.41)*beam*lamps.x;
    float alley = 1.-smoothstep(469.,557.,p.x);
    return sky*((fine*alley*.23+drops*.39)*(lit+cone*1.85)
              + close*.21*(lit+cone*.45));
}

// A hot, narrow jet curls into a wider plume. Advect both distortion and
// density upwards so fine strands move with the billows that contain them.
float steam(vec2 p, vec2 source, float height, float spread, float seed)
{
    float h = (source.y-p.y)/height;
    float x = (p.x-source.x)/spread;
    if (h<=0. || h>=1. || abs(x)>2.5) return 0.;
    float phase = sceneTime*.49 + seed;
    x -= h*(.75+air.x*.64);
    vec2 q = vec2(x,3.8*h-1.6*phase);
    float curl = noise2d(q*.92+seed)-.5;
    x += (.18+h)*curl + .14*sin(6.*h-phase*2.);
    q.x = x+.35*curl;
    float folds = noise2d(2.2*q+curl);
    float detail = noise2d(q*5.4+folds*1.6);
    float core = exp2(-sq((x+.48*(folds-.5))/(.14+.72*h)));
    float mist = smoothstep(.16,.76,.62*folds+.38*detail);
    return smoothstep(0.,.11,h)*(1.-smoothstep(.38,1.,h))*core*(.14+mist);
}

// Signed slope of the wave front for refraction, plus light scattered by
// the crest and by the beads of water ejected on impact. Age 0 is contact.
vec2 impact(vec2 p, float depth, float age, float radius)
{
    float aspect = .18*depth;
    vec2 unprojected = vec2(p.x,p.y/aspect);
    float r = length(unprojected);
    vec2 normal = unprojected/max(.001,r);
    float pixel = inversesqrt(1.+sq(normal.y/aspect));
    float front = radius*age*(1.36-.36*age);
    float d = (r-front)*pixel;
    float crest = exp2(-sq(d*1.62));
    float trough = exp2(-sq((d+.97)*1.48));
    float behind = (r-.64*front)*pixel;
    float echo = exp2(-sq(behind*1.92));
    // The wide foreground ripple also resolves the trough behind its echo.
    if (radius>60.) echo = 1.52*echo - .93*exp2(-sq((behind+.85)*1.8));
    float life = smoothstep(0.,.09,age)*(1.-smoothstep(.41,1.,age));
    float slope = (crest-trough+.4*echo)*life*normal.y;
    float light = (crest+.46*echo-.85*trough)*life*(.53+.47*abs(normal.y));

    if (age<.24)
    {
        float u = clamp(age/.24,0.,1.);
        float lift = depth*u*(1.-u);
        float splash = spot((p+vec2(0,31.*lift))/vec2(.88,1.58));
        splash += spot(vec2(abs(p.x)-6.*u*depth,p.y+18.*lift)/vec2(.75,.95));
        light += 1.48*splash*smoothstep(-.012,.012,age)*(1.-u);
    }
    return vec2(slope,light);
}

vec2 drip(vec2 p, float depth, float t, float radius)
{
    if (abs(p.x)>radius+6.) return vec2(0.);
    if (t<0.)
    {
        float y = depth*t*(650.+275.*t);
        vec2 head = p-vec2(.046*air.x*y,y);
        return vec2(0.,1.24*spot(head/vec2(.98,5.1))*smoothstep(-.12,-.08,t));
    }
    return impact(p,depth,t,radius);
}

vec2 poolOffset(vec2 p)
{
    vec2 d = p-vec2(309.,456.);
    d.y += .024*d.x;
    return d;
}

vec2 puddles(vec2 p, float depth)
{
    // Equal ratios of distance to the horizon give narrower, denser rows
    // in the distance. Jitter inside them without clipping a growing ring.
    float row = floor(5.5*log(depth));
    float scale = exp((row+.5)/5.5);
    float span = 108.*scale;
    float lane = (p.x-411.)/span+row*.43;
    vec2 cell = vec2(floor(lane),row);
    vec3 rate = random3(cell+87.);
    float period = 1.24+1.53*rate.x;
    float cycle = sceneTime/period+rate.y;
    vec3 event = random3(cell+floor(cycle)*vec2(7.,23.));
    vec2 delta = vec2((fract(lane)-.31-.38*event.x)*span,
                      (depth-exp((row+.31+.38*event.y)/5.5))*200.);
    float age = fract(cycle)*period-.06;
    float strength = smoothstep(event.z,event.z+.24,air.z+.24);
    vec2 wave = impact(delta,scale,age,(18.+14.*rate.z)*scale)*strength;

    // Each drop keeps its impact point from approach through the last echo.
    vec2 pool = poolOffset(p);
    wave *= smoothstep(.5,1.,length(pool/vec2(65.,10.)));
    float cycleTime = (sceneTime+.37)/1.24;
    vec3 drop = random3(vec2(floor(cycleTime),71.));
    pool -= (drop.xy-.5)*vec2(10.,1.6);
    wave += 1.45*drip(pool,.91,fract(cycleTime)*1.24-.12,68.+18.*drop.z);
    wave += .87*drip(p-vec2(462.,441.),.87,mod(sceneTime+.61,1.81)-.12,49.);
    return wave;
}

float street(vec2 p)
{
    // Stop at the curb, the shop threshold and the posts on the left.
    float edge = 290.+.251*(p.x-410.);
    float left = max(188.,229.-max(0.,p.y-354.)*.44);
    return smoothstep(edge+2.,edge+12.,p.y)*smoothstep(left,left+8.,p.x)
          *smoothstep(288.,342.,p.y);
}

// A few slow, optically thick beads on the near glass, out of the sight line.
vec3 glass(vec3 color, vec2 p)
{
    if (p.x>172. && p.x<788.) return color;
    vec2 grid = vec2(106.,119.);
    vec2 cell = floor(p/grid);
    vec3 seed = random3(cell+3.1);
    float clock = sceneTime/(9.+7.*seed.x)+seed.y;
    vec3 rand = random3(cell+floor(clock)*13.+67.);
    if (rand.z>.65) return color;
    float age = fract(clock);
    float slide = smoothstep(.54,.91,age);
    vec2 pos = vec2(.15+.7*rand.x,.12+.38*rand.y+.34*slide);
    vec2 center = (cell+pos)*grid;
    float size = (2.1+3.3*seed.z)*(.67+.33*smoothstep(0.,.5,age));
    vec2 lens = (p-center)/size;
    lens.y /= 1.22+.48*slide;
    lens.x *= 1.-.19*clamp(lens.y,-1.,1.);
    float r = length(lens);
    if (r>1.1) return color;
    float edge = smoothstep(0.,.11,age)*(1.-smoothstep(.84,1.,age));
    edge *= smoothstep(316.,401.,abs(center.x-480.));
    vec2 offset = lens*(28.+52.*r*r);
    vec3 image = textureLod(texture0,(center-offset)/frame,0.).rgb;
    vec3 bead = mix(color,image,.61)*(.95-.62*smoothstep(.57,1.,r));
    bead += vec3(.90,.95,1.)*spot((lens-vec2(-.29,-.48))*5.2);
    bead += vec3(.56,.71,.82)*exp2(-sq((r-.79)*6.))*max(0.,lens.y);
    return mix(color,bead,edge*(1.-smoothstep(.78,1.1,r)));
}

// Sample an approximately two-texel footprint without blurring the silhouette.
vec3 plate(vec2 uv)
{
    vec2 d = vec2(.23)/frame;
    return .25*(texture(texture0,uv+d).rgb + texture(texture0,uv-d).rgb
              + texture(texture0,uv+vec2(d.x,-d.y)).rgb
              + texture(texture0,uv-vec2(d.x,-d.y)).rgb);
}

// Reconstruct the lamp reflection only inside the tilted footprint of the
// baked rings. Take the asphalt grain above them and the warm light below.
vec3 pavement(vec3 color, vec2 p)
{
    vec2 d = poolOffset(p);
    float rim = length(d/vec2(69.,11.));
    if (rim >= 1.3) return color;
    vec3 farSide = textureLod(texture0,(p-vec2(4.,26.))/frame,0.).rgb;
    vec3 nearSide = textureLod(texture0,(p+vec2(3.,16.-.64*d.y))/frame,0.).rgb;
    vec3 streetlight = mix(farSide,nearSide,.18+.48*smoothstep(-9.,10.,d.y));
    return mix(color,streetlight,.96*(1.-smoothstep(.94,1.3,rim)));
}

vec3 landscape(vec2 uv)
{
    vec2 p = uv*frame;
    float openAir = 1.-traveller(p);
    float road = openAir*street(p);
    float rain = smoothstep(0.,.26,air.z);
    vec2 wave = vec2(0.);
    vec2 offset = vec2(0.);
    float shimmer = 0.;
    if (road>0.)
    {
        float depth = (p.y-264.)/200.;
        // Project the specular ripples onto the road plane, not the shopfront.
        vec2 plane = vec2(p.x-411.,-1110.)/depth;
        vec2 drift = sceneTime*vec2(.45,1.15);
        shimmer = noise2d(plane*vec2(.033,.020)+drift)-.5
                + .42*(noise2d(plane*vec2(.088,.057)-drift*1.52)-.5);
        shimmer *= air.y*depth;
        // Small surface variations break up the reflection along each crest.
        float facets = noise2d(p*vec2(.43,.64)+.52*drift);
        vec2 surface = p+vec2(shimmer,.54*(facets-.5));
        wave = puddles(surface,(surface.y-264.)/200.)*rain;
        wave.y *= .28+1.32*facets;
        offset = road*vec2(shimmer*3.5,shimmer*1.66+wave.x*(1.12+3.8*air.y));
    }

    vec3 color = plate(uv+offset/frame);
    if (road>0.) color = pavement(color,p+offset);
    vec2 lamp = p-vec2(301.5,83.5);
    float width = 17.+max(lamp.y,0.)*.35;
    float cone = smoothstep(-1.,9.,lamp.y)*spot(lamp/vec2(width,123.));
    float halo = spot(lamp/vec2(47.,53.));
    float neon = spot((p-vec2(415.,226.))/vec2(64.,81.))
               + spot((p-vec2(521.,238.))/vec2(21.,41.));
    float bar = spot((p-vec2(776.,216.))/vec2(151.,81.));
    float lanterns = spot((p-vec2(655.,184.))/vec2(15.,23.))
                   + spot((p-vec2(693.,173.))/vec2(18.,25.))
                   + spot((p-vec2(734.,163.))/vec2(20.,27.))
                   + spot((p-vec2(784.,148.))/vec2(23.,31.))
                   + spot((p-vec2(865.,126.))/vec2(28.,38.));
    float pulse = lamps.z-1.+.037*sin(sceneTime*2.7+.058*p.x);
    float blue = lamps.y-1.+.053*sin(1.65*sceneTime);
    vec3 glow = (lamps.x-1.)*amber*(.48*halo+.32*cone);
    glow += blue*cyan*neon*.29 + pulse*(bar*.34+lanterns)*vec3(.65,.39,.11);
    color += openAir*glow*(1.-color*.62);

    if (road>0.)
    {
        float warm = spot((p-vec2(277.,404.))/vec2(76.,107.));
        float cool = spot((p-vec2(431.,363.))/vec2(82.,94.))
                   + spot((p-vec2(522.,390.))/vec2(24.,63.));
        float red = spot((p-vec2(678.,435.))/vec2(116.,64.));
        vec3 reflection = vec3(.25,.36,.51) + warm*amber + cool*cyan
                        + red*vec3(1.,.32,.15);
        float light = warm*(lamps.x-1.)+cool*blue+red*pulse;
        float glint = wave.y*(.29+.48*air.y);
        color += road*(color*(.49*light+.36*shimmer+max(-.46,min(0.,glint)))
               + (reflection-.53*color)*max(0.,glint));
    }

    float roof = steam(p,vec2(682.,122.),133.,51.,3.7)
               + .65*steam(p,vec2(784.,82.),92.,39.,9.2);
    roof *= smoothstep(0.,11.,121.-.35*(p.x-682.)-p.y);
    float kitchen = steam(p,vec2(795.,258.),51.,22.,1.4);
    kitchen *= 1.-smoothstep(817.,824.,p.x);
    color += (1.-color)*(roof*vec3(.21,.22,.24)
                       + kitchen*vec3(.48,.35,.20)*lamps.z);

    vec3 streaks = rainLight(p,cone,neon*lamps.y,(bar*.39+lanterns*.68)*lamps.z);
    color += streaks*openAir*rain*(1.-color*.55);
    return glass(color,p);
}
