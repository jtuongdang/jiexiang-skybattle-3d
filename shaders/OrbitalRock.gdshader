shader_type spatial;
render_mode diffuse_burley, specular_schlick_ggx;

uniform vec4 stone_tint : source_color = vec4(0.28, 0.35, 0.48, 1.0);
uniform float metal_amount = 0.10;
varying vec3 rock_position;

float hash31(vec3 p) {
    p = fract(p * 0.1031);
    p += dot(p, p.yzx + 33.33);
    return fract((p.x + p.y) * p.z);
}

float field(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 t = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(mix(hash31(i), hash31(i + vec3(1, 0, 0)), t.x),
            mix(hash31(i + vec3(0, 1, 0)), hash31(i + vec3(1, 1, 0)), t.x), t.y),
        mix(mix(hash31(i + vec3(0, 0, 1)), hash31(i + vec3(1, 0, 1)), t.x),
            mix(hash31(i + vec3(0, 1, 1)), hash31(i + vec3(1, 1, 1)), t.x), t.y), t.z);
}

void vertex() {
    rock_position = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
    vec3 p = rock_position;
    float strata = field(p * vec3(0.061, 0.017, 0.048));
    float chips = field(p * vec3(0.29, 0.15, 0.25));
    float fracture = sin(p.y * 0.091 + p.z * 0.079 + strata * 12.0 + chips * 2.2);
    float grooves = 1.0 - smoothstep(0.023, 0.38, abs(fracture));
    float fine = field(p * 0.79);
    float relief = 1.25 * strata + 0.74 * chips + 0.18 * fine - 0.78 * grooves;
    vec3 dx = dFdx(VERTEX);
    vec3 dy = dFdy(VERTEX);
    vec3 n = normalize(NORMAL);
    vec3 u = cross(dy, n);
    vec3 v = cross(n, dx);
    float area = dot(dx, u);
    NORMAL = normalize(abs(area) * n - sign(area) * (dFdx(relief) * u + dFdy(relief) * v));
    ALBEDO = stone_tint.rgb * mix(vec3(1.0), COLOR.rgb, 0.54)
        * (0.49 + 0.48 * strata + 0.29 * chips + 0.13 * fine - 0.30 * grooves);
    ROUGHNESS = 0.79 + 0.16 * chips;
    METALLIC = metal_amount;
}
