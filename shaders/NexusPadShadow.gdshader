shader_type spatial;
render_mode unshaded, blend_mix, depth_draw_never, cull_disabled;

uniform vec4 shadow_color : source_color = vec4(0.02, 0.03, 0.07, 0.56);
uniform vec4 warm_glow : source_color = vec4(1.0, 0.72, 0.30, 0.16);

void fragment() {
	vec2 p = (UV - vec2(0.5)) * 2.0;
	float body_r = length(vec2(p.x * 1.15, p.y * 1.65));
	float shadow = smoothstep(0.75, 0.06, body_r) * shadow_color.a;
	float glow = smoothstep(0.95, 0.20, length(p)) * warm_glow.a;
	ALBEDO = mix(shadow_color.rgb, warm_glow.rgb, clamp(glow / max(shadow + glow, 0.001), 0.0, 1.0));
	ALPHA = clamp(shadow + glow * 0.45, 0.0, 0.65) * smoothstep(1.0, 0.75, length(p));
}
