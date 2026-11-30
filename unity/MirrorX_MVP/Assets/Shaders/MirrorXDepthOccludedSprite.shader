Shader "MirrorX/Depth Occluded Sprite"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _VirtualDepthMm ("Virtual depth (mm)", Float) = 1500
        _OcclusionBiasMm ("Occlusion bias (mm)", Float) = 55
        _OcclusionFeatherMm ("Edge feather (mm)", Float) = 35
        _MirrorXExposure ("Adaptive exposure", Range(0.5, 1.5)) = 1
        _MirrorXLightTint ("Adaptive light tint", Color) = (1,1,1,1)
        [MaterialToggle] PixelSnap ("Pixel snap", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue"="Transparent"
            "IgnoreProjector"="True"
            "RenderType"="Transparent"
            "PreviewType"="Plane"
            "CanUseSpriteAtlas"="True"
        }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ PIXELSNAP_ON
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
                float4 screenPos : TEXCOORD1;
            };

            sampler2D _MainTex;
            sampler2D _MirrorXSensorDepth;
            sampler2D _MirrorXSkeletonForegroundMask;
            fixed4 _Color;
            float _MirrorXHasSensorDepth;
            float _MirrorXHasSkeletonForegroundMask;
            float4 _MirrorXDepthScreenRect;
            float _VirtualDepthMm;
            float _OcclusionBiasMm;
            float _OcclusionFeatherMm;
            float _MirrorXExposure;
            fixed4 _MirrorXLightTint;

            v2f vert(appdata_t input)
            {
                v2f output;
                output.vertex = UnityObjectToClipPos(input.vertex);
                output.texcoord = input.texcoord;
                output.color = input.color * _Color;
                output.screenPos = ComputeScreenPos(output.vertex);
                #ifdef PIXELSNAP_ON
                output.vertex = UnityPixelSnap(output.vertex);
                #endif
                return output;
            }

            fixed4 frag(v2f input) : SV_Target
            {
                fixed4 color = tex2D(_MainTex, input.texcoord) * input.color;
                color.rgb *= _MirrorXLightTint.rgb * _MirrorXExposure;
                color.rgb *= color.a;

                if (_MirrorXHasSensorDepth > 0.5)
                {
                    float2 screenUv = input.screenPos.xy / input.screenPos.w;
                    screenUv = (screenUv - _MirrorXDepthScreenRect.xy) /
                        max(_MirrorXDepthScreenRect.zw, float2(0.0001, 0.0001));
                    // K4A rows arrive top-to-bottom while Unity screen UV is
                    // bottom-to-top for the current camera background setup.
                    screenUv.y = 1.0 - screenUv.y;
                    float inBounds = step(0.0, screenUv.x) * step(screenUv.x, 1.0) *
                                     step(0.0, screenUv.y) * step(screenUv.y, 1.0);
                    float sensorDepthMm = tex2D(_MirrorXSensorDepth, screenUv).r * 65535.0;
                    float valid = inBounds * step(1.0, sensorDepthMm);
                    float frontDelta = _VirtualDepthMm - _OcclusionBiasMm - sensorDepthMm;
                    float visibility = 1.0 - valid * smoothstep(
                        0.0, max(1.0, _OcclusionFeatherMm), frontDelta);
                    color *= visibility;
                }
                if (_MirrorXHasSkeletonForegroundMask > 0.5)
                {
                    float2 maskUv = input.screenPos.xy / input.screenPos.w;
                    maskUv = (maskUv - _MirrorXDepthScreenRect.xy) /
                        max(_MirrorXDepthScreenRect.zw, float2(0.0001, 0.0001));
                    maskUv.y = 1.0 - maskUv.y;
                    float inMaskBounds = step(0.0, maskUv.x) * step(maskUv.x, 1.0) *
                                         step(0.0, maskUv.y) * step(maskUv.y, 1.0);
                    float foreground = tex2D(_MirrorXSkeletonForegroundMask, maskUv).r * inMaskBounds;
                    color *= 1.0 - foreground;
                }
                return color;
            }
            ENDCG
        }
    }
}
