shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, blend_mix, shadows_disabled;

varying float age;
varying float seed;

float smoke_hash(vec2 p) {
	p = fract(p * vec2(123.34, 456.21));
	p += dot(p, p + 45.32);
	return fract(p.x * p.y);
}

float smoke_noise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	vec2 w = f * f * (3.0 - 2.0 * f);
	return mix(mix(smoke_hash(i), smoke_hash(i + vec2(1.0, 0.0)), w.x),
		mix(smoke_hash(i + vec2(0.0, 1.0)), smoke_hash(i + vec2(1.0, 1.0)), w.x), w.y);
}

void vertex() {
	age = INSTANCE_CUSTOM.g;
	seed = INSTANCE_CUSTOM.r;
	MODELVIEW_MATRIX = mat4(
		vec4(length(MODEL_MATRIX[0].xyz), 0.0, 0.0, 0.0),
		vec4(0.0, length(MODEL_MATRIX[1].xyz), 0.0, 0.0),
		vec4(0.0, 0.0, length(MODEL_MATRIX[2].xyz), 0.0),
		MODELVIEW_MATRIX[3]
	);
}

void fragment() {
	vec2 uv = UV - 0.5;
	vec2 p = uv * 5.8 + vec2(seed * 53.0, -age * 1.35);
	float turbulence = smoke_noise(p) * 0.70 + smoke_noise(p * 2.1) * 0.30;
	float density = 1.0 - smoothstep(0.17, 0.53, length(uv * 1.12) + (turbulence - 0.5) * 0.25);
	float vertical = smoothstep(0.02, 0.94, 1.0 - UV.y);
	ALBEDO = mix(vec3(0.096, 0.111, 0.137), vec3(0.30, 0.292, 0.28), vertical * 0.75 + turbulence * 0.25);
	ALPHA = density * (0.6 - age * 0.29) * smoothstep(0.0, 0.07, age) * (1.0 - smoothstep(0.62, 0.99, age));
}
