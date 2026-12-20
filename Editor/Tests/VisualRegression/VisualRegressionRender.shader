Shader "Hidden/MeshiaKaiVisualRegression"
{
    Properties
    {
        _Mode ("Render Mode (0=UvChecker, 1=WorldNormal, 2=SolidMask)", Float) = 0
        _MaskColor ("Mask Color", Color) = (1, 0, 1, 1)
        _CheckerScale ("Checker Scale", Float) = 8
        _Cull ("Cull Mode", Float) = 2
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Cull [_Cull]
        ZWrite On
        ZTest LEqual
        Lighting Off
        Fog { Mode Off }

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float _Mode;
            fixed4 _MaskColor;
            float _CheckerScale;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 worldNormal : TEXCOORD0;
                float2 uv : TEXCOORD1;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                if (_Mode > 1.5)
                {
                    return _MaskColor;
                }

                if (_Mode > 0.5)
                {
                    float3 n = normalize(i.worldNormal);
                    return fixed4(n * 0.5 + 0.5, 1.0);
                }

                float2 scaled = i.uv * _CheckerScale;
                float2 cell = floor(scaled);
                float checker = fmod(abs(cell.x + cell.y), 2.0);
                float2 fracUv = frac(i.uv);
                float2 tile = floor(i.uv);
                float tileShift = fmod(abs(tile.x * 3.0 + tile.y * 5.0), 4.0) * 0.12;
                float3 baseColor = float3(
                    frac(fracUv.x + tileShift),
                    frac(fracUv.y + tileShift * 0.5),
                    frac(1.0 - 0.5 * (fracUv.x + fracUv.y) + tileShift)
                );
                float3 lightTile = lerp(baseColor, float3(1.0, 1.0, 1.0), 0.35);
                float3 darkTile = baseColor * 0.45;
                float3 color = lerp(darkTile, lightTile, step(0.5, checker));

                // Highlight fine UV grid lines to make UV drift sharply visible.
                float2 gridDist = min(frac(scaled), 1.0 - frac(scaled));
                float lineMask = step(min(gridDist.x, gridDist.y), 0.06);
                color = lerp(color, float3(0.08, 0.08, 0.10), lineMask * 0.65);

                return fixed4(color, 1.0);
            }
            ENDCG
        }
    }
    Fallback "Unlit/Color"
}
