shader_type spatial;
render_mode specular_schlick_ggx, cull_back;

uniform vec4 deep_water_color : source_color = vec4(0.026, 0.20, 0.42, 1.0);
uniform vec4 mid_water_color : source_color = vec4(0.05, 0.42, 0.66, 1.0);
uniform vec4 shallow_water_color : source_color = vec4(0.09, 0.76, 0.82, 1.0);
uniform vec4 sandbar_color : source_color = vec4(0.32, 0.90, 0.85, 1.0);
uniform vec4 foam_color : source_color = vec4(0.92, 0.98, 1.0, 1.0);
uniform vec4 mist_color : source_color = vec4(0.54, 0.72, 0.84, 1.0);

uniform float wave_strength_near : hint_range(0.0, 1.0) = 0.52;
uniform float wave_speed : hint_range(0.1, 3.0) = 1.0;

uniform float coastal_detail : hint_range(0.0, 1.0) = 0.0;
uniform vec4 runway_coast = vec4(0.0, -140.0, 126.0, 315.0);
uniform int reef_count = 0;
// xyz = (center_x, center_z, shore_radius), w = outer_reef_radius
uniform vec4 reef_zones[16];
// xy is the airfield center; zw points toward the start of the runway.
uniform vec4 airfield_reefs[8];

float hash21(vec2 p) {
	p = fract(p * vec2(123.34, 456.21));
	p += dot(p, p + 45.32);
	return fract(p.x * p.y);
}

float value_noise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	vec2 u = f * f * (3.0 - 2.0 * f);
	float a = hash21(i);
	float b = hash21(i + vec2(1.0, 0.0));
	float c = hash21(i + vec2(0.0, 1.0));
	float d = hash21(i + vec2(1.0, 1.0));
	return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
}

float fbm2(vec2 p) {
	float v = 0.0;
	v += 0.60 * value_noise(p);
	v += 0.40 * value_noise(p * 2.13 + vec2(17.1, 9.4));
	return v;
}

vec2 wave_slope(vec2 xz, float t, float swell_fade, float chop_fade, float detail_fade) {
	vec2 warp = vec2(fbm2(xz * 0.016 + vec2(t * 0.05, 0.0)), fbm2(xz * 0.021 + vec2(9.2, -t * 0.04))) * 41.0;
	vec2 wxz = xz + warp;

	vec2 d1 = vec2(0.82, 0.57);
	vec2 d2 = vec2(-0.48, 0.88);
	vec2 d3 = vec2(0.96, -0.28);
	float p1 = dot(wxz, d1) * 0.14 + t * 0.97;
	float p2 = dot(wxz, d2) * 0.21 - t * 1.25;
	float p3 = dot(wxz, d3) * 0.32 + t * 1.46;
	vec2 grad = (d1 * (cos(p1) * 0.055) + d2 * (cos(p2) * 0.047) + d3 * (cos(p3) * 0.046)) * swell_fade;
	grad *= 0.60 + value_noise(xz * 0.022 + vec2(t * 0.022, 3.6)) * 0.79;

	// Skip fine-wave work once it no longer contributes to the image.
	if (chop_fade > 0.001) {
		vec2 chop_direction = vec2(0.36, -0.93);
		float phase = dot(wxz, chop_direction) * 0.91 + t * 2.4;
		grad += chop_direction * (cos(phase) * 0.055 * chop_fade);
	}
	if (detail_fade > 0.001) {
		vec2 ripple = xz * 0.42 + vec2(t * 0.45, -t * 0.32);
		float n = value_noise(ripple);
		grad += vec2(value_noise(ripple + vec2(1.2, 0.0)) - n, value_noise(ripple + vec2(0.0, 1.2)) - n)
			* (0.42 * detail_fade);
	}

	return grad;
}

