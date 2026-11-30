Shader "MirrorX/PBR Depth Occluded Garment"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (0.92,0.92,0.92,1)
        [Normal] _BumpMap ("Cloth normal", 2D) = "bump" {}
        _BumpScale ("Normal strength", Range(0,1)) = 0.35
        _Glossiness ("Smoothness", Range(0,1)) = 0.28
        _RoughnessMap ("Roughness (linear red channel)", 2D) = "white" {}
        _UseRoughnessMap ("Use roughness map", Float) = 0
        _WeaveStrength ("Weave normal strength", Range(0,0.15)) = 0.035
        _WeaveRepeat ("Weave repeats per UV", Float) = 160
        _VirtualDepthMm ("Virtual depth (mm)", Float) = 1500
        _OcclusionBiasMm ("Occlusion bias (mm)", Float) = 55
        _OcclusionFeatherMm ("Edge feather (mm)", Float) = 35
        _MirrorXSideFade ("Side visibility", Range(0,1)) = 1
        [HideInInspector] _MirrorXEnableDepthOcclusion ("Enable sensor depth occlusion", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Cull Back
        ZWrite Off
        CGPROGRAM
        #pragma target 3.0
        // Built-in Standard BRDF, spherical-harmonic ambient and reflection probes.
        // Keep legacy transparent compositing. No new shadow caster is generated:
        // a sensor-screen-space mask is not valid in light-space shadow rendering.
        #pragma surface surf Standard alpha:fade
        #include "UnityStandardUtils.cginc"
        sampler2D _MainTex, _BumpMap, _RoughnessMap;
        sampler2D _MirrorXSensorDepth, _MirrorXSkeletonForegroundMask;
        fixed4 _Color;
        half _Glossiness, _BumpScale, _WeaveStrength, _UseRoughnessMap;
        float _WeaveRepeat, _VirtualDepthMm, _OcclusionBiasMm, _OcclusionFeatherMm;
        float _MirrorXSideFade, _MirrorXEnableDepthOcclusion;
        float _MirrorXHasSensorDepth, _MirrorXHasSkeletonForegroundMask;
        float4 _MirrorXDepthScreenRect;
        struct Input { float2 uv_MainTex; float4 screenPos; };

        void surf(Input input, inout SurfaceOutputStandard output)
        {
            fixed4 albedo = tex2D(_MainTex, input.uv_MainTex) * _Color;
            float2 weaveUV = input.uv_MainTex * _WeaveRepeat;
            // Fade high frequencies before Nyquist; avoids crawling/moiré at distance.
            float footprint = max(fwidth(weaveUV.x), fwidth(weaveUV.y));
            float weaveVisibility = 1.0 - smoothstep(0.15, 0.45, footprint);
            half3 n = UnpackScaleNormal(tex2D(_BumpMap, input.uv_MainTex), _BumpScale);
            n.xy += sin(weaveUV * 6.2831853) * _WeaveStrength * weaveVisibility;
            output.Normal = normalize(n);
            output.Albedo = albedo.rgb;
            output.Metallic = 0;
            output.Smoothness = saturate(lerp(_Glossiness,
                1.0 - tex2D(_RoughnessMap, input.uv_MainTex).r, _UseRoughnessMap));
            output.Occlusion = 1;
            output.Emission = 0; // Cloth does not glow; use scene lighting, not emission.

            float2 uv = input.screenPos.xy / max(input.screenPos.w, 0.00001);
            uv = (uv - _MirrorXDepthScreenRect.xy) / max(_MirrorXDepthScreenRect.zw, float2(0.0001,0.0001));
            uv.y = 1.0 - uv.y;
            float inBounds = step(0.0,uv.x)*step(uv.x,1.0)*step(0.0,uv.y)*step(uv.y,1.0);
            float visibility = 1;
            // Preserve the current approximate chest-depth contract. This is NOT
            // calibrated per-pixel geometry depth; material upgrade does not fix it.
            if (_MirrorXHasSensorDepth > 0.5 && _MirrorXEnableDepthOcclusion > 0.5)
            {
                float depth = tex2D(_MirrorXSensorDepth, uv).r * 65535.0;
                visibility *= 1.0 - inBounds * step(1.0, depth) * smoothstep(0.0,
                    max(1.0,_OcclusionFeatherMm), _VirtualDepthMm - _OcclusionBiasMm - depth);
            }
            if (_MirrorXHasSkeletonForegroundMask > 0.5)
                visibility *= 1.0 - tex2D(_MirrorXSkeletonForegroundMask,uv).r * inBounds;
            output.Alpha = albedo.a * visibility * _MirrorXSideFade;
        }
        ENDCG
    }
    Fallback Off
}
