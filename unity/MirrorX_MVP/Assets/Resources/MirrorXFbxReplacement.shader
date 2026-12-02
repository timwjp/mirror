Shader "Hidden/MirrorX/FBX Replacement"
{
    Properties
    {
        _MainTex ("Camera RGB", 2D) = "black" {}
        _BodyAndBackground ("Body proxy and clean background", 2D) = "black" {}
        _OldGarmentMask ("Visible original garment", 2D) = "black" {}
        _GarmentRender ("Skinned garment color", 2D) = "black" {}
        _GarmentCoverage ("Skinned garment coverage", 2D) = "black" {}
        _ProtectedMask ("Foreground and protected pixels", 2D) = "black" {}
    }

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            sampler2D _BodyAndBackground;
            sampler2D _OldGarmentMask;
            sampler2D _GarmentRender;
            sampler2D _GarmentCoverage;
            sampler2D _ProtectedMask;

            fixed4 frag(v2f_img i) : SV_Target
            {
                fixed4 camera = tex2D(_MainTex, i.uv);
                if (tex2D(_ProtectedMask, i.uv).r >= 0.5)
                    return camera;

                fixed3 garment = tex2D(_GarmentRender, i.uv).rgb;
                fixed coverage = tex2D(_GarmentCoverage, i.uv).r;
                bool wasClothing = tex2D(_OldGarmentMask, i.uv).r >= 0.5;
                // Fully replace the visible old garment, even beyond the new hem and cuffs.
                if (wasClothing)
                    camera = tex2D(_BodyAndBackground, i.uv);
                return lerp(camera, fixed4(garment, 1), coverage);
            }
            ENDCG
        }
    }
}
