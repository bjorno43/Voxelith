vec3 shadowAxes(vec3 v, int f) {
    if (f == 0) return vec3(-v.z, -v.y,  v.x);
    if (f == 1) return vec3( v.z, -v.y, -v.x);
    if (f == 2) return vec3( v.x,  v.z,  v.y);
    if (f == 3) return vec3( v.x, -v.z, -v.y);
    if (f == 4) return vec3( v.x, -v.y,  v.z);
    return vec3(-v.x, -v.y, -v.z);
}
const float shadowNear = 0.03125;
