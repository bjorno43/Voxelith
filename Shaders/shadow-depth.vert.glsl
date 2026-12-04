#version 450
/* MATERIAL_PALETTE */
/* SHADOW_AXES */
#ifdef PACKED_AO
layout(location = 0) in ivec3 words;
#else
layout(location = 0) in vec3 position;
#endif
layout(push_constant) uniform ShadowDraw { vec4 originRange; int face; } draw;
void main() {
#ifdef PACKED_AO
    vec3 position = vec3(words.x >> 2, words.yz);
#endif
    vec3 p = shadowAxes(position + draw.originRange.xyz, draw.face);
    float a = draw.originRange.w / (draw.originRange.w - shadowNear);
    gl_Position = vec4(p.xy, a * (p.z - shadowNear), p.z);
}
