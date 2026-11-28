shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never;
void fragment() {
    float rim = pow(1.0 - clamp(dot(normalize(NORMAL), normalize(VIEW)), 0.0, 1.0), 2.5);
    float scan = pow(0.5 + 0.5 * sin(UV.y * 110.0 - TIME * 6.0), 12.0);
    ALBEDO = vec3(1.0, 0.10, 0.52) * (0.35 + 1.8 * rim + 0.25 * scan);
    ALPHA = 0.05 + rim * 0.5 + scan * 0.08;
}
