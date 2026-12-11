// 海洞 · 鱼体品质外观 —— 银
// 用途：SpriteRenderer 鱼体材质。保留原画花纹，叠加冷银流光、定向边缘高光与轻微色散。
// 渲染约定与 Unity 内置 Sprites/Default 保持一致：预乘 alpha（Blend One OneMinusSrcAlpha + rgb *= a），
// 以配合桌面透明窗口的 PremultiplyBGRA 上屏流程。
// 默认参数已按“银鱼”调好：新建材质即可直接看到效果，再按鱼种微调。
Shader "Custom/Haodong/FishBodySilver"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)

        [Header(Base)]
        _Blend ("效果混合 Blend", Range(0, 1)) = 0.72
        _Brightness ("整体亮度", Range(0, 2)) = 1.0
        _PatternKeep ("花纹保留", Range(0, 1)) = 0.55
        _BaseTint ("银体基色", Color) = (0.68, 0.79, 0.92, 1)
        _BaseTintAmount ("基色混合量", Range(0, 1)) = 0.22

        [Header(Sheen)]
        _SheenColor ("流光颜色", Color) = (0.86, 0.95, 1, 1)
        _SheenIntensity ("流光强度", Range(0, 4)) = 1.15
        _SheenSoftness ("流光宽度", Range(0, 1)) = 0.45
        _FlowSpeed ("流动速度", Range(-4, 4)) = 0.55
        _FlowScale ("流动密度", Range(0.2, 16)) = 3.0
        _FlowAngle ("流动角度", Range(0, 360)) = 28

        [Header(Noise)]
        _NoiseScale ("噪波缩放", Range(0.5, 32)) = 7.0
        _NoiseSpeed ("噪波速度", Range(0, 4)) = 0.35
        _NoiseStrength ("噪波扰动强度", Range(0, 2)) = 0.5

        [Header(Edge)]
        _EdgeColor ("边缘高光颜色", Color) = (0.88, 0.97, 1, 1)
        _EdgeIntensity ("边缘高光强度", Range(0, 4)) = 1.1
        _EdgeWidth ("边缘高光宽度(像素)", Range(0.5, 8)) = 2.2
        _EdgePower ("边缘高光锐度", Range(0.2, 4)) = 1.3
        _LightDir ("高光方向(平面)", Vector) = (-0.55, 0.83, 0, 0)

        [Header(Dispersion)]
        _Dispersion ("色散强度", Range(0, 1)) = 0.08
        _DispersionWidth ("色散间距", Range(0, 4)) = 0.7

        [Header(Pulse)]
        _PulseSpeed ("呼吸速度", Range(0, 8)) = 1.8
        _PulseAmount ("呼吸幅度", Range(0, 0.5)) = 0.05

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
            fixed4 _BaseTint;
            fixed4 _SheenColor;
            fixed4 _EdgeColor;
            float _Blend;
            float _Brightness;
            float _PatternKeep;
            float _BaseTintAmount;
            float _SheenIntensity;
            float _SheenSoftness;
            float _FlowSpeed;
            float _FlowScale;
            float _FlowAngle;
            float _NoiseScale;
            float _NoiseSpeed;
            float _NoiseStrength;
            float _EdgeIntensity;
            float _EdgeWidth;
            float _EdgePower;
            float4 _LightDir;
            float _Dispersion;
            float _DispersionWidth;
            float _PulseSpeed;
            float _PulseAmount;

            // 便宜的 2D 值噪波：两层叠加即可打散流光，避免机械条纹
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

                // 流动坐标：以精灵中心为原点旋转，让高光斜着扫过鱼身
                float ang = radians(_FlowAngle);
                float sa = sin(ang);
                float ca = cos(ang);
                float2 p = uv - 0.5;
                float2 rp = float2(p.x * ca - p.y * sa, p.x * sa + p.y * ca);

                // 噪波：同时扰动色带位置与高光强度
                float2 nUV = uv * _NoiseScale + float2(_Time.y * _NoiseSpeed, -_Time.y * _NoiseSpeed * 0.63);
                float noise = ValueNoise(nUV) * 0.65 + ValueNoise(nUV * 1.9 + 17.3) * 0.35;

                float phase = rp.x * _FlowScale + rp.y * _FlowScale * 0.18
                            + (noise - 0.5) * _NoiseStrength
                            + _Time.y * _FlowSpeed;

                // 流光宽度：softness 越大，亮带越宽
                float bandExp = lerp(10.0, 1.2, saturate(_SheenSoftness));
                float disp = _Dispersion * _DispersionWidth * 0.15;
                float3 sheen;
                sheen.r = pow(saturate(1.0 - abs(frac(phase - disp) * 2.0 - 1.0)), bandExp);
                sheen.g = pow(saturate(1.0 - abs(frac(phase) * 2.0 - 1.0)), bandExp);
                sheen.b = pow(saturate(1.0 - abs(frac(phase + disp) * 2.0 - 1.0)), bandExp);

                // 边缘：取四邻域 alpha 的最小值，越小说明越贴近轮廓
                float2 texel = _MainTex_TexelSize.xy * _EdgeWidth;
                float aL = tex2D(_MainTex, uv - float2(texel.x, 0.0)).a;
                float aR = tex2D(_MainTex, uv + float2(texel.x, 0.0)).a;
                float aD = tex2D(_MainTex, uv - float2(0.0, texel.y)).a;
                float aU = tex2D(_MainTex, uv + float2(0.0, texel.y)).a;

                float rim = saturate(1.0 - min(min(aL, aR), min(aD, aU)));
                rim = pow(rim, _EdgePower);

                // 邻域 alpha 梯度给出轮廓朝向，让高光偏向 _LightDir 一侧
                float2 grad = float2(aR - aL, aU - aD);
                float2 gradDir = grad / max(length(grad), 1e-4);
                float2 lightDir = normalize(_LightDir.xy + float2(1e-4, 1e-4));
                float dirMask = saturate(dot(gradDir, lightDir) * 0.5 + 0.5);
                rim *= lerp(0.45, 1.0, dirMask);

                // 花纹保留：暗部少叠流光，别把原画花纹糊掉
                float patternMask = lerp(1.0, saturate(luma * 1.5 + 0.12), saturate(_PatternKeep));
                float pulse = 1.0 + _PulseAmount * sin(_Time.y * _PulseSpeed);

                float3 sheenCol = _SheenColor.rgb * sheen * _SheenIntensity
                                * patternMask * (0.65 + 0.35 * noise) * pulse;
                float3 edgeCol = _EdgeColor.rgb * rim * _EdgeIntensity * pulse;

                float3 art = tex.rgb;
                float3 baseCol = lerp(art, _BaseTint.rgb * (0.35 + 0.65 * luma), saturate(_BaseTintAmount));
                float3 effectCol = baseCol * _Brightness + sheenCol + edgeCol;

                float3 col = lerp(art, effectCol, saturate(_Blend)) * tint.rgb;
                float a = tex.a * tint.a;
                return fixed4(col * a, a);
            }
            ENDCG
        }
    }

    Fallback "Sprites/Default"
}
