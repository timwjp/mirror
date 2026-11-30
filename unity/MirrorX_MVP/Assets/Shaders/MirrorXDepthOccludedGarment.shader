Shader "MirrorX/Depth Occluded Garment"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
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
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                float4 screenPos : TEXCOORD2;
            };

            sampler2D _MainTex;
            sampler2D _MirrorXSensorDepth;
            sampler2D _MirrorXSkeletonForegroundMask;
            float4 _MainTex_ST;
            fixed4 _Color;
            float _VirtualDepthMm;
            float _OcclusionBiasMm;
            float _OcclusionFeatherMm;
            float _MirrorXSideFade;
            float _MirrorXEnableDepthOcclusion;
            float _MirrorXHasSensorDepth;
            float _MirrorXHasSkeletonForegroundMask;
            float4 _MirrorXDepthScreenRect;

            v2f vert(appdata input)
            {
                v2f output;
                output.vertex = UnityObjectToClipPos(input.vertex);
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                output.worldNormal = UnityObjectToWorldNormal(input.normal);
                output.screenPos = ComputeScreenPos(output.vertex);
                return output;
            }

            fixed4 frag(v2f input) : SV_Target
            {
                fixed4 color = tex2D(_MainTex, input.uv) * _Color;
                float3 normal = normalize(input.worldNormal);
                float3 lightDirection = normalize(_WorldSpaceLightPos0.xyz);
                float lighting = saturate(dot(normal, lightDirection)) * 0.72 + 0.28;
                color.rgb *= _LightColor0.rgb * lighting;

                float occlusionVisibility = 1.0;
                if (_MirrorXHasSensorDepth > 0.5 && _MirrorXEnableDepthOcclusion > 0.5)
                {
                    float2 screenUv = input.screenPos.xy / input.screenPos.w;
                    screenUv = (screenUv - _MirrorXDepthScreenRect.xy) /
                        max(_MirrorXDepthScreenRect.zw, float2(0.0001, 0.0001));
                    screenUv.y = 1.0 - screenUv.y;
                    float inBounds = step(0.0, screenUv.x) * step(screenUv.x, 1.0) *
                        step(0.0, screenUv.y) * step(screenUv.y, 1.0);
                    float sensorDepthMm = tex2D(_MirrorXSensorDepth, screenUv).r * 65535.0;
                    float validDepth = inBounds * step(1.0, sensorDepthMm);
                    float frontDelta = _VirtualDepthMm - _OcclusionBiasMm - sensorDepthMm;
                    occlusionVisibility = 1.0 - validDepth * smoothstep(
                        0.0, max(1.0, _OcclusionFeatherMm), frontDelta);
                }

                // The depth frame gives accurate full-body occlusion. This
                // second, skeleton-derived layer gives wrists and hands
                // priority when their fast motion leaves holes in depth.
                if (_MirrorXHasSkeletonForegroundMask > 0.5)
                {
                    float2 maskUv = input.screenPos.xy / input.screenPos.w;
                    maskUv = (maskUv - _MirrorXDepthScreenRect.xy) /
                        max(_MirrorXDepthScreenRect.zw, float2(0.0001, 0.0001));
                    maskUv.y = 1.0 - maskUv.y;
                    float maskInBounds = step(0.0, maskUv.x) * step(maskUv.x, 1.0) *
                        step(0.0, maskUv.y) * step(maskUv.y, 1.0);
                    float armForeground = tex2D(_MirrorXSkeletonForegroundMask, maskUv).r;
                    occlusionVisibility *= 1.0 - armForeground * maskInBounds;
                }

                color.a *= occlusionVisibility * _MirrorXSideFade;
                return color;
            }
            ENDCG
        }
    }
}
