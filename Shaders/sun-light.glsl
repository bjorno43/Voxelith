struct SolarMap { vec4 x; vec4 y; vec4 z; vec4 settings; };
layout(std140,set=0,binding=6) uniform SunFrame {
    vec4 direction;
    vec4 lightColor;
    vec4 sky;
    vec4 eye;
    SolarMap maps[4];
} sun;
#if SUN_COUNT > 0
layout(set=0,binding=7) uniform sampler2D solarAtlas;
// Compare depth at each sampled texel centre on the actual receiver plane.
float solarTap(int i, int side, ivec2 at, vec2 center, float receiver, float depthScale, vec2 slope) {
    ivec2 t = clamp(at, ivec2(0), ivec2(side-1));
    float stored = texelFetch(solarAtlas, t + ivec2(i*side,0), 0).r;
    float separation = (receiver-stored)*depthScale + dot(vec2(t)-center,slope);
    return stored >= 1.0 || separation <= .003 ? 1.0 : 0.0;
}
float solarSample(int i, vec4 p, vec3 n) {
    SolarMap m = sun.maps[i];
    int side = textureSize(solarAtlas,0).y;
    vec2 grid = (vec2(dot(m.x,p),dot(m.y,p)) * .5 + .5) * side;
    vec2 center = grid - .5;
    float receiver = dot(m.z,p);
    float depthScale = m.settings.z * max(dot(n,sun.direction.xyz), .00001);
    vec2 slope = m.settings.y * vec2(dot(n,normalize(m.x.xyz)),dot(n,normalize(m.y.xyz)));
#if SUN_FILTER == 0
    return solarTap(i,side,ivec2(floor(grid)),center,receiver,depthScale,slope);
#elif SUN_FILTER == 1
    ivec2 base = ivec2(floor(center));
    vec2 f = fract(center);
    float a = solarTap(i,side,base,center,receiver,depthScale,slope);
    float b = solarTap(i,side,base+ivec2(1,0),center,receiver,depthScale,slope);
    float c = solarTap(i,side,base+ivec2(0,1),center,receiver,depthScale,slope);
    float d = solarTap(i,side,base+ivec2(1,1),center,receiver,depthScale,slope);
    return mix(mix(a,b,f.x), mix(c,d,f.x), f.y);
#else
    // Separable quadratic B-spline, continuous as the central texel advances.
    ivec2 base = ivec2(floor(grid));
    vec2 f = fract(grid)-.5;
    vec2 w[3] = vec2[3](.5*(.5-f)*(.5-f), .75-f*f, .5*(.5+f)*(.5+f));
    float sum = 0.0;
    for (int y=0; y<3; y++)
        for (int x=0; x<3; x++)
            sum += w[x].x * w[y].y * solarTap(i,side,base+ivec2(x-1,y-1),center,receiver,depthScale,slope);
    return sum;
#endif
}
#endif
float solarVisibility(vec3 n) {
#if SUN_COUNT > 0
    vec3 local = vec3(chunkOrigin-lightFrame.originCount.xyz) + localPosition;
    float distanceToEye = length(local - sun.eye.xyz);
    vec4 p = vec4(local,1.0);
    for (int i=0; i<SUN_COUNT; i++) {
        float radius = sun.maps[i].settings.x;
        if (sun.maps[i].settings.w == 0.0 || distanceToEye >= radius) continue;
        float value = solarSample(i,p,n);
        float blend = smoothstep(.90*radius,radius,distanceToEye);
        if (blend > 0.0) {
            float outer = 1.0;
            for (int j=i+1; j<SUN_COUNT; j++) {
                if (sun.maps[j].settings.w != 0.0) { outer = solarSample(j,p,n); break; }
            }
            return mix(value,outer,blend);
        }
        return value;
    }
#endif
    return 1.0;
}
