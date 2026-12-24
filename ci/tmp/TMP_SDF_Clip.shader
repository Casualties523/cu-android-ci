// CuTMP —— 真正的 TextMeshPro SDF shader（替换 AssetRipper 的 DummyShaderTextExporter 空壳）
// 关键能力：SDF 抗锯齿 + _ClipRect（RectMask2D/Mask 裁剪）+ _Stencil（硬遮罩）
// 没有这个文件时，TMP 文字会穿出面板边框，且中文边缘发糊。
Shader "TextMeshPro/Distance Field"
{
    Properties
    {
        _MainTex ("Font Atlas", 2D) = "white" {}
        _FaceTex ("Face Texture", 2D) = "white" {}
        [HDR] _FaceColor ("Face Color", Color) = (1,1,1,1)
        _FaceDilate ("Face Dilate", Range(-1,1)) = 0
        [HDR] _OutlineColor ("Outline Color", Color) = (0,0,0,1)
        _OutlineTex ("Outline Texture", 2D) = "white" {}
        _OutlineWidth ("Outline Thickness", Range(0,1)) = 0
        _OutlineSoftness ("Outline Softness", Range(0,1)) = 0
        [HDR] _UnderlayColor ("Border Color", Color) = (0,0,0,0.5)
        _UnderlayOffsetX ("Border OffsetX", Range(-1,1)) = 0
        _UnderlayOffsetY ("Border OffsetY", Range(-1,1)) = 0
        _UnderlayDilate ("Border Dilate", Range(-1,1)) = 0
        _UnderlaySoftness ("Border Softness", Range(0,1)) = 0
        _WeightNormal ("Weight Normal", Float) = 0
        _WeightBold ("Weight Bold", Float) = 0.5
        _ShaderFlags ("Flags", Float) = 0
        _ScaleRatioA ("Scale RatioA", Float) = 1
        _ScaleRatioB ("Scale RatioB", Float) = 1
        _ScaleRatioC ("Scale RatioC", Float) = 1
        _TextureWidth ("Texture Width", Float) = 512
        _TextureHeight ("Texture Height", Float) = 512
        _GradientScale ("Gradient Scale", Float) = 5
        _ScaleX ("Scale X", Float) = 1
        _ScaleY ("Scale Y", Float) = 1
        _PerspectiveFilter ("Perspective Correction", Range(0, 1)) = 0.875
        _Sharpness ("Sharpness", Range(-1,1)) = 0
        _VertexOffsetX ("Vertex OffsetX", Float) = 0
        _VertexOffsetY ("Vertex OffsetY", Float) = 0
        _MaskCoord ("Mask Coordinates", Vector) = (0,0,32767,32767)
        _ClipRect ("Clip Rect", Vector) = (-32767,-32767,32767,32767)
        _MaskSoftnessX ("Mask Softness X", Float) = 0
        _MaskSoftnessY ("Mask Softness Y", Float) = 0
        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _CullMode ("Cull Mode", Float) = 0
        _ColorMask ("Color Mask", Float) = 15
        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip ("Use Alpha Clip", Float) = 0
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

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull [_CullMode]
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend One OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "CuTMP_SDF"
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 2.0
            #pragma multi_compile __ UNITY_UI_CLIP_RECT
            #pragma multi_compile __ UNITY_UI_ALPHACLIP

            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            struct appdata_t
            {
                float4 vertex   : POSITION;
                float4 color    : COLOR;
                float2 texcoord : TEXCOORD0;
            };

            struct v2f
            {
                float4 vertex   : SV_POSITION;
                fixed4 color    : COLOR;
                float2 texcoord : TEXCOORD0;
                float4 worldPos : TEXCOORD1;
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _FaceColor;
            fixed4 _OutlineColor;
            fixed4 _UnderlayColor;
            float _FaceDilate;
            float _OutlineWidth;
            float _OutlineSoftness;
            float _UnderlayOffsetX;
            float _UnderlayOffsetY;
            float _UnderlayDilate;
            float _UnderlaySoftness;
            float _Sharpness;
            float _GradientScale;
            float _TextureWidth;
            float _TextureHeight;
            float4 _ClipRect;
            float _MaskSoftnessX;
            float _MaskSoftnessY;

            v2f vert (appdata_t v)
            {
                v2f o;
                o.worldPos = mul(unity_ObjectToWorld, v.vertex);
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.texcoord = TRANSFORM_TEX(v.texcoord, _MainTex);
                // TMP 的顶点色已经乘过 faceColor，这里不再乘，避免二次衰减
                o.color = v.color;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float d = tex2D(_MainTex, i.texcoord).a;

                // SDF：0.5 是笔画边界；_GradientScale 控制边缘软硬
                // TMP 原始是 sigmoid，这里用线性 + 缩放近似，小字锐度足够且不会过曝
                float sd = d - 0.5 + _FaceDilate * 0.5 + _Sharpness * 0.5;
                float faceA = saturate(sd * _GradientScale * 2.0 + 0.5);

                fixed4 col = i.color;
                col.a *= faceA;

                // 描边（向外扩 _OutlineWidth）
                if (_OutlineWidth > 0.001)
                {
                    float ow = _OutlineWidth * _GradientScale * 0.25;
                    float oa = saturate((sd + ow) * _GradientScale * 2.0 + 0.5);
                    if (oa > faceA)
                    {
                        fixed4 oc = _OutlineColor;
                        oc.a *= oa * i.color.a;
                        col = lerp(oc, col, saturate(faceA / max(oa, 1e-5)));
                    }
                }

                // 预乘 alpha（与 Blend One OneMinusSrcAlpha 配套）
                col.rgb *= col.a;

                #ifdef UNITY_UI_CLIP_RECT
                float4 clampedRect = clamp(_ClipRect, -2e10, 2e10);
                float2 maskUV = (i.worldPos.xy - clampedRect.xy) / (clampedRect.zw - clampedRect.xy);
                // 软边：MaskSoftness 为 0 时就是硬裁剪，>0 时边缘按像素内缩
                float2 soft = float2(_MaskSoftnessX, _MaskSoftnessY);
                float2 lo = saturate((maskUV - soft) / max(1e-5, 1.0 - soft * 2.0));
                float2 hi = saturate((1.0 - maskUV - soft) / max(1e-5, 1.0 - soft * 2.0));
                col.a *= lo.x * lo.y * hi.x * hi.y;
                #endif

                #ifdef UNITY_UI_ALPHACLIP
                clip(col.a - 0.001);
                #endif

                return col;
            }
            ENDCG
        }
    }

    Fallback "UI/Default"
}
