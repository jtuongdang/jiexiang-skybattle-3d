shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, shadows_disabled;

instance uniform vec4 primary_color : source_color = vec4(0.49, 0.20, 1.0, 1.0);
uniform float emission_energy : hint_range(0.0, 12.0) = 4.5;
instance uniform float beam_length = 1000.0;

void fragment() {
    float distance_along_beam = UV.y * beam_length;
    float flow = TIME * 12.0;
    float plasma = sin(distance_along_beam * 1.3 - flow + sin(UV.x * TAU * 3.0 + flow));
    float filaments = sin(distance_along_beam * 3.1 - flow * 1.8 + UV.x * TAU * 5.0);
    float turbulence = 0.68 + 0.22 * plasma + 0.10 * filaments;
    float incidence = abs(dot(normalize(NORMAL), normalize(VIEW)));
    float edge_falloff = smoothstep(0.04, 0.85, incidence);
    ALBEDO = vec3(0.0);
    EMISSION = primary_color.rgb * emission_energy * turbulence;
    ALPHA = primary_color.a * (0.16 + 0.36 * turbulence) * mix(0.24, 1.0, edge_falloff);
}
