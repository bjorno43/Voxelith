#version 450
layout(location = 0) in vec4 rect;
layout(location = 1) in vec4 color;
layout(location = 0) out vec4 tint;
layout(push_constant) uniform View { vec2 pixelToClip; vec2 origin; } view;

const vec2 corners[6] = vec2[6](vec2(0,0), vec2(1,0), vec2(1,1), vec2(0,0), vec2(1,1), vec2(0,1));

void main() {
    gl_Position = vec4((rect.xy + rect.zw * corners[gl_VertexIndex]) * view.pixelToClip + view.origin, 0.0, 1.0);
    tint = vec4(pow(color.rgb, vec3(2.2)), color.a);
}
