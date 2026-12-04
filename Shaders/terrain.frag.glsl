#version 450
layout(location = 0) in vec3 localPosition;
layout(location = 1) flat in uint faceSurface;
layout(location = 2) flat in ivec3 chunkOrigin;
layout(location = 0) out vec4 outColor;
#ifdef VOXEL_AO_STRENGTH
layout(location = 3) in float accessibility;
#endif

#ifdef VOXEL_AO_RANGE
layout(location = 4) in vec3 aoRelative;
layout(location = 5) flat in vec2 aoRangeStrength;
#endif

// Face order and material IDs match the voxel mesher.
const vec3 faceNormal[6] = vec3[](
    vec3(1, 0, 0), vec3(-1, 0, 0), vec3(0, 1, 0),
    vec3(0, -1, 0), vec3(0, 0, 1), vec3(0, 0, -1));
const float faceLight[6] = float[](.76, .65, 1.0, .53, .86, .70);

/* MATERIAL_PALETTE */
struct MaterialRecord { vec4 top; vec4 side; vec4 bottom; };
layout(std430, set=0, binding=0) readonly buffer Materials { MaterialRecord rows[]; };
vec4 materialColor(uint slot, uint face) {
    if (face == 2u) return rows[slot].top;
    if (face == 3u) return rows[slot].bottom;
    return rows[slot].side;
}
/* END_MATERIAL_TABLE */

#ifdef POINT_LIGHTS
struct PointLight { vec4 positionInvRange2; vec4 radiance; };
layout(std140, set=0, binding=3) uniform LightFrame {
    ivec4 originCount;
    vec4 environment;
#ifdef CLUSTER_SLICES
    vec4 depthEdges[8];
#else
    PointLight sources[64];
#endif
} lightFrame;
layout(std430, set=0, binding=4) readonly buffer Emission { vec4 value[]; } emissionTable;

#ifdef TILE_SIZE
layout(std430, set=0, binding=5) readonly buffer TileRecords { PointLight records[]; };
layout(std430, set=0, binding=6) readonly buffer TileLists { uint masks[]; };
#endif

#ifdef POINT_SHADOWS
/* SHADOW_AXES */
layout(set=0, binding=5) uniform sampler2D shadowAtlas;
float shadowVisibility(PointLight lamp, vec3 delta, vec3 normal) {
    int row = int(lamp.radiance.w);
    if (row <= 0) return row == 0 ? 1.0 : 0.0;
    vec3 v = -delta, axis = abs(v);
    int f = axis.x >= max(axis.y,axis.z) ? (v.x >= 0 ? 0 : 1)
          : axis.y >= axis.z ? (v.y >= 0 ? 2 : 3) : (v.z >= 0 ? 4 : 5);
    vec3 p = shadowAxes(v,f);
    if (p.z <= shadowNear) return 1.0;
    int side = textureSize(shadowAtlas,0).x / 6;
    ivec2 texel = clamp(ivec2((0.5*p.xy/p.z+0.5)*side), ivec2(0), ivec2(side-1));
    float stored = texelFetch(shadowAtlas, texel + ivec2(f,row-1)*side, 0).r;
    if (stored >= 1.0) return 1.0;
    // Compare the receiver plane at the sampled texel center to avoid nearest-depth self-shadow.
    vec3 ray = vec3((vec2(texel)+0.5)*(2.0/side)-1.0,1.0);
    vec3 n = shadowAxes(normal,f);
    float denom = dot(ray,n), receiver = p.z;
    if (abs(denom) > 0.0001)
        receiver += clamp(dot(p,n)/denom-p.z, -2.0*p.z/side, 2.0*p.z/side);
    float range = inversesqrt(lamp.positionInvRange2.w);
    float axial = shadowNear / (1.0-stored*(1.0-shadowNear/range));
    // At a grazing angle the texel center may lie far along the same plane.
    // Test plane membership in normal-distance units before the bounded depth comparison.
    if (abs(dot(ray*axial-p,n)) < 0.001) return 1.0;
    return receiver <= axial + 0.003 + 0.00005*p.z ? 1.0 : 0.0;
}
#endif

