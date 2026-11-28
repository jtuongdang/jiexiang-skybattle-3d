shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, shadows_disabled;

instance uniform vec4 primary_color : source_color = vec4(1.0, 0.2, 0.05, 1.0);
instance uniform float strength = 1.0;
instance uniform float beam_length = 1000.0;

void fragment() {
    float along = UV.y * beam_length;
    float motion = floor(TIME * 28.0);
    float bend = sin(along * 0.9 + motion * 2.7) * 0.06;
    bend += sin(along * 2.8 - motion) * 0.025;
    float arcs = abs(fract(UV.x * 6.0 + bend + motion * 0.13) - 0.5);
    float filament = 1.0 - smoothstep(0.008, 0.045, arcs);
    float breaks = smoothstep(-0.35, 0.05, sin(along * 0.7 + motion * 1.9));
    EMISSION = mix(primary_color.rgb, vec3(0.86, 0.92, 1.0), 0.7) * 7.0 * filament;
    ALPHA = filament * breaks * strength * (0.6 + 0.4 * sin(TIME * 73.0));
}
