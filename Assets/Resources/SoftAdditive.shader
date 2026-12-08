// 鱼群附加特效（光点/拖尾/涟漪）的通用加法材质。
// 顶点色控制颜色和淡出，贴图提供柔和的点/环形状；没有硬边。
Shader "Custom/SoftAdditive"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Tint ("Tint", Color) = (1, 1, 1, 1)
        _Intensity ("Intensity", Range(0, 4)) = 1
        // 透明桌面窗口里只少量增加 alpha，避免整块矩形变不透明
        _AlphaStrength ("Alpha Strength", Range(0, 1)) = 0.5
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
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
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            sampler2D _MainTex;
            fixed4 _Tint;
            float _Intensity;
            float _AlphaStrength;

            v2f vert (appdata_t v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 c = tex2D(_MainTex, i.uv) * i.color * _Tint;
                float a = saturate(c.a * _AlphaStrength);
                // 预乘 alpha 的加法：透明区域不会留下硬边或白块
                return fixed4(c.rgb * c.a * _Intensity, a);
            }
            ENDCG
        }
    }

    Fallback Off
}
