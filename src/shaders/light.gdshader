shader_type canvas_item;
render_mode blend_mul, unshaded;

uniform sampler2D light : filter_linear, repeat_disable;
uniform vec2 pixels;
const float BANDS = 9.0;

float bayer(ivec2 p) {
	int x = p.x & 3, y = p.y & 3;
	int v = ((x ^ y) & 1) * 8 + (y & 1) * 4 + (((x ^ y) >> 1) & 1) * 2 + ((y >> 1) & 1);
	return (float(v) + 0.5) / 16.0;
}

void fragment() {
	vec2 px = floor(UV * pixels);
	vec3 c = texture(light, (px + 0.5) / pixels).rgb;
	float m = max(c.r, max(c.g, c.b));
	float f = m * BANDS, i = floor(f), k = fract(f);
	float strip = smoothstep(0.35, 0.65, k) > bayer(ivec2(px)) ? 1.0 : 0.0;
	float q = min((i + strip) / BANDS, 1.0);
	COLOR = vec4(m > 0.001 ? c * (q / m) : vec3(0.0), 1.0);
}