/* SUN_LIGHT */

vec3 directLight(vec3 normal) {
    vec3 surface = vec3(chunkOrigin - lightFrame.originCount.xyz) + localPosition;
    vec3 sum = vec3(0);
#ifdef TILE_SIZE
    ivec2 tile = ivec2(gl_FragCoord.xy * lightFrame.environment.zw) / TILE_SIZE;
#ifdef CLUSTER_SLICES
    // For this perspective projection clip.w equals positive linear view-space depth.
    float depth = 1.0 / gl_FragCoord.w;
    int lo = 0, hi = CLUSTER_SLICES;
    while (lo + 1 < hi) {
        int mid = (lo + hi) / 2;
        if (depth >= lightFrame.depthEdges[mid / 4][mid % 4]) lo = mid;
        else hi = mid;
    }
    int rows = lightFrame.originCount.w >> 8;
    uint header = masks[(lo * rows + tile.y) * int(lightFrame.environment.y) + tile.x];
    if (header == 0u) return sum;
    int base = int(header >> 7);
#ifdef PACKED_INDICES
    int count = min(int(header & 127u), 64);
    for (int i = 0; i < count; ++i) {
        uint pair = masks[base + i / 2];
        PointLight light = records[(pair >> ((i % 2) * 16)) & 65535u];
#else
    int words = min(lightFrame.originCount.w & 255, 128);
#endif
#else
    int words = min(lightFrame.originCount.w, 128);
    int base = (tile.y * int(lightFrame.environment.y) + tile.x) * words;
#endif
#ifndef PACKED_INDICES
    for (int w = 0; w < words; ++w) {
        uint bits = masks[base + w];
        while (bits != 0u) {
            PointLight light = records[w * 32 + findLSB(bits)];
            bits &= bits - 1u;
#endif
#else
    int count = min(lightFrame.originCount.w, 64);
    for (int i = 0; i < count; ++i) {
        PointLight light = lightFrame.sources[i];
#endif
        vec3 delta = light.positionInvRange2.xyz - surface;
        float d2 = dot(delta, delta);
        float window = max(0.0, 1.0 - d2 * light.positionInvRange2.w);
        float cosine = max(0.0, dot(delta, normal)) * inversesqrt(max(d2, 1e-8));
#ifdef POINT_SHADOWS
        if (cosine > 0.0 && window > 0.0) cosine *= shadowVisibility(light,delta,normal);
#endif
        sum += light.radiance.rgb * (cosine * window * window / (1.0 + d2));
    }
#if defined(TILE_SIZE) && !defined(PACKED_INDICES)
    }
#endif
    return sum;
}
#endif

#ifdef TEXTURED_TERRAIN
layout(set=0, binding=1) uniform sampler2DArray albedo;
layout(std430, set=0, binding=2) readonly buffer FaceLayers { uint layers[]; };
// One repeat per world voxel. Every integer brick origin is zero modulo that period.
// Keep the interpolant local and unwrapped for precision and continuous derivatives.
vec2 faceUV(vec3 p, uint face) {
    if (face == 0u) return vec2(-p.z, -p.y);
    if (face == 1u) return vec2( p.z, -p.y);
    if (face == 2u) return vec2( p.x,  p.z);
    if (face == 3u) return vec2( p.x, -p.z);
    if (face == 4u) return vec2( p.x, -p.y);
    return vec2(-p.x, -p.y);
}
#endif

uint voxelHash(ivec3 voxel) {
    uvec3 bits = uvec3(voxel);
    uint hash = (bits.x * 0x8da6b343u) ^ (bits.y * 0xd8163841u) ^ (bits.z * 0xcb1ab31fu);
    // Mix all coordinate bits before selecting the bits used for tint.
    hash = (hash ^ (hash >> 16)) * 0x7feb352du;
    hash = (hash ^ (hash >> 15)) * 0x846ca68bu;
    return hash ^ (hash >> 16);
}

float landscapeSample(ivec2 cell) {
    return float(voxelHash(ivec3(cell.x, 0, cell.y)) >> 8) / 16777215.0;
}

float landscapeTint(vec2 worldXZ) {
    vec2 position = worldXZ / 56.0;
    ivec2 cell = ivec2(floor(position));
    vec2 blend = smoothstep(vec2(0), vec2(1), fract(position));
    return mix(
        mix(landscapeSample(cell), landscapeSample(cell + ivec2(1, 0)), blend.x),
        mix(landscapeSample(cell + ivec2(0, 1)), landscapeSample(cell + ivec2(1, 1)), blend.x), blend.y);
}

void main() {
    if ((faceSurface & 0x80000000u) != 0u) {
        outColor = vec4(vec3((faceSurface & 1u) == 0u ? .015 : .9), 1.0);
        return;
    }
    uint direction = faceSurface & 7u;
    uint material = (faceSurface >> 3) & 0xffffffu;
    uint level = (faceSurface >> 27) & 15u;
    float cellSize = float(1u << level);
    float pixelFootprint = max(length(dFdx(localPosition)), length(dFdy(localPosition)));

    vec4 definition = materialColor(material, direction);
    vec3 color = definition.rgb;
#ifdef TEXTURED_TERRAIN
    uint layer = layers[material * 6u + direction];
    vec2 uv = faceUV(localPosition, direction);
    vec2 dx = faceUV(dFdx(localPosition), direction), dy = faceUV(dFdy(localPosition), direction);
    if (layer != 0xffffffffu)
        color = textureGrad(albedo, vec3(uv, float(layer)), dx, dy).rgb;
#endif
    if (definition.a > 0.0) {
        float tint = landscapeTint(vec2(chunkOrigin.xz) + localPosition.xz);
        color *= mix(vec3(.85, .94, .91), vec3(1.14, 1.06, .83), tint);
    }
    // Hash the voxel grid in world space. Terrain geometry carries its vertical offset.
    vec3 inside = localPosition - .5 * faceNormal[direction];
    if (cellSize > worldHeight) inside.y += .5 * cellSize;
    ivec3 voxel = (chunkOrigin >> int(level)) + ivec3(floor(inside / cellSize));
    float tint = float(voxelHash(voxel) >> 8) / 16777215.0;
    float detail = 1.0 - smoothstep(.25, .8, pixelFootprint / cellSize);
    float variation = level == 0u ? .08 : .035;
    color *= 1.0 + (2.0 * tint - 1.0) * detail * variation;
#ifdef POINT_LIGHTS
    vec3 albedo = color;
#endif
#ifdef VOXEL_AO_STRENGTH
    float aoStrength = float(VOXEL_AO_STRENGTH);
#ifdef VOXEL_AO_FADE
    // A one-world-voxel contact loses influence as its projected footprint becomes unresolved.
    aoStrength *= 1.0 - smoothstep(.15, .65, pixelFootprint);
#endif
#ifdef VOXEL_AO_RANGE
    aoStrength *= aoRangeStrength.y * (1.0 - smoothstep(max(0.0, aoRangeStrength.x - 16.0),
                                                      max(1.0, aoRangeStrength.x), length(aoRelative)));
#endif
    color *= mix(1.0, accessibility, aoStrength);
#endif
    float depth = 1.0 / gl_FragCoord.w;
    float haze = .38 * smoothstep(320.0, 2220.0, depth);
    vec3 shaded = color * faceLight[direction];
#ifdef POINT_LIGHTS
    shaded = shaded * lightFrame.environment.x + albedo * directLight(faceNormal[direction]) + emissionTable.value[material].rgb;
#endif
#ifdef DIRECTIONAL_SUN
    vec3 n = faceNormal[direction];
#ifdef SUN_VISIBILITY_PROBE
    outColor = vec4(vec3(solarVisibility(n)), 1.0);
    return;
#endif
    float cosine = max(0.0, dot(n, sun.direction.xyz));
    if (cosine * sun.direction.w > 0.0)
        shaded += albedo * sun.lightColor.rgb * (cosine * sun.direction.w * solarVisibility(n));
    outColor = vec4(mix(shaded, sun.sky.rgb, haze), 1.0);
#else
    outColor = vec4(mix(shaded, vec3(.30, .54, .77), haze), 1.0);
#endif
}
