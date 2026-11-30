#version 450
layout(local_size_x = 64) in;

struct Candidate {
    ivec4 origin;
    vec4 minimum;
    vec4 maximum;
    uvec4 geometry;
};
layout(std430, set = 0, binding = 0) readonly buffer Candidates { Candidate candidates[]; };
// One uvec4 per VkDrawIndirectCommand, in the order of the candidate list.
layout(std430, set = 0, binding = 1) writeonly buffer DrawCommands { uvec4 commands[]; };
layout(push_constant) uniform View {
    vec4 planes[6];
    uint count;
} view;

void main() {
    uint index = gl_GlobalInvocationID.x;
    if (index >= view.count) return;

    uint instance = index + 1u;
    Candidate candidate = candidates[instance];
    uint visible = 1u;
    for (int i = 0; i < 6; i++) {
        vec4 plane = view.planes[i];
        vec3 corner = mix(candidate.minimum.xyz, candidate.maximum.xyz, greaterThanEqual(plane.xyz, vec3(0)));
        if (dot(plane, vec4(corner, 1)) < -0.01) {
            visible = 0u;
            break;
        }
    }
    commands[index] = uvec4(candidate.geometry.x, visible, candidate.geometry.y, instance);
}
