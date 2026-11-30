shader_type spatial;
render_mode cull_disabled, specular_schlick_ggx;

varying vec3 terrain_position;
varying vec3 terrain_normal;

float hash3(vec3 p) {
	p = fract(p * 0.3183099 + vec3(0.17, 0.37, 0.73));
	p *= 19.0;
	return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float stone_noise(vec3 p) {
	vec3 cell = floor(p);
	vec3 f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	float a = mix(hash3(cell), hash3(cell + vec3(1, 0, 0)), f.x);
	float b = mix(hash3(cell + vec3(0, 1, 0)), hash3(cell + vec3(1, 1, 0)), f.x);
	float c = mix(hash3(cell + vec3(0, 0, 1)), hash3(cell + vec3(1, 0, 1)), f.x);
	float d = mix(hash3(cell + vec3(0, 1, 1)), hash3(cell + vec3(1, 1, 1)), f.x);
	return mix(mix(a, b, f.y), mix(c, d, f.y), f.z);
}

void vertex() {
	terrain_position = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	terrain_normal = MODEL_NORMAL_MATRIX * NORMAL;
}

void fragment() {
	vec3 authored = COLOR.rgb;
	vec3 base_color = authored;
	float roughness = 0.85;
	float height_mask = smoothstep(4200.0, 6200.0, terrain_position.y);
	float distance_mask = 1.0 - smoothstep(10500.0, 22000.0, length(VERTEX));
	float detail = height_mask * distance_mask;
	float strata_height = terrain_position.y + 0.28 * terrain_position.x - 0.17 * terrain_position.z;
	float fine_visibility = 1.0 - smoothstep(0.3, 1.1, fwidth(strata_height) * 0.14);
	if (detail > 0.001) {
		// Use continuous world coordinates so detail carries across the tile and LOD edges.
		float up = max(0.0, normalize(terrain_normal).y);
		float broken = stone_noise(terrain_position / vec3(315.0, 155.0, 290.0));
		float coarse = stone_noise(terrain_position / vec3(72.0, 26.0, 68.0));
		float stratum = strata_height * 0.043 + 2.8 * broken + coarse * 0.9;
		float bands = (sin(stratum) * 0.5 + 0.5) * smoothstep(0.18, 0.65, coarse);
		float veins = smoothstep(0.60, 0.94, sin(stratum * 3.25 + coarse * 2.2)) * fine_visibility;
		float exposure = smoothstep(0.24, 0.59, 1.0 - up + (broken - 0.5) * 0.44 + (coarse - 0.5) * 0.17);

		vec3 rock = mix(vec3(0.27, 0.31, 0.36), vec3(0.51, 0.55, 0.59), broken * 0.48 + coarse * 0.25 + bands * 0.27);
		rock *= 1.0 - 0.1 * veins * coarse;
		vec3 snow = mix(authored, vec3(0.93, 0.95, 0.98), 0.30);
		snow *= 0.92 + coarse * 0.13;
		base_color = mix(authored, mix(snow, rock, exposure * 0.95), detail);
		roughness = mix(roughness, mix(0.72, 0.94, exposure), detail);
	}

	float offshore = smoothstep(48000.0, 51000.0, terrain_position.z)
		* smoothstep(16000.0, 18700.0, terrain_position.x)
		* (1.0 - smoothstep(61500.0, 64000.0, terrain_position.x)) * distance_mask;
	if (offshore > 0.001) {
		float slope = 1.0 - max(0.0, normalize(terrain_normal).y);
		float coarse = stone_noise(terrain_position / vec3(109.0, 64.0, 93.0));
		float fine = stone_noise(terrain_position / vec3(28.0, 21.0, 26.0));
		float land = smoothstep(4.0, 48.0, terrain_position.y);
		float cliff = land * smoothstep(0.18, 0.58, slope + (coarse - 0.5) * 0.35);
		vec3 grass = authored * mix(vec3(0.73, 0.76, 0.55), vec3(1.17, 1.04, 0.87), coarse);
		float strata = sin(strata_height * 0.065 + coarse * 3.0) * 0.5 + 0.5;
		vec3 rock = mix(vec3(0.22, 0.23, 0.20), vec3(0.52, 0.49, 0.40), 0.55 * fine + 0.45 * strata);
		vec3 beach = authored * mix(0.78, 1.06, fine);
		base_color = mix(base_color, mix(mix(beach, grass, land), rock, cliff), offshore);
	}

	float southwest = smoothstep(-64000.0, -59000.0, terrain_position.x)
		* (1.0 - smoothstep(-12000.0, 0.0, terrain_position.x))
		* smoothstep(-32000.0, -26000.0, terrain_position.z);
	float lava = southwest * smoothstep(0.80, 0.98, authored.r)
		* (1.0 - smoothstep(0.11, 0.23, authored.b)) * smoothstep(52000.0, 56500.0, terrain_position.z);
	if (southwest * distance_mask > 0.001 && terrain_position.y > 0.0) {
		float slope = 1.0 - max(0.0, normalize(terrain_normal).y);
		float patch = stone_noise(terrain_position / vec3(105.0, 47.0, 103.0));
		float strata = terrain_position.y + 0.035 * terrain_position.x + 0.076 * terrain_position.z;
		float strata_noise = stone_noise(terrain_position / vec3(520.0, 230.0, 500.0));
		float band = sin(strata * 0.026 + 4.8 * strata_noise) * 0.5 + 0.5;
		float layer = mix(0.96, mix(0.74, 1.13, band), smoothstep(0.18, 0.55, slope));
		float style = southwest * distance_mask * (1.0 - lava);
		base_color *= mix(1.0, layer * mix(0.86, 1.13, patch), style);
	}
	EMISSION = lava * vec3(0.78, 0.09, 0.006);

	ALBEDO = base_color;
	if (!OUTPUT_IS_SRGB) {
		vec3 linear_low = base_color / 12.92;
		vec3 linear_high = pow((base_color + 0.055) / 1.055, vec3(2.4));
		ALBEDO = mix(linear_low, linear_high, step(vec3(0.04045), base_color));
	}
	ROUGHNESS = roughness;
	SPECULAR = 0.38;
}
