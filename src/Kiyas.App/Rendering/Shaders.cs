namespace Kiyas.App.Rendering;

internal static class Shaders
{
    /// <summary>Tek üçgenle tüm hedefi kaplar; köşe tamponu gerektirmez.</summary>
    public const string Vertex = """
        void main() {
            vec2 p = vec2(gl_VertexID == 1 ? 3.0 : -1.0, gl_VertexID == 2 ? 3.0 : -1.0);
            gl_Position = vec4(p, 0.0, 1.0);
        }
        """;

    /// <summary>1. geçiş: çözücünün ham düzlemlerinden, kaynak çözünürlüğünde RGB.</summary>
    public const string Source = """
        uniform usampler2D uP0, uP1, uP2;
        uniform int uKind;          // 0 YUV düzlemli, 1 YUV yarı düzlemli, 2 gri, 3 RGBA, 4 GBR düzlemli
        uniform float uDivide;      // P010 gibi üst bitlere yaslı örnekler için
        uniform vec4 uRange;        // y0, ys, c0, cs
        uniform vec2 uKrKb;
        uniform vec4 uRotation;     // çıktıdan kaynağa 2x2
        uniform vec2 uInSize, uOutSize;
        uniform vec2 uChromaStep;   // 1 / alt örnekleme
        uniform vec2 uChromaSite;   // kromanın luma örneğine göre yeri (0 sol/üst, 0.5 orta)
        uniform int uTransfer;      // 0 yok, 1 PQ, 2 HLG
        uniform int uWide;          // BT.2020 -> BT.709
        uniform float uPeak;
        uniform int uChannel;       // 0 RGB, 1 Y, 2 Cb, 3 Cr
        out vec4 color;

        float raw(uint v) { return float(v) / uDivide; }

        vec2 chromaAt(ivec2 p) {
            if (uKind == 1) { uvec2 c = texelFetch(uP1, p, 0).rg; return vec2(raw(c.r), raw(c.g)); }
            return vec2(raw(texelFetch(uP1, p, 0).r), raw(texelFetch(uP2, p, 0).r));
        }

        vec2 chroma(ivec2 p) {
            vec2 at = (vec2(p) - uChromaSite) * uChromaStep;
            vec2 base = floor(at), f = at - base;
            ivec2 limit = textureSize(uP1, 0) - 1;
            ivec2 p0 = clamp(ivec2(base), ivec2(0), limit), p1 = clamp(ivec2(base) + 1, ivec2(0), limit);
            vec2 top = mix(chromaAt(p0), chromaAt(ivec2(p1.x, p0.y)), f.x);
            vec2 bottom = mix(chromaAt(ivec2(p0.x, p1.y)), chromaAt(p1), f.x);
            return mix(top, bottom, f.y);
        }

        const float m1 = 0.1593017578125, m2 = 78.84375, c1 = 0.8359375, c2 = 18.8515625, c3 = 18.6875;
        vec3 pqToLinear(vec3 e) { vec3 p = pow(max(e, 0.0), vec3(1.0 / m2)); return pow(max(p - c1, 0.0) / (c2 - c3 * p), vec3(1.0 / m1)) * 10000.0; }
        float linearToPq(float l) { float p = pow(max(l, 0.0) / 10000.0, m1); return pow((c1 + c2 * p) / (1.0 + c3 * p), m2); }
        vec3 hlgToLinear(vec3 e) {
            const float a = 0.17883277, b = 0.28466892, c = 0.55991073;
            vec3 low = e * e / 3.0, high = (exp((e - c) / a) + b) / 12.0;
            vec3 s = mix(low, high, step(0.5, e));
            float y = dot(s, vec3(0.2627, 0.6780, 0.0593));
            return 1000.0 * pow(max(y, 1e-6), 0.2) * s;
        }

        // BT.2390 tarzı parlaklık sıkıştırma: orta tonlara dokunmaz, yalnız üst bölümü 203 nite sığdırır.
        vec3 toneMap(vec3 nits) {
            const float target = 203.0;
            float level = max(nits.r, max(nits.g, nits.b));
            if (level <= 0.0) return vec3(0.0);
            float top = linearToPq(max(uPeak, target)), limit = linearToPq(target) / top;
            float e = min(linearToPq(level) / top, 1.0), knee = 1.5 * limit - 0.5;
            if (e > knee) {
                float t = (e - knee) / (1.0 - knee), t2 = t * t, t3 = t2 * t;
                e = (2.0 * t3 - 3.0 * t2 + 1.0) * knee + (t3 - 2.0 * t2 + t) * (1.0 - knee) + (-2.0 * t3 + 3.0 * t2) * limit;
            }
            return nits / level * (pqToLinear(vec3(e * top)).r / target);
        }

        void main() {
            vec2 centred = gl_FragCoord.xy - uOutSize * 0.5;
            vec2 at = vec2(dot(uRotation.xy, centred), dot(uRotation.zw, centred)) + uInSize * 0.5;
            ivec2 p = clamp(ivec2(floor(at)), ivec2(0), ivec2(uInSize) - 1);
            float alpha = 1.0;
            vec3 rgb; float luma; vec2 c = vec2(0.0);

            if (uKind == 3) {
                uvec4 v = texelFetch(uP0, p, 0);
                rgb = vec3(raw(v.r), raw(v.g), raw(v.b)) * uRange.y;
                alpha = raw(v.a) * uRange.y;
            } else if (uKind == 4) {
                rgb = vec3(raw(texelFetch(uP2, p, 0).r), raw(texelFetch(uP0, p, 0).r), raw(texelFetch(uP1, p, 0).r)) * uRange.y;
            } else {
                luma = (raw(texelFetch(uP0, p, 0).r) - uRange.x) * uRange.y;
                if (uKind != 2) c = (chroma(p) - uRange.z) * uRange.w;
                float r = luma + 2.0 * (1.0 - uKrKb.x) * c.y, b = luma + 2.0 * (1.0 - uKrKb.y) * c.x;
                rgb = vec3(r, (luma - uKrKb.x * r - uKrKb.y * b) / (1.0 - uKrKb.x - uKrKb.y), b);
            }

            if (uChannel != 0) {
                if (uKind >= 3) {
                    luma = dot(rgb, vec3(0.2126, 0.7152, 0.0722));
                    c = vec2((rgb.b - luma) / 1.8556, (rgb.r - luma) / 1.5748);
                }
                float v = uChannel == 1 ? luma : uChannel == 2 ? c.x + 0.5 : c.y + 0.5;
                color = vec4(vec3(v), 1.0);
                return;
            }

            if (uTransfer != 0) {
                rgb = toneMap(uTransfer == 1 ? pqToLinear(clamp(rgb, 0.0, 1.0)) : hlgToLinear(clamp(rgb, 0.0, 1.0)));
            } else if (uWide != 0) {
                rgb = pow(max(rgb, 0.0), vec3(2.4));
            }
            if (uWide != 0) {
                rgb = vec3(dot(rgb, vec3(1.6605, -0.5876, -0.0728)), dot(rgb, vec3(-0.1246, 1.1329, -0.0083)), dot(rgb, vec3(-0.0182, -0.1006, 1.1187)));
            }
            if (uTransfer != 0 || uWide != 0) rgb = pow(clamp(rgb, 0.0, 1.0), vec3(1.0 / 2.4));
            color = vec4(clamp(rgb, 0.0, 1.0), alpha);
        }
        """;

