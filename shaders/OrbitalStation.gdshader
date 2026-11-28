shader_type spatial;
render_mode diffuse_burley, specular_schlick_ggx;

uniform vec4 metal_tint : source_color = vec4(0.32, 0.38, 0.46, 1.0);
uniform float metal_amount = 0.55;
varying vec3 station_position;
varying vec3 station_normal;

float hash31(vec3 p) {
    p = fract(p * 0.1031);
    p += dot(p, p.yzx + 33.33);
    return fract((p.x + p.y) * p.z);
}

void vertex() {
    station_position = VERTEX;
    station_normal = NORMAL;
}

void fragment() {
    vec3 weights = pow(abs(normalize(station_normal)), vec3(7.0));
    weights /= max(0.0001, weights.x + weights.y + weights.z);
    vec3 q = station_position + vec3(43.6, 39.4, 24.3);
    vec2 uv = q.yz * weights.x + q.xz * weights.y + q.xy * weights.z;
    vec2 tile = uv / vec2(10.7, 18.4);
    tile.x += 0.47 * mod(floor(tile.y), 2.0);
    vec2 patch = floor(tile);
    vec2 edge = min(fract(tile), 1.0 - fract(tile));
    float detail = 1.0 - smoothstep(0.004, 0.032, min(edge.x, edge.y));
    float shade = hash31(vec3(patch, floor(q.x * 0.091)));
    float grime = hash31(floor(q * vec3(0.17, 0.16, 0.16)));
    float grain = hash31(floor(q * 3.1));
    float scuff = smoothstep(0.76, 0.94, grime) * (0.23 + 0.77 * grain);
    ALBEDO = metal_tint.rgb * mix(vec3(1.0), COLOR.rgb, 0.56)
        * (0.67 + shade * 0.27 + grain * 0.035 - detail * 0.30 - scuff * 0.19);
    ROUGHNESS = 0.43 + grime * 0.19 + detail * 0.19 + scuff * 0.13;
    METALLIC = metal_amount;
}
