shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, cull_disabled;

uniform vec4 tint_color : source_color = vec4(1.0, 0.52, 0.18, 0.85);
uniform float energy_multiplier : hint_range(0.5, 8.0) = 2.4;

void vertex() {
	// Billboard quad facing camera while preserving particle scale
	MODELVIEW_MATRIX = VIEW_MATRIX * mat4(
		INV_VIEW_MATRIX[0],
		INV_VIEW_MATRIX[1],
		INV_VIEW_MATRIX[2],
		MODEL_MATRIX[3]
	);
	MODELVIEW_MATRIX = MODELVIEW_MATRIX * mat4(
		vec4(length(MODEL_MATRIX[0].xyz), 0.0, 0.0, 0.0),
		vec4(0.0, length(MODEL_MATRIX[1].xyz), 0.0, 0.0),
		vec4(0.0, 0.0, length(MODEL_MATRIX[2].xyz), 0.0),
		vec4(0.0, 0.0, 0.0, 1.0)
	);
}

void fragment() {
	vec2 centered = UV * 2.0 - 1.0;
	float dist = length(centered);
	float soft_disc = pow(clamp(1.0 - dist, 0.0, 1.0), 2.2);
	vec4 col = COLOR * tint_color;
	ALBEDO = col.rgb * energy_multiplier * soft_disc;
	ALPHA = col.a * soft_disc;
}
