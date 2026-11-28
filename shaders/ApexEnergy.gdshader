shader_type spatial;
render_mode diffuse_burley, specular_schlick_ggx;
uniform vec4 energy_color : source_color = vec4(0.55, 0.13, 1.0, 1.0);
uniform float power = 1.0;
varying vec3 model_pos;
void vertex() { model_pos = VERTEX; }
void fragment() {
    float flow = pow(0.5 + 0.5 * sin(model_pos.z * 1.8 + TIME * (3.5 + power)), 5.0);
    ALBEDO = energy_color.rgb * 0.3;
    METALLIC = 0.3;
    ROUGHNESS = 0.23;
    EMISSION = energy_color.rgb * (0.65 + flow * 1.5) * power;
}
