shader_type spatial;

uniform int surface_kind = 0; // coast, sand, volcanic ash or radar radome
uniform sampler2D rock_albedo : source_color, repeat_enable, filter_linear_mipmap_anisotropic;
varying vec3 terrain_position;
varying vec3 local_position;

float terrain_hash(vec2 p) {
	p = fract(p * vec2(0.1031, 0.1073));
	p += dot(p, p.yx + 19.19);
	return fract((p.x + p.y) * p.x);
}

float terrain_noise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	vec2 u = f * f * (3.0 - 2.0 * f);
	return mix(
		mix(terrain_hash(i), terrain_hash(i + vec2(1.0, 0.0)), u.x),
		mix(terrain_hash(i + vec2(0.0, 1.0)), terrain_hash(i + vec2(1.0, 1.0)), u.x),
		u.y
	);
}

vec3 sample_rock(vec3 position, vec3 world_normal, float size) {
	vec3 weights = pow(abs(world_normal), vec3(5.0));
	weights /= weights.x + weights.y + weights.z;
	vec3 p = position / size;
	return texture(rock_albedo, p.zy).rgb * weights.x
		+ texture(rock_albedo, p.xz + vec2(0.37, 0.22)).rgb * weights.y
		+ texture(rock_albedo, p.xy + vec2(0.18, 0.61)).rgb * weights.z;
}

void vertex() {
	local_position = VERTEX;
	terrain_position = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
	float distance_fade = 1.0 - smoothstep(90.0, 850.0, length(VERTEX));
	if (surface_kind == 5) {
		vec3 direction = normalize(local_position);
		float azimuth = atan(direction.z, direction.x) / TAU * 18.0;
		float row = asin(clamp(direction.y, -0.999, 0.999)) / PI * 12.0;
		float col = azimuth + mod(floor(row), 2.0) * 0.5;
		vec2 panel = abs(fract(vec2(col, row)) - 0.5);
		float seam = smoothstep(0.463, 0.49, max(panel.x, panel.y)) * distance_fade;
		float shade = terrain_hash(vec2(floor(col), floor(row)));
		ALBEDO = mix(vec3(0.57, 0.63, 0.61), vec3(0.92, 0.88, 0.78), shade * 0.6 + 0.4) * (1.0 - seam * 0.31);
		ROUGHNESS = 0.52 + shade * 0.15;
	} else {
		vec2 ground = terrain_position.xz;
		float y = terrain_position.y;
		vec3 world_normal = normalize((INV_VIEW_MATRIX * vec4(NORMAL, 0.0)).xyz);
		float outcrop = terrain_noise(ground * 0.027);
		float patch = terrain_noise(ground * 0.144);
		float grain = (terrain_noise(ground * 1.25 + vec2(y * 0.28, y * 0.44)) - 0.5) * distance_fade;
		vec3 bedrock = sample_rock(terrain_position, world_normal, surface_kind == 4 ? 139.0 : 29.0);
		float exposure = terrain_noise(vec2(ground.x + ground.y * 0.48, y * 2.4) * 0.027);
		vec3 basalt = bedrock * (0.80 + outcrop * 0.42 + exposure * 0.28 + grain * 0.17);
		vec3 grass = mix(vec3(0.04, 0.063, 0.012), vec3(0.114, 0.152, 0.031), outcrop * 0.62 + patch * 0.38);
		grass *= 1.0 + grain * 0.32;
		float dry = smoothstep(-0.08, 2.7, y + (outcrop - 0.52) * 1.8);
		vec3 sand = mix(vec3(0.29, 0.218, 0.138), vec3(0.65, 0.49, 0.29), dry);
		sand *= 0.91 + patch * 0.16 + grain * 0.12;
		float level_ground = smoothstep(0.63, 0.91, world_normal.y + (outcrop - 0.48) * 0.23);
		float vegetation = level_ground * smoothstep(2.7, 5.8, y + (patch - 0.48) * 1.9);
		float beach = level_ground * (1.0 - smoothstep(1.5, 5.2, y + (outcrop - 0.54) * 2.2));
		if (surface_kind == 1) {
			ALBEDO = sand;
			ROUGHNESS = mix(0.55, 0.93, dry);
		} else if (surface_kind == 4) {
			vec3 ash = bedrock * mix(vec3(0.50, 0.54, 0.61), vec3(1.12, 0.89, 0.77), outcrop * 0.62 + exposure * 0.38);
			float low_growth = vegetation * (1.0 - smoothstep(38.0, 205.0, y));
			ALBEDO = mix(ash, grass * 0.82, low_growth * 0.79);
			ROUGHNESS = 0.97;
		} else {
			float salt_line = (1.0 - smoothstep(0.4, 8.0, y + patch * 2.8)) * 0.42;
			ALBEDO = mix(mix(basalt * (1.0 - salt_line), grass, vegetation), sand, beach);
			ROUGHNESS = mix(0.98, 0.83, beach * (1.0 - dry) + salt_line * 0.24);
		}
	}
}
