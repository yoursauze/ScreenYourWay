// Turned coral plaster against a warm cyclorama. Same projection as club.frag.
uniform vec4 echoes[8];

float plaster(vec2 p) {
    vec3 a=fract(p.xyx*vec3(.1031,.1030,.0973));
    a+=dot(a,a.yzx+33.33);
    return fract((a.x+a.y)*a.z)-.5;
}

vec2 shoulder(vec2 p) {
    return vec2(max(abs(p.x)-1.65,0.),max(p.y+.74,0.));
}

float softSpot(vec2 d) {
    return exp(-dot(d,d));
}

vec3 landscape(vec2 uv) {
    vec2 p=(vec2(uv.x,1.-uv.y)-.5)*vec2(10.4,5.2);
    float aa=max(fwidth(p.x),fwidth(p.y))*.65;
    vec3 power=max(lamps.xyz,vec3(0.));
    vec3 light=power/(1.+power);
    float drift=sin(sceneTime*.31);
    vec2 shadowDir=vec2(.62+.08*drift,-.79);
    float beam=1.-smoothstep(.85,4.9,abs(p.x+.66*p.y+1.45-.48*drift));
    float key=light.x*(.52+.48*beam);
    float rim=light.z*smoothstep(-1.,5.,p.x);

    // Soft transition to the floor, with a warmer bounce near the wall.
    float floorMask=1.-smoothstep(-1.68,-1.29,p.y);
    vec3 wall=mix(vec3(.91,.823,.72),vec3(.99,.943,.84),smoothstep(-1.5,1.8,p.y));
    vec3 c=mix(wall,vec3(.975,.907,.797),floorMask);
    c*=.81+.16*light.y+.21*key+.085*rim;

    // One continuous arch with a shallow reveal and two concentric coves.
    const float radius=2.75;
    const float halfWidth=.34;
    vec2 q=shoulder(p);
    float r=length(q);
    float band=r-radius;
    float edge=abs(band)-halfWidth;
    float foot=p.y+1.55;
    float arch=1.-smoothstep(-aa,aa,max(edge,-foot));
    float projected=abs(length(shoulder(p-.27*shadowDir))-radius)-halfWidth;
    float shade=1.-smoothstep(-.19,.33,projected);
    c*=1.-(.10+.19*light.x)*shade*smoothstep(-.16,.22,foot);
    c*=1.-.12*(1.-smoothstep(0.,.16,edge))*smoothstep(-.08,.04,foot);

    vec2 normal=q*vec2(sign(p.x),1.)/max(r,.001);
    float facing=-dot(normal,shadowDir)*sign(band);
    float bevel=smoothstep(-.064,0.,edge);
    float cut=abs(band)-.135;
    float groove=1.-smoothstep(.012,.065,abs(cut));
    float relief=bevel-.92*sign(cut)*groove*smoothstep(0.,.024,abs(cut));
    vec3 coral=vec3(.938,.448,.344)*(.81+.15*light.y+.24*key+.09*rim);
    coral*=1.-.145*groove+.32*facing*relief*(.35+light.x);
    coral+=vec3(.09,.065,.044)*bevel*light.z;
    coral*=.82+.18*smoothstep(0.,.32,foot);
    c=mix(c,coral,arch);

    // Anchor the jambs and the pivot. Keep the board's penumbra broad as it tilts.
    float jamb=softSpot(vec2(max(edge,0.)*4.8,foot*12.));
    float base=softSpot((p-vec2(.04,-1.85))*vec2(1.65,13.));
    float penumbra=softSpot((p-vec2(.31,-1.91))*vec2(.34,3.8));
    c*=1.-.26*jamb-.36*base-.135*penumbra;

    // The projected radius sets the penumbra. Stretch opposite vertical motion.
    for(int i=0;i<8;i++) {
        vec4 b=echoes[i];
        if(b.z<=0.) break;
        float velocity=clamp(b.w*.16,-1.,1.);
        vec2 d=(p-b.xy)/b.z-.54*shadowDir;
        d.y=(d.y+.33*velocity)/(1.+.42*abs(velocity));
        float shadow=1.-smoothstep(.14,3.6,dot(d,d));
        c*=1.-(.115+.14*light.x)*shadow;
    }
    return c+.021*plaster(floor(uv*vec2(960.,480.)));
}
