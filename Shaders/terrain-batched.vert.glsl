#version 450
#ifdef VOXEL_AO_STRENGTH
layout(location = 0) in ivec3 words;
layout(location = 3) out float accessibility;
#else
layout(location = 0) in vec3 position;
#endif
#ifdef VOXEL_AO_RANGE
layout(location = 4) out vec3 aoRelative;
layout(location = 5) flat out vec2 aoRangeStrength;
#endif
layout(location = 1) in uint surface;
layout(location = 2) in ivec3 instanceOrigin;
layout(location = 0) out vec3 localPosition;
layout(location = 1) flat out uint faceSurface;
layout(location = 2) flat out ivec3 chunkOrigin;
layout(push_constant) uniform Draw {
    mat4 viewProjection;
#ifdef VOXEL_AO_RANGE
    layout(offset = 80) ivec4 aoOriginRadius;
    layout(offset = 96) vec4 aoFractionStrength;
#endif
} draw;

void main() {
#ifdef VOXEL_AO_STRENGTH
    // Terrain has integer local positions. The reticle retains its fractional float coordinates.
    vec3 position = (surface & 0x80000000u) != 0u ? intBitsToFloat(words)
        : vec3(words.x >> 2, words.y, words.z);
    accessibility = float(words.x & 3) / 3.0;
#endif
#ifdef VOXEL_AO_RANGE
    aoRelative = vec3(instanceOrigin - draw.aoOriginRadius.xyz) + position - draw.aoFractionStrength.xyz;
    aoRangeStrength = vec2(float(draw.aoOriginRadius.w), draw.aoFractionStrength.w);
#endif
    gl_Position = draw.viewProjection * vec4(position + vec3(instanceOrigin), 1.0);
    localPosition = position;
    faceSurface = surface;
    chunkOrigin = instanceOrigin;
}
