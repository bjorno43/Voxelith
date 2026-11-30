#version 450
layout(location = 0) in vec3 position;
layout(location = 1) in uint surface;
layout(location = 0) out vec3 localPosition;
layout(location = 1) flat out uint faceSurface;
layout(location = 2) flat out ivec3 chunkOrigin;
layout(push_constant) uniform Draw {
    mat4 viewProjection;
    ivec3 chunkOrigin;
} draw;

void main() {
    gl_Position = draw.viewProjection * vec4(position + vec3(draw.chunkOrigin), 1.0);
    localPosition = position;
    faceSurface = surface;
    chunkOrigin = draw.chunkOrigin;
}
