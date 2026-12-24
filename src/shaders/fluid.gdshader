shader_type canvas_item;
render_mode unshaded;

uniform sampler2D cells : filter_nearest, repeat_disable;
uniform vec2 tiles;

ivec3 cell(ivec2 p) {
	if (p.x < 0 || p.y < 0 || p.x >= int(tiles.x) || p.y >= int(tiles.y)) return ivec3(0);
	return ivec3(texelFetch(cells, p, 0).rgb * 255.0 + 0.5);
}

float hash(vec2 p) { return fract(sin(dot(p, vec2(12.9898, 78.233))) * 43758.5453); }

float noise(vec2 p) {
	vec2 i = floor(p), f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	return mix(mix(hash(i), hash(i + vec2(1, 0)), f.x), mix(hash(i + vec2(0, 1)), hash(i + vec2(1, 1)), f.x), f.y);
}

void fragment() {
	vec2 px = floor(UV * tiles * 8.0);
	ivec2 t = ivec2(px / 8.0);
	vec2 f = px - vec2(t) * 8.0;
	ivec3 c = cell(t);
	vec4 o = vec4(0.0);
	if (c.r > 0) {
		bool under = cell(t + ivec2(0, -1)).r == c.r;
		float h = float(c.g);
		ivec3 side = cell(t + ivec2(f.x < 4.0 ? -1 : 1, 0));
		if (side.r == c.r) h = mix(h, float(side.g), abs(f.x - 3.5) / 8.0);
		float wave = sin(px.x * 0.23 + TIME * 2.6) * 0.6 + sin(px.x * 0.11 - TIME * 1.7) * 0.5;
		float d = under ? 9.0 : h + (c.g > 1 ? wave : 0.0) - (8.0 - f.y) + 0.5;
		if (d > 0.0) {
			if (c.r == 1) {
				float ripple = noise(vec2(px.x * 0.09 + TIME * 0.25, px.y * 0.22 - TIME * 0.1));
				vec3 deep = ripple > 0.62 ? vec3(0.16, 0.42, 0.66) : vec3(0.10, 0.30, 0.54);
				o = vec4(d < 1.2 && !under ? vec3(0.62, 0.88, 0.95) : deep, d < 1.2 && !under ? 0.85 : 0.55);
			} else {
				float n = noise(vec2(px.x * 0.12 - TIME * 0.15, px.y * 0.16 + TIME * 0.1)) * 0.65 + noise(px * 0.3 + TIME * 0.2) * 0.35;
				vec3 l = n > 0.66 ? vec3(1.0, 0.86, 0.38) : n > 0.5 ? vec3(0.98, 0.52, 0.12) : n > 0.34 ? vec3(0.84, 0.26, 0.08) : vec3(0.48, 0.10, 0.10);
				o = vec4(d < 1.2 && !under ? vec3(1.0, 0.92, 0.55) : l, 1.0);
			}
		}
	}
	for (int k = 0; k < 3; k++) {
		if (cell(t + ivec2(0, k)).b == 0) continue;
		float up = (float(k) * 8.0 + 8.0 - f.y) / 21.0;
		float n = noise(vec2(px.x * 0.34, px.y * 0.2 + TIME * 7.0)) * 0.7 + noise(vec2(px.x * 0.16 + TIME, px.y * 0.1 + TIME * 4.0)) * 0.5;
		float heat = n + 0.35 - up * 1.05;
		if (heat > 0.3) {
			vec3 l = heat > 0.85 ? vec3(1.0, 0.95, 0.7) : heat > 0.62 ? vec3(1.0, 0.72, 0.22) : heat > 0.44 ? vec3(0.95, 0.38, 0.1) : vec3(0.6, 0.12, 0.12);
			o = vec4(l, 1.0);
		}
		break;
	}
	COLOR = o;
}
