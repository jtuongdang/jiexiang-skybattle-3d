shader_type canvas_item;
render_mode blend_add;

uniform vec4 sheen_color : source_color = vec4(1.0, 0.92, 0.72, 0.24);
uniform float cycle_seconds = 3.8;
uniform float band_width = 0.16;

void fragment() {
	float phase = fract(TIME / max(cycle_seconds, 0.5));
	// Sweep only during the first 45% of each cycle so it rests calmly between glints
	float pos = mix(-0.35, 1.35, clamp(phase / 0.45, 0.0, 1.0));
	float diag = UV.x * 0.82 + UV.y * 0.28;
	float band = exp(-pow((diag - pos) / band_width, 2.0));
	// Softly fade near outer edges so the hexagonal/chamfered frame never clips harshly
	float edge_mask = smoothstep(0.0, 0.14, UV.x) * smoothstep(1.0, 0.86, UV.x)
	                * smoothstep(0.0, 0.18, UV.y) * smoothstep(1.0, 0.82, UV.y);
	float active = step(phase, 0.45);
	COLOR = vec4(sheen_color.rgb, sheen_color.a * band * edge_mask * active);
}
