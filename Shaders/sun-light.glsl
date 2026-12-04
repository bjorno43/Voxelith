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
#if SUN_FILTER == 1 || SUN_FILTER == 3
float solarPcf2(int i, int side, vec2 center, float receiver, float depthScale, vec2 slope) {
    ivec2 base = ivec2(floor(center));
    vec2 f = fract(center);
    float a = solarTap(i,side,base,center,receiver,depthScale,slope);
    float b = solarTap(i,side,base+ivec2(1,0),center,receiver,depthScale,slope);
    float c = solarTap(i,side,base+ivec2(0,1),center,receiver,depthScale,slope);
    float d = solarTap(i,side,base+ivec2(1,1),center,receiver,depthScale,slope);
    return mix(mix(a,b,f.x), mix(c,d,f.x), f.y);
}
#endif
#if SUN_FILTER == 3
// A depth tap identifies a unit of published voxel terrain seen from the sun.
// Resolve a mixed footprint against the receiver ray rather than the rotating
// texel grid. Unit cells also partition homogeneous coarse voxel solids.
bool solarVoxelHit(vec3 hit, vec3 origin, vec3 light) {
    // All published terrain faces lie on integer planes. A tiny inset resolves
    // rounding of the light-facing surface on either side of the integer.
    vec3 center = floor(hit - sign(light) * .0005) + .5;
    vec3 delta = origin - center;
    // Separating axes for a forward ray and an axis-aligned box. The first
    // test rejects slabs behind the origin, the cross products test its
    // projected silhouette without division (also valid for axis-parallel rays).
    if (any(greaterThan(abs(delta) * step(vec3(0), delta*light), vec3(.5)))) return false;
    vec3 extent = .5 * (abs(light.yzx) + abs(light.zxy));
    return all(lessThanEqual(abs(cross(delta,light)),extent));
}

#endif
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
#elif SUN_FILTER == 3
    // A unit blocker can fall entirely between widely spaced samples. Keep
    // the established filtered depth result on these under-resolved cascades.
    if (m.settings.y > 1.0) return solarPcf2(i,side,center,receiver,depthScale,slope);
    // First examine the four bilinear taps. Only ambiguous footprints need
    // the remaining five neighbours to find the unit on an adjacent face.
    const ivec2 offsets[9] = ivec2[9](
        ivec2(0,0), ivec2(1,0), ivec2(0,1), ivec2(1,1),
        ivec2(-1,0), ivec2(0,-1), ivec2(-1,1), ivec2(1,-1), ivec2(-1,-1));
    ivec2 nearest = ivec2(floor(grid));
    ivec2 towardOther = 1 - 2*(nearest - ivec2(floor(center)));
    vec3 right = normalize(m.x.xyz) * m.settings.y;
    vec3 up = normalize(m.y.xyz) * m.settings.y;
    vec3 L = sun.direction.xyz;
    vec3 origin = p.xyz + n * .002;
    int solid = 0;
    for (int j=0; j<9; j++) {
        if (j==4 && (solid==0 || solid==4)) return solid==0 ? 1.0 : 0.0;
        ivec2 at = clamp(nearest + offsets[j]*towardOther, ivec2(0), ivec2(side-1));
        float d = texelFetch(solarAtlas, at + ivec2(i*side,0), 0).r;
        vec2 shift = vec2(at)-center;
        if (d>=1.0 || (receiver-d)*depthScale + dot(shift,slope) <= .003) continue;
        solid++;
        vec3 hit = p.xyz + right*shift.x + up*shift.y + L*((receiver-d)*m.settings.z);
        if (solarVoxelHit(hit,origin,L)) return 0.0;
    }
    return 1.0;
#elif SUN_FILTER == 1
    return solarPcf2(i,side,center,receiver,depthScale,slope);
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
