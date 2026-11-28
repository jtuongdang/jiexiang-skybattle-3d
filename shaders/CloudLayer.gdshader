shader_type spatial;
render_mode unshaded, blend_mix, depth_draw_never, cull_disabled, shadows_disabled;

uniform sampler2D cloud_atlas : source_color, filter_linear_mipmap, repeat_disable;
uniform vec4 lit_color : source_color = vec4(1.0, 0.99, 0.98, 1.0);
uniform vec4 shadow_color : source_color = vec4(0.62, 0.78, 0.94, 1.0);
uniform vec4 rim_color : source_color = vec4(1.0, 0.97, 0.90, 1.0);
uniform vec3 sun_direction = vec3(-0.45, 0.65, 0.55);
uniform vec3 horizon_fog_color = vec3(0.54, 0.79, 0.97);
varying vec3 cloud_parameters;

void vertex() {
	cloud_parameters = INSTANCE_CUSTOM.rgb;
	vec3 facing = normalize(INV_VIEW_MATRIX[3].xyz - MODEL_MATRIX[3].xyz);
	vec3 right = cross(vec3(0.0, 1.0, 0.0), facing);
	if (dot(right, right) < 0.0001) {
		right = INV_VIEW_MATRIX[0].xyz;
	}
	right = normalize(right);
	vec3 up = normalize(cross(facing, right));
	MODELVIEW_MATRIX = VIEW_MATRIX * mat4(
		vec4(right * length(MODEL_MATRIX[0].xyz), 0.0),
		vec4(up * length(MODEL_MATRIX[1].xyz), 0.0),
		vec4(facing, 0.0),
		MODEL_MATRIX[3]
	);
}

void fragment() {
	float tile_index = floor(cloud_parameters.x * 4.0 + 0.5);
	vec2 tile = vec2(mod(tile_index, 2.0), floor(tile_index * 0.5));
	vec2 uv = vec2(mix(UV.x, 1.0 - UV.x, cloud_parameters.z), UV.y);
	vec4 cloud = texture(cloud_atlas, (tile + mix(vec2(0.003), vec2(0.997), uv)) * 0.5);
	float edge_fade = smoothstep(0.0, 0.044, min(min(UV.x, 1.0 - UV.x), min(UV.y, 1.0 - UV.y)));
	float value = dot(cloud.rgb, vec3(0.22, 0.62, 0.16));
	float illumination = smoothstep(0.14, 0.92, value);
	vec3 world_view = normalize((INV_VIEW_MATRIX * vec4(-VIEW, 0.0)).xyz);
	float forward_scatter = pow(max(dot(world_view, normalize(sun_direction)), 0.0), 8.0);
	vec3 light = mix(shadow_color.rgb * 0.83, lit_color.rgb, illumination);
	light += rim_color.rgb * forward_scatter * illumination * 0.15;
	float camera_distance = length(VERTEX);
	ALBEDO = mix(light, horizon_fog_color, smoothstep(1300.0, 7600.0, camera_distance) * 0.29);
	float distance_fade = smoothstep(240.0, 540.0, camera_distance) * (1.0 - smoothstep(7700.0, 10400.0, camera_distance));
	ALPHA = pow(cloud.a, 1.25) * edge_fade * distance_fade * cloud_parameters.y;
}
