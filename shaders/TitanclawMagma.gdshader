shader_type spatial;
render_mode unshaded, blend_add, cull_back, depth_draw_never, shadows_disabled;

uniform float reactor : hint_range(0.0, 3.0) = 0.24;
uniform float overdrive : hint_range(0.0, 1.0) = 0.0;
uniform float crown : hint_range(0.0, 1.0) = 0.0;
uniform float critical : hint_range(0.0, 1.0) = 0.0;
uniform bool crown_surface = false;
varying vec3 ship_position;

void vertex() {
    ship_position = VERTEX;
}

void fragment() {
    float flight = 0.4 + 0.6 * pow(0.5 + 0.5 * sin(ship_position.z * 0.22 - TIME * (2.0 + overdrive * 4.0)), 3.0);
    float across = clamp((ship_position.x + 15.0) / 30.0, 0.0, 1.0);
    float crown_wave = smoothstep(across - 0.16, across + 0.05, crown);
    float flicker = mix(1.0, step(0.25, fract(sin(floor(TIME * 15.0) * 41.7) * 43758.5)), critical * 0.72);
    vec3 tint = mix(vec3(1.0, 0.055, 0.012), vec3(1.0, 0.62, 0.21), overdrive);
    ALBEDO = tint * (reactor * flight + (crown_surface ? crown_wave * crown * 0.9 : 0.0)) * flicker;
    ALPHA = 0.76;
}
