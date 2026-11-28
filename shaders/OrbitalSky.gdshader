shader_type sky;

float hash21(vec2 p) {
    vec3 q = fract(p.xyx * vec3(0.1031, 0.1030, 0.0973));
    q += dot(q, q.yzx + 33.33);
    return fract((q.x + q.y) * q.z);
}

float field(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 t = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash21(i), hash21(i + vec2(1, 0)), t.x),
               mix(hash21(i + vec2(0, 1)), hash21(i + vec2(1, 1)), t.x), t.y);
}

float hash31(vec3 p) {
    p = fract(p * vec3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yzx + 33.33);
    return fract((p.x + p.y) * p.z);
}

float gas_noise(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 t = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(mix(hash31(i), hash31(i + vec3(1, 0, 0)), t.x),
            mix(hash31(i + vec3(0, 1, 0)), hash31(i + vec3(1, 1, 0)), t.x), t.y),
        mix(mix(hash31(i + vec3(0, 0, 1)), hash31(i + vec3(1, 0, 1)), t.x),
            mix(hash31(i + vec3(0, 1, 1)), hash31(i + vec3(1, 1, 1)), t.x), t.y), t.z);
}

float star_layer(vec2 uv, float scale, float density, float size) {
    vec2 grid = uv * vec2(scale, scale * 0.5);
    vec2 id = floor(grid);
    float seed = hash21(id);
    vec2 offset = vec2(hash21(id + 8.0), hash21(id + 91.0)) * 0.58 + 0.21;
    float radius = length(fract(grid) - offset);
    return step(density, seed) * (1.0 - smoothstep(0.015, size, radius)) * (0.52 + seed * 0.48);
}

void sky() {
    vec3 ray = EYEDIR;
    vec3 centre = normalize(vec3(0.96, 0.82, -0.18)) * 4.1;
    vec3 sun = normalize(vec3(0.78, 0.55, 0.72));
    vec3 axis = normalize(vec3(-0.47, 1.0, -0.22));
    float planet_radius = 1.93;

    vec2 polar = vec2(atan(ray.z, ray.x) / TAU + 0.5, asin(ray.y) / PI + 0.5);
    float star = star_layer(polar, 610.0, 0.929, 0.099) * 0.24;
    float bright = star_layer(polar + 0.247, 238.0, 0.972, 0.073) * 0.70;
    float dust = field(polar * vec2(9.0, 7.0)) * smoothstep(0.10, 0.58, field(polar * vec2(5, 3)));
    vec3 color = vec3(0.0015, 0.003, 0.009) + dust * vec3(0.009, 0.027, 0.052);
    color += star * vec3(0.66, 0.78, 1.0) + bright * vec3(0.83, 0.88, 1.0);

    float toward = dot(ray, centre);
    float miss_sq = dot(centre, centre) - toward * toward;
    float chord_sq = planet_radius * planet_radius - miss_sq;
    float surface_dist = toward - sqrt(max(0.0, chord_sq));
    if (toward > 0.0) {
        float limb = 1.0 - smoothstep(0.0, 0.22, sqrt(max(0.0, miss_sq)) - planet_radius);
        color += vec3(0.07, 0.13, 0.36) * limb * limb * 0.55;
    }

    if (toward > 0.0 && chord_sq > 0.0) {
        vec3 normal = normalize(ray * surface_dist - centre);
        float lat = dot(normal, axis);
        vec3 horizontal = normal - axis * lat;
        float shear = gas_noise(horizontal * 4.7 + axis * lat * 13.0);
        float warped_lat = lat + 0.10 * (shear - 0.5);
        float swirls = gas_noise(horizontal * 10.0 + axis * warped_lat * 30.0);
        float fine = gas_noise(horizontal * 26.0 + axis * (warped_lat + 0.06 * swirls) * 67.0);
        float ribbons = 0.5 + 0.5 * sin(warped_lat * 96.0 + 2.1 * swirls + sin(warped_lat * 21.0));
        float cloud = 0.29 * ribbons + 0.46 * swirls + 0.25 * fine;
        float tempest = smoothstep(-0.98, -0.05, lat + 0.2 * shear);
        vec3 deep = mix(vec3(0.043, 0.046, 0.13), vec3(0.012, 0.11, 0.22), tempest);
        vec3 cloud_color = mix(vec3(0.26, 0.21, 0.51), vec3(0.12, 0.53, 0.64), tempest);
        float lit = smoothstep(-0.65, 0.88, dot(normal, normalize(vec3(-0.21, 0.24, 0.95))));
        float edge = pow(1.0 - max(0.0, dot(normal, -ray)), 3.7);
        color = mix(deep, cloud_color, smoothstep(0.17, 0.88, cloud)) * (0.24 + lit * 0.75);
        color += vec3(0.14, 0.28, 0.65) * edge * (0.18 + 0.64 * lit);
    }

    float denominator = dot(ray, axis);
    if (abs(denominator) > 0.001) {
        float ring_dist = dot(centre, axis) / denominator;
        if (ring_dist > 0.0 && (toward <= 0.0 || chord_sq <= 0.0 || ring_dist < surface_dist)) {
            vec3 ring_offset = ray * ring_dist - centre;
            float ring_r = length(ring_offset);
            float width = smoothstep(2.17, 2.30, ring_r) * (1.0 - smoothstep(3.34, 3.60, ring_r));
            float division = (ring_r - 2.77) * 56.0;
            float gaps = 1.0 - 0.86 * exp(-division * division);
            float grains = 0.45 + 0.35 * field(vec2(ring_r * 44.0, 2.0)) + 0.2 * sin(ring_r * 348.0);
            float light_side = smoothstep(-0.95, 0.95, dot(normalize(ring_offset), sun));
            vec3 ring_color = mix(vec3(0.18, 0.44, 0.68), vec3(0.77, 0.49, 0.54), light_side);
            color = mix(color, ring_color * (0.62 + grains * 0.5), width * grains * gaps * 0.65);
        }
    }

    float sun_distance = max(0.0, 1.0 - dot(ray, sun));
    color += vec3(0.56, 0.20, 0.076) * exp(-sun_distance * 120.0) * 0.30;
    color += vec3(1.64, 0.94, 0.50) * exp(-sun_distance * 6100.0);
    COLOR = color;
}
