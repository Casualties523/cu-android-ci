// CuTMP v2 —— 普通抗锯齿 alpha 字形用的 TMP shader
//
// 为什么不用 SDF：本游戏 unifont / NotoAscii 的图集都是普通 glyph alpha
// （FontAsset.m_AtlasRenderMode = 4134，非 SDF）。用 SDF 距离场公式
// (alpha-0.5)*GradientScale*2 去算，会把普通字形的抗锯齿边放大成实心块
// —— 这就是 r45 之后中文变白块 / 白条的直接原因。
//
// 这里的做法回到 AssetRipper dummy 的采样语义：直接拿图集 alpha，
// 只补上 dummy 缺的三样——顶点色调制、_ClipRect 裁剪、stencil 遮罩。
// 不依赖 UnityUI.cginc，裁剪自己算，避免 include 链缺文件。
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
        _TextureWidth ("Texture Width", Float) = 1024
        _TextureHeight ("Texture Height", Float) = 1024
        _GradientScale ("Gradient Scale", Float) = 10
        _ScaleX ("Scale X", Float) = 1
        _ScaleY ("Scale Y", Float) = 1
        _PerspectiveFilter ("Perspective Correction", Range(0,1)) = 0.875
        _Sharpness ("Sharpness", Range(-1,1)) = 0
        _VertexOffsetX ("Vertex OffsetX", Float) = 0
        _VertexOffsetY ("Vertex OffsetY", Float) = 0
        _MaskCoord ("Mask Coordinates", Vector) = (0,0,32767,32767)
        _ClipRect ("Clip Rect", Vector) = (-32767,-32767,32767,32767)
        _MaskSoftnessX ("Mask SoftnessX", Float) = 0
        _MaskSoftnessY ("Mask SoftnessY", Float) = 0
        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _CullMode ("Cull Mode", Float) = 0
        _ColorMask ("Color Mask", Float) = 15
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
        Blend SrcAlpha OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "CuTMP_Alpha"

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 2.0
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            float4 _ClipRect;
            float _MaskSoftnessX;
            float _MaskSoftnessY;

            struct appdata_t
            {
                float4 vertex   : POSITION;
                float4 color    : COLOR;
                float2 texcoord : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 vertex   : SV_POSITION;
                fixed4 color    : COLOR;
                float2 texcoord : TEXCOORD0;
                float4 mask     : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata_t v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                o.vertex = UnityObjectToClipPos(v.vertex);
                o.color = v.color;
                o.texcoord = TRANSFORM_TEX(v.texcoord, _MainTex);
                // 裁剪用对象空间坐标，与 RectMask2D 写进 _ClipRect 的坐标系一致
                o.mask = float4(v.vertex.xy, max(_MaskSoftnessX, 0.0), max(_MaskSoftnessY, 0.0));
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                // 字形 alpha 直接取图集通道，不做距离场换算
                fixed glyphA = tex2D(_MainTex, i.texcoord).a;

                fixed4 col = i.color;
                col.a *= glyphA;

                // RectMask2D / Mask 裁剪（_ClipRect 为 (minX,minY,maxX,maxY)）
                float2 pos = i.mask.xy;
                float2 soft = max(i.mask.zw, float2(0.0001, 0.0001));
                float2 lo = smoothstep(_ClipRect.xy - soft, _ClipRect.xy + soft, pos);
                float2 hi = 1.0 - smoothstep(_ClipRect.zw - soft, _ClipRect.zw + soft, pos);
                col.a *= lo.x * lo.y * hi.x * hi.y;

                return col;
            }
            ENDCG
        }
    }

    Fallback "TextMeshPro/Mobile/Distance Field"
}
