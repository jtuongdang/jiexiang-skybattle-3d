shader_type spatial;
render_mode specular_schlick_ggx;

varying vec2 ocean_position;
uniform sampler2D offshore_depth : filter_linear, repeat_disable;
uniform vec2 offshore_center;
uniform vec2 offshore_size;

void vertex() {
	ocean_position = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xz;
}

void fragment() {
	vec2 waves = ocean_position * 0.011;
	float swell = sin(waves.x + waves.y * 0.62 + TIME * 0.8)
		* sin(waves.y * 1.1 - TIME * 0.55);
	float ripple = sin(waves.x * 3.7 - waves.y * 2.4 + TIME * 1.3);
	float projected_wave = max(length(dFdx(waves)), length(dFdy(waves)));
	float distance_fade = (1.0 - smoothstep(3000.0, 16000.0, length(VERTEX)))
		* (1.0 - smoothstep(0.25, 0.95, projected_wave));
	float fresnel = pow(1.0 - clamp(dot(normalize(VIEW), NORMAL), 0.0, 1.0), 3.0);
	ALBEDO = mix(vec3(0.018, 0.145, 0.235), vec3(0.075, 0.30, 0.41), fresnel)
		+ vec3(0.018, 0.034, 0.040) * (swell + ripple * 0.18) * distance_fade;
	if (offshore_size.x > 0.0) {
		vec2 uv = (ocean_position - offshore_center) / offshore_size + vec2(0.5);
		if (all(greaterThan(uv, vec2(0.0))) && all(lessThan(uv, vec2(1.0)))) {
			float depth = texture(offshore_depth, uv).r;
			float edge = min(min(uv.x, uv.y), min(1.0 - uv.x, 1.0 - uv.y));
			float shallow = (1.0 - smoothstep(0.04, 0.87, depth)) * smoothstep(0.0, 0.026, edge);
			vec3 turquoise = mix(vec3(0.029, 0.21, 0.26), vec3(0.058, 0.32, 0.27), 1.0 - depth);
			ALBEDO = mix(ALBEDO, turquoise, shallow * 0.76);
			float foam = (1.0 - smoothstep(0.0, 0.045, depth)) * shallow;
			ALBEDO = mix(ALBEDO, vec3(0.52, 0.68, 0.62), foam * (0.10 + 0.07 * ripple * distance_fade));
		}
	}
	ROUGHNESS = 0.31 + swell * 0.05 * distance_fade;
	SPECULAR = 0.55;
}
