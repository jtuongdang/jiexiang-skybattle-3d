shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, fog_disabled;

uniform sampler2D orbital_deck : source_color, filter_linear, repeat_disable;
uniform float artwork_aspect = 1.77778;
uniform bool flip_vertical = false;

void vertex() {
	POSITION = vec4(VERTEX.xy, 0.0001, 1.0);
}

void fragment() {
	float viewport_aspect = VIEWPORT_SIZE.x / VIEWPORT_SIZE.y;
	vec2 cover = min(vec2(viewport_aspect / artwork_aspect, artwork_aspect / viewport_aspect), vec2(1.0));
	vec2 source = (UV - 0.5) * cover + 0.5;
	if (flip_vertical) { source.y = 1.0 - source.y; }
	ALBEDO = texture(orbital_deck, source).rgb;
}