    /// <summary>2. geçiş (yalnız fark görünümü): A'nın çözünürlüğünde |A - B|.</summary>
    public const string Difference = """
        uniform sampler2D uA, uB;
        uniform vec4 uMap;          // A pikseli -> B dokusu: uv = p * xy + zw
        uniform int uLumaOnly;
        out vec4 color;
        void main() {
            ivec2 p = ivec2(gl_FragCoord.xy);
            vec2 uv = gl_FragCoord.xy * uMap.xy + uMap.zw;
            if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0)))) { color = vec4(0.0); return; }
            vec3 d = texelFetch(uA, p, 0).rgb - textureLod(uB, uv, 0.0).rgb;
            if (uLumaOnly != 0) d = vec3(dot(d, vec3(0.2126, 0.7152, 0.0722)));
            color = vec4(abs(d), 1.0);
        }
        """;

    /// <summary>Son geçiş: bir dokuyu ekrandaki yerine, yakınlaştırma ve görüntü ayarlarıyla çizer.</summary>
    public const string Compose = """
        uniform sampler2D uTexture;
        uniform vec4 uMap;          // ekran pikseli -> doku: uv = p * xy + zw
        uniform vec2 uSize;         // dokunun piksel boyutu
        uniform float uScale;       // ekran pikseli / doku pikseli
        uniform int uNearest, uGrid, uMode; // uMode 0 görüntü, 1 fark, 2 ısı haritası
        uniform float uLod, uGain, uExposure, uGamma;
        uniform vec3 uBackdrop;
        out vec4 color;

        vec3 heat(float t) {
            t = clamp(t, 0.0, 1.0);
            vec3 c0 = vec3(0.03, 0.03, 0.07), c1 = vec3(0.27, 0.05, 0.42), c2 = vec3(0.80, 0.20, 0.30), c3 = vec3(0.99, 0.62, 0.15), c4 = vec3(0.99, 0.99, 0.80);
            if (t < 0.25) return mix(c0, c1, t * 4.0);
            if (t < 0.5) return mix(c1, c2, t * 4.0 - 1.0);
            if (t < 0.75) return mix(c2, c3, t * 4.0 - 2.0);
            return mix(c3, c4, t * 4.0 - 3.0);
        }

        void main() {
            vec2 uv = gl_FragCoord.xy * uMap.xy + uMap.zw;
            if (any(lessThan(uv, vec2(0.0))) || any(greaterThanEqual(uv, vec2(1.0)))) { color = vec4(uBackdrop, 1.0); return; }
            vec2 texel = uv * uSize;
            vec4 c = uNearest != 0 ? texelFetch(uTexture, ivec2(texel), 0) : textureLod(uTexture, uv, uLod);
            vec3 rgb = c.rgb;
            if (uMode == 1) rgb = clamp(rgb * uGain, 0.0, 1.0);
            else if (uMode == 2) rgb = heat(max(rgb.r, max(rgb.g, rgb.b)) * uGain);
            else {
                if (uExposure != 1.0) rgb *= uExposure;
                if (uGamma != 1.0) rgb = pow(clamp(rgb, 0.0, 1.0), vec3(1.0 / uGamma));
                if (c.a < 1.0) {
                    vec2 cell = floor(gl_FragCoord.xy / 8.0);
                    vec3 checker = vec3(mod(cell.x + cell.y, 2.0) < 0.5 ? 0.20 : 0.28);
                    rgb = mix(checker, rgb, c.a);
                }
            }
            if (uGrid != 0) {
                vec2 edge = fract(texel) * uScale;
                if (edge.x < 1.0 || edge.y < 1.0) rgb = mix(rgb, vec3(dot(rgb, vec3(0.3, 0.6, 0.1)) > 0.45 ? 0.0 : 1.0), 0.16);
            }
            color = vec4(clamp(rgb, 0.0, 1.0), 1.0);
        }
        """;
}
