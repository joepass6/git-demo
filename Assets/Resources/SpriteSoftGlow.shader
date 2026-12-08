// 柔和外发光：用径向双层衰减做「近处亮、远处慢慢散开」的光晕。
// 不采样贴图，因此不会因为图集(Atlas) UV 变化而偏移；也不会产生硬边描边。
// 混合方式为加法(One One)，只叠加颜色；alpha 只按光晕强度少量增加，
// 避免在桌面透明窗口里把整块矩形变成不透明。
Shader "Custom/SpriteSoftGlow"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _GlowColor ("Glow Color", Color) = (0.45, 0.95, 0.88, 1)
        _Intensity ("Glow Intensity", Range(0, 4)) = 0.9
        _Falloff ("Core Falloff", Range(1, 10)) = 2.4
        _HaloStrength ("Halo Strength", Range(0, 2)) = 0.55
        _HaloFalloff ("Halo Falloff", Range(0.5, 6)) = 1.0
        _PulseSpeed ("Pulse Speed", Range(0, 8)) = 1.2
        _PulseAmount ("Pulse Amount", Range(0, 0.5)) = 0.06
        _Opacity ("Opacity", Range(0, 2)) = 1
        // 桌面透明窗口用预乘 alpha：这里只给光晕区域增加少量 alpha，避免整块矩形变不透明
        _AlphaStrength ("Alpha Strength", Range(0, 1)) = 0.5
        [HideInInspector] _Phase ("Phase", Float) = 0
        // 单位面片的半宽高：C# 侧固定写入 (0, 0, 0.5, 0.5)
        [HideInInspector] _GlowBounds ("Glow Bounds", Vector) = (0, 0, 0.5, 0.5)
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
        Blend One One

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
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 localPos : TEXCOORD0;
            };

            fixed4 _GlowColor;
            float _Intensity;
            float _Falloff;
            float _HaloStrength;
            float _HaloFalloff;
            float _PulseSpeed;
            float _PulseAmount;
            float _Opacity;
            float _AlphaStrength;
            float _Phase;
            float4 _GlowBounds;

            v2f vert (appdata_t v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.localPos = v.vertex.xy;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                // 用网格局部坐标归一化到 -1..1，得到与精灵长宽一致的椭圆形衰减
                float2 halfSize = max(_GlowBounds.zw, float2(0.0001, 0.0001));
                float2 p = (i.localPos - _GlowBounds.xy) / halfSize;
                float d = saturate(length(p));

                // 近处核心 + 远处大范围光晕，两层叠加形成扩散感
                float core = pow(saturate(1.0 - d), _Falloff);
                float halo = pow(saturate(1.0 - d), max(_HaloFalloff, 0.01));

                // 极轻微的呼吸，避免死板；相位按物体错开
                float pulse = 1.0 + _PulseAmount * sin(_Time.y * _PulseSpeed + _Phase);

                float g = (core + _HaloStrength * halo) * _Opacity * pulse;
                float rgbG = g * _Intensity;
                float a = saturate(g * _AlphaStrength);
                return fixed4(_GlowColor.rgb * rgbG, a);
            }
            ENDCG
        }
    }

    Fallback Off
}
