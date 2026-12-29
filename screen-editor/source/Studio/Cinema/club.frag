// A slotted brass resonator wall and a satin floor. Coordinates match GpuScene's camera.
uniform vec4 echoes[8];
float grain(vec2 p) {
    vec3 a=fract(vec3(p.xyx)*vec3(.1031,.1030,.0973));
    a+=dot(a,a.yzx+33.33);
    return fract((a.x+a.y)*a.z);
}
float sq(float x) { return x*x; }
vec3 landscape(vec2 uv) {
    vec2 p=(vec2(uv.x,1.-uv.y)-.5)*vec2(10.4,5.2);
    float noise=grain(floor(uv*vec2(960.,480.)))-.5;
    float edge=1.-.45*dot(p*vec2(.17,.3),p*vec2(.17,.3));
    vec3 teal=vec3(.065,.75,.91)*(.4+.5*lamps.y);
    vec3 gold=vec3(1.,.34,.075)*(.42+.68*lamps.z);
    float seam=abs(fract(p.x*7.+.5)-.5);
    float flute=.31+.23*cos(6.283*seam)+.46*smoothstep(.33,.46,seam);
    float floorMask=1.-smoothstep(-1.78,-1.34,p.y);
    vec3 c=vec3(.019,.028,.052)+teal*flute*(.08+.22*smoothstep(.1,2.7,p.y));
    c+=gold*.25*exp(-sq(p.y+1.24)*2.)*flute;
    float beam=p.x-.46*p.y-.25*sin(sceneTime*.47);
    c+=teal*(.056+.07*flute)*exp(-sq(beam+3.1)*.52);
    c=mix(c,vec3(.018,.021,.043)+.095*teal*exp(-sq(p.y+1.53)*4.),floorMask);
    // Each column is a height gauge. Its light and moving reflection follow a real ball.
    for(int i=0;i<8;i++){
        vec4 b=echoes[i];
        if(b.z==0.) break;
        vec2 d=p-b.xy;
        float x=abs(d.x), v=clamp(b.w*.16,-1.,1.);
        vec3 hue=mix(gold,teal,smoothstep(-.4,.4,v));
        float r=length(d)/b.z;
        float band=1.-smoothstep(.595,.61,x);
        float mask=smoothstep(-1.6,-.9,p.y)*(1.-smoothstep(1.76,2.34,p.y));
        float rise=smoothstep(-.045,.045,-d.y);
        float notch=1.-smoothstep(.075,.2,abs(fract(p.y*8.)-.5));
        c*=1.-.67*band*mask;
        c+=hue*mask*(.13*exp(-sq(d.x)*2.1)*rise+
           (.07+.68*rise)*notch*(1.-smoothstep(.012,.024,abs(x-.555))));
        c+=hue*(.29*exp(-1.9*max(0.,r-1.))+.45*exp(-24.*sq(r-1.25)));
        float spread=.17+.07*abs(p.y+1.6);
        c+=floorMask*hue*.29*exp(-sq(d.x/spread))*exp(-abs(p.y+1.57)*2.7);
        c*=1.-.65*exp(-sq(d.x/.69)-sq((p.y+1.63)/.14));
    }
    return c*clamp(edge,.32,1.)+noise*.018;
}
