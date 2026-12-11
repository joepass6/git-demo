// 海洞 · 鱼体品质外观 —— 彩虹
// 用途：SpriteRenderer 鱼体材质。用四色循环色带做虹彩身体，叠加强色散、流动高光与彩色边缘。
// 渲染约定与 Unity 内置 Sprites/Default 一致：预乘 alpha（Blend One OneMinusSrcAlpha + rgb *= a）。
// 默认参数已按“彩虹鱼”调好：新建材质即可直接看到效果，再按鱼种微调。
Shader "Custom/Haodong/FishBodyRainbow"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)

        [Header(Base)]
        _Blend ("效果混合 Blend", Range(0, 1)) = 0.62
        _Brightness ("整体亮度", Range(0, 2)) = 1.0
        _PatternKeep ("花纹保留", Range(0, 1)) = 0.4

        [Header(Rainbow)]
        _ColorA ("色带 A", Color) = (0.30, 0.95, 1.0, 1)
        _ColorB ("色带 B", Color) = (0.35, 0.50, 1.0, 1)
        _ColorC ("色带 C", Color) = (0.95, 0.45, 0.90, 1)
        _ColorD ("色带 D", Color) = (1.0, 0.85, 0.40, 1)
        _Saturation ("色彩饱和度", Range(0, 1)) = 0.85
        _HueScale ("色带密度", Range(0.1, 8)) = 1.4
        _HueShift ("色相偏移", Range(0, 1)) = 0.0
        _HueSpeed ("色相流动速度", Range(-2, 2)) = 0.12
        _FlowSpeed ("流动速度", Range(-4, 4)) = 0.6
        _FlowAngle ("流动角度", Range(0, 360)) = 22

        [Header(Noise)]
        _NoiseScale ("噪波缩放", Range(0.5, 32)) = 6.0
        _NoiseSpeed ("噪波速度", Range(0, 4)) = 0.4
        _NoiseStrength ("噪波扰动强度", Range(0, 2)) = 0.6

        [Header(Sheen)]
        _SheenIntensity ("流光强度", Range(0, 4)) = 0.55
        _SheenSoftness ("流光宽度", Range(0, 1)) = 0.5

        [Header(Edge)]
        _EdgeColor ("边缘高光颜色", Color) = (1, 1, 1, 1)
        _EdgeRainbowMix ("边缘彩虹混合", Range(0, 1)) = 0.85
        _EdgeIntensity ("边缘高光强度", Range(0, 4)) = 1.15
        _EdgeWidth ("边缘高光宽度(像素)", Range(0.5, 8)) = 2.2
        _EdgePower ("边缘高光锐度", Range(0.2, 4)) = 1.2
        _LightDir ("高光方向(平面)", Vector) = (-0.55, 0.83, 0, 0)

        [Header(Dispersion)]
        _Dispersion ("色散强度", Range(0, 1)) = 0.35
        _DispersionWidth ("色散间距", Range(0, 4)) = 1.0

        [Header(Pulse)]
        _PulseSpeed ("呼吸速度", Range(0, 8)) = 2.2
        _PulseAmount ("呼吸幅度", Range(0, 0.5)) = 0.07

        [HideInInspector] _RendererColor ("RendererColor", Color) = (1, 1, 1, 1)
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
        }

        Cull Off
        Lighting Off
        ZWrite Off
        Fog { Mode Off }
        Blend One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct appdata_t
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float2 texcoord : TEXCOORD0;
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                fixed4 color : COLOR;
                float2 texcoord : TEXCOORD0;
            };

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            fixed4 _Color;
            fixed4 _RendererColor;
            fixed4 _ColorA;
            fixed4 _ColorB;
            fixed4 _ColorC;
            fixed4 _ColorD;
            fixed4 _EdgeColor;
            float _Blend;
            float _Brightness;
            float _PatternKeep;
            float _Saturation;
            float _HueScale;
            float _HueShift;
            float _HueSpeed;
            float _FlowSpeed;
            float _FlowAngle;
            float _NoiseScale;
            float _NoiseSpeed;
            float _NoiseStrength;
            float _SheenIntensity;
            float _SheenSoftness;
            float _EdgeRainbowMix;
            float _EdgeIntensity;
            float _EdgeWidth;
            float _EdgePower;
            float4 _LightDir;
            float _Dispersion;
            float _DispersionWidth;
            float _PulseSpeed;
            float _PulseAmount;

            inline float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            inline float ValueNoise(float2 p)
            {
                float2 cell = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                float a = Hash21(cell);
                float b = Hash21(cell + float2(1.0, 0.0));
                float c = Hash21(cell + float2(0.0, 1.0));
                float d = Hash21(cell + float2(1.0, 1.0));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            // 四色闭环色带：A→B→C→D→A，t 取任意实数，内部自动取小数部分
            inline float3 RainbowPalette(float t)
            {
                t = frac(t) * 4.0;
                float3 c = lerp(_ColorA.rgb, _ColorB.rgb, saturate(t));
                c = lerp(c, _ColorC.rgb, saturate(t - 1.0));
                c = lerp(c, _ColorD.rgb, saturate(t - 2.0));
                c = lerp(c, _ColorA.rgb, saturate(t - 3.0));
                return c;
            }

            v2f vert(appdata_t v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.texcoord = v.texcoord;
                o.color = v.color * _Color * _RendererColor;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 uv = i.texcoord;
                float4 tex = tex2D(_MainTex, uv);
                clip(tex.a - 0.001);

                fixed4 tint = i.color;
                float luma = dot(tex.rgb, float3(0.299, 0.587, 0.114));

                float ang = radians(_FlowAngle);
                float sa = sin(ang);
                float ca = cos(ang);
                float2 p = uv - 0.5;
                float2 rp = float2(p.x * ca - p.y * sa, p.x * sa + p.y * ca);

                float2 nUV = uv * _NoiseScale + float2(_Time.y * _NoiseSpeed, -_Time.y * _NoiseSpeed * 0.63);
                float noise = ValueNoise(nUV) * 0.65 + ValueNoise(nUV * 1.9 + 17.3) * 0.35;

                float phase = rp.x * _HueScale + rp.y * _HueScale * 0.25
                            + (noise - 0.5) * _NoiseStrength
                            + _Time.y * _FlowSpeed;
                float hue = phase + _HueShift + _Time.y * _HueSpeed;

                // 色散：R/B 通道取色相略微偏移，形成虹彩分光
                float disp = _Dispersion * _DispersionWidth * 0.15;
                float3 rainbow;
                rainbow.r = RainbowPalette(hue - disp).r;
                rainbow.g = RainbowPalette(hue).g;
                rainbow.b = RainbowPalette(hue + disp).b;

                // 饱和度与明暗：暗部压低虹彩，保留原画花纹层次
                float gray = dot(rainbow, float3(0.299, 0.587, 0.114));
                rainbow = lerp(float3(gray, gray, gray), rainbow, saturate(_Saturation));

                // 边缘：四邻域 alpha 最小值越接近 0，越贴近轮廓
                float2 texel = _MainTex_TexelSize.xy * _EdgeWidth;
                float aL = tex2D(_MainTex, uv - float2(texel.x, 0.0)).a;
                float aR = tex2D(_MainTex, uv + float2(texel.x, 0.0)).a;
                float aD = tex2D(_MainTex, uv - float2(0.0, texel.y)).a;
                float aU = tex2D(_MainTex, uv + float2(0.0, texel.y)).a;

                float rim = saturate(1.0 - min(min(aL, aR), min(aD, aU)));
                rim = pow(rim, _EdgePower);

                float2 grad = float2(aR - aL, aU - aD);
                float2 gradDir = grad / max(length(grad), 1e-4);
                float2 lightDir = normalize(_LightDir.xy + float2(1e-4, 1e-4));
                float dirMask = saturate(dot(gradDir, lightDir) * 0.5 + 0.5);
                rim *= lerp(0.45, 1.0, dirMask);

                // 流光：色带密度的两倍，随流动扫过
                float bandExp = lerp(10.0, 1.2, saturate(_SheenSoftness));
                float band = pow(saturate(1.0 - abs(frac(phase * 2.0) * 2.0 - 1.0)), bandExp);

                float patternMask = lerp(1.0, saturate(luma * 1.5 + 0.12), saturate(_PatternKeep));
                float pulse = 1.0 + _PulseAmount * sin(_Time.y * _PulseSpeed);

                float3 sheenTint = lerp(_EdgeColor.rgb, RainbowPalette(hue + 0.12), 0.6);
                float3 sheenCol = sheenTint * band * _SheenIntensity
                                * patternMask * (0.6 + 0.4 * noise) * pulse;

                float3 edgeTint = lerp(_EdgeColor.rgb, RainbowPalette(hue + 0.33), saturate(_EdgeRainbowMix));
                float3 edgeCol = edgeTint * rim * _EdgeIntensity * pulse;

                float3 art = tex.rgb;
                float3 rainbowBody = rainbow * lerp(0.42, 1.18, luma);
                float3 effectCol = rainbowBody * _Brightness + sheenCol + edgeCol;

                float3 col = lerp(art, effectCol, saturate(_Blend)) * tint.rgb;
                float a = tex.a * tint.a;
                return fixed4(col * a, a);
            }
            ENDCG
        }
    }

    Fallback "Sprites/Default"
}
