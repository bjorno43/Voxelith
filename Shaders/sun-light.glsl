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
float solarSample(int i, vec4 p, vec3 n) {
    SolarMap m = sun.maps[i];
    vec2 uv = vec2(dot(m.x,p),dot(m.y,p)) * .5 + .5;
    int side = textureSize(solarAtlas,0).y;
    ivec2 texel = clamp(ivec2(uv*side),ivec2(0),ivec2(side-1));
    float stored = texelFetch(solarAtlas, texel + ivec2(i*side,0),0).r;
    // Evaluate the receiving face plane at this texel's center in world units.
    vec2 shift = (vec2(texel) + .5 - uv*side) * m.settings.y;
    float correction = dot(n, normalize(m.x.xyz)*shift.x + normalize(m.y.xyz)*shift.y);
    float incidence = max(dot(n,sun.direction.xyz), 0.00001);
    float separation = (dot(m.z,p) - stored) * m.settings.z * incidence + correction;
    return stored >= 1.0 || separation <= .003 ? 1.0 : 0.0;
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
