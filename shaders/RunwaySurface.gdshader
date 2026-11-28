shader_type spatial;

uniform vec2 runway_center = vec2(0.0, -140.0);
uniform vec2 runway_right = vec2(1.0, 0.0);
uniform vec2 runway_back = vec2(0.0, 1.0);
uniform float runway_width_scale = 1.0;
varying vec2 airfield_position;

float aggregate(vec2 p) {
	p = fract(p * vec2(123.34, 456.21));
	p += dot(p, p + 45.32);
	return fract(p.x * p.y);
}

float noise2(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	vec2 w = f * f * (3.0 - 2.0 * f);
	return mix(mix(aggregate(i), aggregate(i + vec2(1.0, 0.0)), w.x),
		mix(aggregate(i + vec2(0.0, 1.0)), aggregate(i + vec2(1.0, 1.0)), w.x), w.y);
}

float marking(float offset, float half_width, float aa) {
	return 1.0 - smoothstep(half_width - aa, half_width + aa, abs(offset));
}

void vertex() {
	vec2 offset = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xz - runway_center;
	airfield_position = vec2(dot(offset, runway_right) * runway_width_scale, dot(offset, runway_back));
}

void fragment() {
	vec2 p = airfield_position;
	float x = abs(p.x);
	float z = abs(p.y);
	vec2 footprint = fwidth(p);
	vec2 aa = max(footprint * 0.44, vec2(0.025));
	float near_fade = 1.0 - smoothstep(100.0, 520.0, length(VERTEX));
	// Fade subpixel asphalt grain at grazing angles to avoid shimmer down the runway.
	float grain_fade = near_fade * (1.0 - smoothstep(0.09, 0.35, max(footprint.x, footprint.y)));
	float coarse = noise2(p * vec2(0.23, 0.035));
	float grain = noise2(p * 3.4);
	float repair = 1.0 - smoothstep(0.025, 0.13, abs(fract(p.y / 21.0 + noise2(p * 0.063) * 0.12) - 0.5));
	float rubber = exp(-x * x * 0.061) * smoothstep(42.0, 228.0, z) * (1.0 - smoothstep(228.0, 261.0, z));
	float tire_streak = noise2(p * vec2(2.8, 0.052)) * rubber;
	vec3 asphalt = mix(vec3(0.046, 0.051, 0.059), vec3(0.097, 0.105, 0.116), coarse);
	asphalt *= (1.0 + (grain - 0.5) * grain_fade * 0.32) * (1.0 - repair * 0.14 - tire_streak * 0.49);

	float edge = marking(x - 15.1, 0.29, aa.x) * (1.0 - smoothstep(251.0 - aa.y, 251.0 + aa.y, z));
	float dash = marking(x, 0.58, aa.x) * marking(mod(p.y + 18.0, 41.0) - 20.5, 8.1, aa.y);
	dash *= 1.0 - smoothstep(219.0 - aa.y, 219.0 + aa.y, z);
	float piano = marking(mod(p.x + 0.76, 1.99) - 0.995, 0.56, aa.x) * marking(z - 241.0, 7.5, aa.y);
	piano *= (1.0 - smoothstep(12.9 - aa.x, 12.9 + aa.x, x)) * smoothstep(1.1 - aa.x, 1.1 + aa.x, x);
	float paint = max(edge, max(dash, piano)) * (0.93 - tire_streak * 0.32 - (1.0 - grain) * grain_fade * 0.11);
	ALBEDO = mix(asphalt, vec3(0.75, 0.74, 0.70), paint);
	ROUGHNESS = mix(0.91, 0.76, paint);
}
