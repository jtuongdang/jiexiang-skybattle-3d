shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, shadows_disabled;

uniform vec4 sheath_color : source_color = vec4(1.0, 0.2, 0.05, 1.0);
uniform float beam_length = 1000.0;

void fragment() {
    float incidence = abs(dot(normalize(NORMAL), normalize(VIEW)));
    float along = UV.y * beam_length;
    float wave = 0.75 + 0.15 * sin(along * 0.6 - TIME * 22.0 + UV.x * TAU * 4.0);
    float ends = smoothstep(0.0, 0.012, UV.y) * (1.0 - smoothstep(0.985, 1.0, UV.y));
    ALBEDO = vec3(0.0);
    EMISSION = sheath_color.rgb * (1.5 + wave);
    ALPHA = pow(incidence, 2.0) * 0.22 * wave * ends;
}
