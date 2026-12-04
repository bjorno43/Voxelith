#version 450
/* MATERIAL_PALETTE */
#ifdef PACKED_AO
layout(location=0) in ivec3 words;
#else
layout(location=0) in vec3 position;
#endif
layout(push_constant) uniform SunDraw { vec4 x; vec4 y; vec4 z; } draw;
void main() {
#ifdef PACKED_AO
    vec3 position = vec3(words.x >> 2, words.yz);
#endif
    vec4 p = vec4(position,1);
    gl_Position = vec4(dot(draw.x,p), dot(draw.y,p), dot(draw.z,p), 1);
}