void fragment() {
	vec3 world_pos = (INV_VIEW_MATRIX * vec4(VERTEX, 1.0)).xyz;
	vec2 xz = world_pos.xz;
	float cam_dist = length(VERTEX);
	float t = TIME * wave_speed;

	// Organic coastline noise for shallow turquoise lagoons
	float coast_noise = (fbm2(xz * 0.011) - 0.5) * 42.0 + (value_noise(xz * 0.041) - 0.5) * 15.0;

	// The long, rounded runway island uses the same superellipse as its land mesh.
	vec2 runway_offset = xz - runway_coast.xy;
	float inlet_offset = (runway_offset.y - 68.0) / 74.0;
	runway_offset.x -= sin(runway_offset.y * 0.011 + 0.8) * 7.3;
	float inlet = 1.0 - step(0.0, runway_offset.x) * 0.113 * exp(-inlet_offset * inlet_offset);
	vec2 coast = abs(runway_offset / (runway_coast.zw * vec2(inlet, 1.0)));
	float runway_distance = sqrt(pow(coast.x, 3.6364) + pow(coast.y, 3.3333)) + coast_noise * 0.0038;
	float shallow_factor = 1.0 - smoothstep(0.94, 2.28, runway_distance);
	float shore = (runway_distance - 1.0) * 85.0;

	for (int i = 0; i < 16; i++) {
		if (i >= reef_count) {
			break;
		}
		vec4 z = reef_zones[i];
		float dist = length(xz - z.xy) + coast_noise;
		float shelf = 1.0 - smoothstep(z.z, z.w, dist);
		shallow_factor = max(shallow_factor, shelf);

		float coast_edge = dist - z.z;
		if (abs(coast_edge) < abs(shore)) {
			shore = coast_edge;
		}
	}
	for (int i = 0; i < 8; i++) {
		vec4 site = airfield_reefs[i];
		vec2 offset = xz - site.xy;
		if (dot(offset, offset) < 450.0 * 450.0) {
			vec2 local = vec2(dot(offset, vec2(site.w, -site.z)), dot(offset, site.zw));
			vec2 footprint = abs(local / vec2(249.0, 316.0));
			float distance_to_island = sqrt(pow(footprint.x, 3.6364) + pow(footprint.y, 3.3333));
			distance_to_island += coast_noise * 0.0038;
			shallow_factor = max(shallow_factor, 1.0 - smoothstep(0.92, 1.85, distance_to_island));
			float coast_edge = (distance_to_island - 1.0) * 170.0;
			if (abs(coast_edge) < abs(shore)) {
				shore = coast_edge;
			}
		}
	}
	float shore_foam = 0.0;
	float shoreline_fade = 1.0 - smoothstep(400.0, 3400.0, cam_dist);
	if (abs(shore) < 38.0 && shoreline_fade > 0.0) {
		float broken_edge = value_noise(xz * 0.102 + vec2(t * 0.09, -t * 0.06));
		float froth = smoothstep(0.21, 0.66, broken_edge);
		float breaker_position = 3.5 + sin(t * 1.25 + coast_noise * 0.21) * 3.2;
		float breaker = 1.0 - smoothstep(0.9, 5.2 + broken_edge * 2.4, abs(shore - breaker_position));
		shore_foam = breaker * froth * 0.83;
		if (coastal_detail > 0.5) {
			float backwash = 1.0 - smoothstep(0.9, 4.4, abs(shore - 16.0 + sin(t * 1.4 + coast_noise * 0.18) * 3.8));
			float lace = smoothstep(0.38, 0.75, value_noise(xz * 0.27 + vec2(t * 0.027, t * 0.051)));
			shore_foam = max(shore_foam, backwash * lace * 0.55);
		}
	}

	float swell_fade = 1.0 - smoothstep(260.0, 3400.0, cam_dist);
	float chop_fade = 1.0 - smoothstep(60.0, 680.0, cam_dist);
	float detail_fade = 1.0 - smoothstep(18.0, 280.0, cam_dist);
	vec2 grad = wave_slope(xz, t, swell_fade, chop_fade, detail_fade) * wave_strength_near;

	vec3 world_normal = normalize(vec3(-grad.x, 1.0, -grad.y));
	NORMAL = normalize((VIEW_MATRIX * vec4(world_normal, 0.0)).xyz);

	float total_foam = clamp(shore_foam * shoreline_fade, 0.0, 1.0);

	// Layered tropical ocean palette (deep cobalt -> coastal azure -> turquoise lagoon -> sandbar)
	float open_variation = fbm2(xz * 0.0020);
	vec3 deep_col = mix(deep_water_color.rgb, mid_water_color.rgb, open_variation * 0.42);
	vec3 reef_col = mix(mid_water_color.rgb, shallow_water_color.rgb, smoothstep(0.13, 0.86, shallow_factor));
	reef_col = mix(reef_col, sandbar_color.rgb, smoothstep(0.72, 0.98, shallow_factor) * 0.65);
	if (shallow_factor > 0.16 && cam_dist < 4000.0) {
		float reef_patch = value_noise(xz * 0.049 + vec2(9.7, 3.4)) * 0.60 + value_noise(xz * 0.11) * 0.40;
		float reef_fade = smoothstep(0.15, 0.46, shallow_factor) * (1.0 - smoothstep(1300.0, 4000.0, cam_dist));
		float coral = smoothstep(0.38, 0.74, reef_patch) * reef_fade;
		reef_col = mix(reef_col, reef_col * vec3(0.26, 0.52, 0.51), coral * 0.81);
	}

	vec3 water_rgb = mix(deep_col, reef_col, smoothstep(0.02, 0.85, shallow_factor));
	water_rgb = mix(water_rgb, foam_color.rgb, total_foam);

	float air_perspective = smoothstep(5600.0, 10500.0, cam_dist);
	ALBEDO = mix(water_rgb, mist_color.rgb * 0.54, air_perspective);
	EMISSION = mist_color.rgb * air_perspective * 0.25;
	METALLIC = mix(0.24, 0.02, clamp(shallow_factor * 0.6 + total_foam, 0.0, 1.0));
	ROUGHNESS = mix(0.24, 0.47, clamp(shallow_factor * 0.40 + total_foam + air_perspective, 0.0, 1.0));
	SPECULAR = mix(0.68, 0.23, air_perspective);
}
