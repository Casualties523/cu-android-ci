// CuTMP v3 —— 距离场(0.5=边缘)与普通 alpha 图集通用的一版
//
// 历史：v2 直接把图集 alpha 当覆盖率用（因为当时反导出的 unifont 图集是近空白，
// 只能靠运行时现烤，字形是普通 alpha）。r153 起我们改成自己烘焙真 SDF 图集：
// 边缘值 0.5、向内外各铺 9 像素渐变。v2 那种"直接当覆盖率"的取法会把这道
// 18 像素宽的渐变原样画出来 —— 屏幕上的表现就是**每个字外面一圈糊、笔画发虚**，
// 也就是 r154/r155 用户说的"不清晰 / 还是模糊"。反过来把 mipmap 关掉，就会变成
// 边采到渐变里的随机值、笔画断成点阵。两个症状同一个根：没做距离场阈值化。
//
// v3 的做法：按屏幕空间导数做阈值化（derivative-based AA），对两种图集都成立——
//   * 真 SDF（边缘 0.5、渐变宽）：得到干净的 1 像素抗锯齿边，与缩放无关；
//   * 普通 alpha 图集（内部 1、边缘 1 像素渐变）：ddx≈1，公式退化成原样取 alpha。
// 顶点色调制、_ClipRect 裁剪、stencil 遮罩不变，仍不依赖 UnityUI.cginc。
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
            Name "CuTMP_Alpha3"

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0   // ddx/ddy：距离场阈值化要用屏幕导数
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
                // 图集 0.5 = 字形边缘。用屏幕空间导数把距离场换算成"这一像素的覆盖率"，
                // 得到恒定的 1px 抗锯齿边，不随字号/远近变化变糊或断笔画。
                float d = tex2D(_MainTex, i.texcoord).a;
                float gx = ddx(d);
                float gy = ddy(d);
                float grad = max(sqrt(gx * gx + gy * gy), 1.0e-4);
                float alphaMask = saturate((d - 0.5) / grad + 0.5);

                fixed4 col = i.color;
                col.a *= alphaMask;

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
