#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
fix_render.py — 在 Unity 打开工程之前修复 AssetRipper 反导出残留的渲染问题。

处理四件事：
 1) TMP 字体资产 m_AtlasTextures 引用丢失（unifont 指向不存在的 guid）→ 按纹理名前缀重建列表
 2) 字体图集纹理 isReadable=0 / 压缩 → 动态字体会在运行时抛 MissingReference，改成可读+不压缩
 3) 全部 DummyShaderTextExporter 占位 shader 换成可用实现（TMP SDF 文字 / 精灵 / Blit / 灯光 / 报错色）
 4) Shader Graph 材质把首个已绑定贴图接到 _GraphTex，让精灵 shader 至少能出图
 5) 关掉 Renderer2D 上的 4 个自定义全屏 RendererFeature（它们的 shader 是空壳，会把整屏刷黑）

用法: python fix_render.py <ExportedProject 路径>
"""
import os
import re
import sys
import glob

try:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
except Exception:
    pass

ROOT = sys.argv[1] if len(sys.argv) > 1 else "ExportedProject"
ROOT = os.path.abspath(ROOT)

LOG = []


def log(msg):
    LOG.append(msg)
    print("[fix_render] " + msg)


def read(p):
    with open(p, "r", encoding="utf-8", errors="ignore") as f:
        return f.read()


def write(p, s):
    os.makedirs(os.path.dirname(p), exist_ok=True)
    with open(p, "w", encoding="utf-8", newline="\n") as f:
        f.write(s)


# --------------------------------------------------------------------------
# shader 模板
# --------------------------------------------------------------------------
SH_SPRITE_POST = r'''Shader "%(NAME)s"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _BaseMap ("Base Map", 2D) = "white" {}
        _GraphTex ("Graph Texture", 2D) = "white" {}
        _HasGraphTex ("Has Graph Texture", Float) = 0
        _Color ("Tint", Color) = (1,1,1,1)
        _RendererColor ("Renderer Color", Color) = (1,1,1,1)
        _Flip ("Flip", Vector) = (1,1,1,1)
        _BaseColor ("Base Color", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" "CanUseSpriteAtlas"="True" }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct appdata_t
            {
                float4 vertex : POSITION;
                float4 color  : COLOR;
                float2 uv     : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos   : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv    : TEXCOORD0;
                float4 scr   : TEXCOORD1;
            };

            sampler2D _MainTex;
            sampler2D _GraphTex;
            float _HasGraphTex;
            fixed4 _Color;
            fixed4 _RendererColor;

            // ---- 游戏内滤镜参数（CuFilter.cs 用 Shader.SetGlobalFloat 推过来）----
            // _CuReady 是"已初始化"标记：CuFilter 没编进包里时这里保持 0，frag 原样输出，
            // 不会因为 uniform 默认值 0 把整屏拉黑。
            float _CuBright;
            float _CuVig;
            float _CuGrain;
            float _CuContrast;
            float _CuSat;
            float _CuWarm;
            float _CuReady;

            v2f vert (appdata_t v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.scr = ComputeScreenPos(o.pos);
                o.color = v.color * _Color * _RendererColor;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 c = tex2D(_MainTex, i.uv);
                // 同 SH_SPRITE：Shader Graph 材质的真贴图在 _GraphTex 上，_MainTex 是空的。
                // 地形/背景这一层若拿空贴图，采样结果就是纯白 —— 直接表现为洞窟缺口全白。
                if (_HasGraphTex > 0.5) c = tex2D(_GraphTex, i.uv);
                c *= i.color;
                // ---- 观感补偿：原版靠 URP 后处理（Volume 的颗粒/暗角/色差）出氛围，
                // 后处理 shader 反导出后是空壳，画面就变成"全平全亮"。这里在像素着色里
                // 按屏幕坐标补一层克制的暗角 + 细颗粒，等价于把丢失的后处理挪进精灵着色。
                // 只影响世界里的 SpriteRenderer（UI 走 Unity 内置 UI/Default，不受影响）。
                float2 suv = i.scr.xy / max(i.scr.w, 1e-5);
                float2 dv = suv - 0.5;
                // 原版这层是 URP Volume 后处理（全局压暗 + 径向暗角 + 颗粒 + 色调），
                // 反导出后只剩空壳 shader，画面就直出成"又平又亮没颗粒"。这里把它挪进精灵着色；
                // 强度不写死，由游戏内 CuFilter 面板实时调（三指 0.8s 呼出，参数存 PlayerPrefs）。
                if (_CuReady < 0.5) return c;

                float vig = saturate(1.0 - dot(dv, dv) * _CuVig);   // 中心 1，边缘 0
                float n = frac(sin(dot(floor(suv * _ScreenParams.xy), float2(12.9898, 78.233))) * 43758.5453);

                float3 rgb = c.rgb;
                rgb = (rgb - 0.5) * _CuContrast + 0.5;
                float g = dot(rgb, float3(0.299, 0.587, 0.114));
                rgb = lerp(float3(g, g, g), rgb, _CuSat);
                rgb *= _CuBright;
                rgb *= lerp(0.35, 1.0, vig);   // 边缘保底 0.35：0.05 会把四周压成纯黑，颜色全看不见
                rgb *= (1.0 + (n - 0.5) * _CuGrain);
                rgb *= float3(1.0 + _CuWarm * 0.10, 1.0, 1.0 - _CuWarm * 0.10);

                c.rgb = saturate(rgb);
                return c;
                return c;
            }
            ENDCG
        }
    }
    Fallback Off
}
'''


# 不带滤镜的纯精灵模板：角色是多个肢体 sprite 叠出来的（WoundViewLimb 有 15 个），
# 每层都乘一次亮度/暗角会叠成纯黑（r38 上机截图里角色就是黑剪影）。
# 所以压暗只给地形/背景（Sprite-Lit/Unlit-Default）承担，角色和物件保持原色。
SH_SPRITE = r'''Shader "%(NAME)s"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _BaseMap ("Base Map", 2D) = "white" {}
        _GraphTex ("Graph Texture", 2D) = "white" {}
        _HasGraphTex ("Has Graph Texture", Float) = 0
        _Color ("Tint", Color) = (1,1,1,1)
        _RendererColor ("Renderer Color", Color) = (1,1,1,1)
        _Flip ("Flip", Vector) = (1,1,1,1)
        _BaseColor ("Base Color", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" "CanUseSpriteAtlas"="True" }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct appdata_t
            {
                float4 vertex : POSITION;
                float4 color  : COLOR;
                float2 uv     : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos   : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv    : TEXCOORD0;
            };

            sampler2D _MainTex;
            sampler2D _GraphTex;
            float _HasGraphTex;
            fixed4 _Color;
            fixed4 _RendererColor;

            v2f vert (appdata_t v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color * _Color * _RendererColor;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 c = tex2D(_MainTex, i.uv);
                // Shader Graph 反导出的材质，真贴图绑在 _SampleTexture2D_xxxxxx 这类自动
                // 命名的属性上，_MainTex 是空的（{fileID: 0}）。material_fix() 会把那张图
                // 复制进 _GraphTex 并置 _HasGraphTex=1 —— 但模板此前只采样 _MainTex，
                // 空贴图返回纯白。液体整块白、墙洞挖不出洞、采集物一片花白，都出自这一处。
                if (_HasGraphTex > 0.5) c = tex2D(_GraphTex, i.uv);
                c *= i.color;
                return c;
            }
            ENDCG
        }
    }
    Fallback Off
}
'''

# 观察者（immortalsnail「蜗牛追杀」挑战里那只一直追着你的眼睛）。
# 原版 Shader Graphs/ObserverShader 在反导出时只剩 DummyShaderTextExporter 空壳，
# 之前被 pick_template 归到 blank（全透明），所以整只眼睛在世界里根本画不出来。
# 这里按 sh102_spec/Shader_Graphs_ObserverShader.glsl 的 FRAGMENT 段逐行照抄：
#   1) 按屏幕行取一次哈希当水平抖动，一只屏内所有行错开 → CRT 监视器那种水波纹
#   2) 整帧透明度 *= fract(sin(t*12.9898+t*78.233)*43758.547)*0.4+0.6 → 老录像带闪烁
#   3) 乘顶点色、alpha==0 直接 discard
SH_OBSERVER = r'''Shader "%(NAME)s"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _GraphTex ("Graph Texture", 2D) = "white" {}
        _HasGraphTex ("Has Graph Texture", Float) = 0
        _Color ("Tint", Color) = (1,1,1,1)
        _RendererColor ("Renderer Color", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" "CanUseSpriteAtlas"="True" }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct appdata_t
            {
                float4 vertex : POSITION;
                float4 color  : COLOR;
                float2 uv     : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos   : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv    : TEXCOORD0;
            };

            sampler2D _MainTex;
            sampler2D _GraphTex;
            float _HasGraphTex;
            fixed4 _Color;
            fixed4 _RendererColor;

            v2f vert (appdata_t v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color * _Color * _RendererColor;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float yNorm = i.pos.y / max(_ScreenParams.y, 1.0);
                float tt = 1.0 + _Time.y - yNorm;
                float jitter = frac(sin(dot(float2(tt, tt), float2(12.9897995, 78.2330017))) * 43758.546875) * 0.1 - 0.05;
                float sx = length(unity_WorldToObject[0].xyz);
                float2 uv = i.uv;
                uv.x += jitter / max(sx, 0.000001);
                fixed4 c = tex2D(_MainTex, uv);
                if (_HasGraphTex > 0.5) c = tex2D(_GraphTex, uv);
                float tf = _Time.y;
                float flick = frac(sin(dot(float2(tf, tf), float2(12.9897995, 78.2330017))) * 43758.546875) * 0.4 + 0.6;
                c.a *= flick;
                c *= i.color;
                if (c.a == 0.0) discard;
                return max(c, 0.0);
            }
            ENDCG
        }
    }
    Fallback Off
}
'''

# 渐进破坏：靠 _Progress 把「完好 → 裂纹 → 破损」三张贴图叠出来。
# 反导出后这一层整个丢了，方块/荆棘背被打时没有任何外观变化，
# 只有血条到 0.5 才炸一次 —— 就是玩家说的"受击反馈没有"。
# _Progress 的量纲不统一：ElderThornbackBehaviour 写的是 (6000-health)/6000*8（0~8），
# 其它地方可能是 0~1，所以 >1 就按 8 段折算。
SH_DESTRUCT = r'''Shader "%(NAME)s"
{
    Properties
    {
        [NoScaleOffset] _MainTex ("_MainTex", 2D) = "white" {}
        [NoScaleOffset] _SecondTex ("_SecondTex", 2D) = "white" {}
        [NoScaleOffset] _ThirdTex ("_ThirdTex", 2D) = "white" {}
        _Progress ("Progress", Float) = 0
        _Color ("Tint", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" "CanUseSpriteAtlas"="True" }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct appdata_t
            {
                float4 vertex : POSITION;
                float4 color  : COLOR;
                float2 uv     : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos   : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv    : TEXCOORD0;
            };

            sampler2D _MainTex;
            sampler2D _SecondTex;
            sampler2D _ThirdTex;
            float _Progress;
            fixed4 _Color;

            v2f vert (appdata_t v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color * _Color;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 base = tex2D(_MainTex, i.uv);
                // 两张叠加层都按自身 alpha 参与混合，避免"半破图不透明"把方块涂成一块死图
                fixed4 crack  = tex2D(_SecondTex, i.uv);
                fixed4 broken = tex2D(_ThirdTex, i.uv);

                float p = _Progress;
                if (p > 1.0) p *= 0.125;          // 0~8 段折算到 0~1
                p = saturate(p);

                fixed4 c = base;
                c.rgb = lerp(c.rgb, crack.rgb,  saturate(crack.a  * p * 2.0));
                c.rgb = lerp(c.rgb, broken.rgb, saturate(broken.a * (p * 2.0 - 1.0)));
                // 后半段整体压暗一点，让"快碎了"在像素级也看得出来
                c.rgb *= lerp(1.0, 0.82, saturate(p * 2.0 - 1.0));
                c *= i.color;
                return c;
            }
            ENDCG
        }
    }
    Fallback Off
}
'''

# ---------------------------------------------------------------------------
# 液体着色器族（水 / 脏水 / 油 / 树液 / 水藻 / 岩浆 / 红泥 / 液面填充）
#
# 全部按 1.0.2 安卓包里反编译出来的真实 GLSL 复刻（sh102_spec/*.glsl 里是可读的
# hlslcc 输出，不是猜的）。原版七种液体共用同一套骨架：
#   1) 顶点色 * _RendererColor，alpha 直接来自顶点色；
#   2) 三层值噪声 0.125*N(8u) + 0.25*N(4u) + 0.5*N(2u)，采两次（uv+0.025t / uv-0.024t），
#      d = nA*nB - 0.5；
#   3) 液面贴图 UV = (屏幕x + 0.5d + 0.1t, 1 - 屏幕y + 0.5d) —— 屏幕空间，所以整屏水纹连续；
#   4) 液面遮罩 = LIQUIDCIRCLE 的 A，按粒子四边形 uv 取，决定每一格水的轮廓；
#   5) 受光 = col * (Σ light*blend.x) + (Σ light*blend.y)，再乘 _HDREmulationScale。
# 各液体的差别只在“贴图 + 合成公式”，下面每个常数都是照抄反编译结果。
#
# 之前一律采 _MainTex —— 但水/油/树液/脏水/水藻的材质里根本没有 _MainTex（它是 fileID 0），
# 每格水都贴成默认白图再乘 0.52 alpha，就是实机看到的“白雾雾一片”。这是本轮根因。
_LIQ_TEX1 = "_SampleTexture2D_b09e3456ac1444539b53e06208e61251_Texture_1_Texture2D"
_LIQ_TEX2 = "_SampleTexture2D_e7896186ac794a1fa26e453638d2716d_Texture_1_Texture2D"

# 原版哈希（hlslcc 里的 LCG），逐位照抄，噪声图案才跟原版对得上
_LIQ_NOISE = r'''
            float ciHash (uint x, uint y)
            {
                uint a = (y ^ 1103515245u);
                uint b = a * (a + x);
                b ^= (b >> 5);
                b *= 668265261u;
                b >>= 8;
                return float(b) * 5.96046519e-08;
            }

            float ciNoise (float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                uint xi = (uint)(int)i.x;
                uint yi = (uint)(int)i.y;
                float a = ciHash(xi, yi);
                float b = ciHash(xi + 1u, yi);
                float c = ciHash(xi, yi + 1u);
                float d = ciHash(xi + 1u, yi + 1u);
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            float ciWarp (float2 uv)
            {
                return ciNoise(uv * 8.0) * 0.125 + ciNoise(uv * 4.0) * 0.25 + ciNoise(uv * 2.0) * 0.5;
            }

            float2 ciSurfUV (float2 suv, float2 uv, float t)
            {
                float nA = ciWarp(uv + t * 0.025);
                float nB = ciWarp(uv - t * 0.024);
                float d = nA * nB - 0.5;
                return float2(suv.x + d * 0.5 + t * 0.1, 1.0 - suv.y + d * 0.5);
            }
'''

# 受光累加：四档 ShapeLight，按 blend 因子拆成“乘”和“加”两路，最后再乘 HDR 强度
_LIQ_LIGHT = r'''
            float3 ciShapeLight (float3 col, float2 suv)
            {
                float3 addv = 0.0;
                float3 mulv = 0.0;
#ifdef USE_SHAPE_LIGHT_TYPE_0
                mulv += tex2D(_ShapeLightTexture0, suv).rgb * _ShapeLightBlendFactors0.x;
                addv += tex2D(_ShapeLightTexture0, suv).rgb * _ShapeLightBlendFactors0.y;
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_1
                mulv += tex2D(_ShapeLightTexture1, suv).rgb * _ShapeLightBlendFactors1.x;
                addv += tex2D(_ShapeLightTexture1, suv).rgb * _ShapeLightBlendFactors1.y;
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_2
                mulv += tex2D(_ShapeLightTexture2, suv).rgb * _ShapeLightBlendFactors2.x;
                addv += tex2D(_ShapeLightTexture2, suv).rgb * _ShapeLightBlendFactors2.y;
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_3
                mulv += tex2D(_ShapeLightTexture3, suv).rgb * _ShapeLightBlendFactors3.x;
                addv += tex2D(_ShapeLightTexture3, suv).rgb * _ShapeLightBlendFactors3.y;
#endif
#if !defined(USE_SHAPE_LIGHT_TYPE_0) && !defined(USE_SHAPE_LIGHT_TYPE_1) && !defined(USE_SHAPE_LIGHT_TYPE_2) && !defined(USE_SHAPE_LIGHT_TYPE_3)
                return max(col, 0.0);
#else
                return max((col * mulv + addv) * _HDREmulationScale, 0.0);
#endif
            }
'''

# 水藻的格子辉光：原版按世界坐标每格算一次 hash，sin/cos 画圆点，
# 只在离格线 0.08 以内、且圆点半径 0.93 之外才点亮，时间是 0.3 倍速。
_LIQ_SPARKLE = r'''
            float ciSparkle (float2 wp, float t)
            {
                float2 ip = floor(wp);
                float2 fp = frac(wp);
                float2 edge = min(fp, 1.0 - fp);
                if (min(edge.x, edge.y) > 0.08) return 0.0;
                uint xi = (uint)(int)ip.x;
                uint yi = (uint)(int)ip.y;
                float2 ph = float2(ciHash(xi, yi), ciHash(xi + 7919u, yi + 104729u));
                float2 off = float2(sin(ph.x * 6.2831853 * t), cos(ph.y * 6.2831853 * t)) * 0.5 - 0.5;
                float2 rel = fp - step(0.5, fp);
                float dd = 1.0 - length(off - rel);
                return dd >= 0.93 ? 1.0 : 0.0;
            }
'''

_LIQ_DEFAULT_VERT = r'''                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color * _RendererColor;
                o.screenPos = ComputeScreenPos(o.pos);
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;'''

_LIQ_BASE = r'''Shader "%(NAME)s"
{
    Properties
    {
@PROPS@
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" "CanUseSpriteAtlas"="True" }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_local USE_SHAPE_LIGHT_TYPE_0 USE_SHAPE_LIGHT_TYPE_1 USE_SHAPE_LIGHT_TYPE_2 USE_SHAPE_LIGHT_TYPE_3
            #include "UnityCG.cginc"

            struct appdata_t
            {
                float4 vertex : POSITION;
                float4 color  : COLOR;
                float2 uv     : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos       : SV_POSITION;
                float4 color     : COLOR;
                float2 uv        : TEXCOORD0;
                float4 screenPos : TEXCOORD1;
                float3 world     : TEXCOORD2;
            };

@DECL@

            fixed4 _RendererColor;
            float  _HDREmulationScale;
            // 0 号受光图无条件声明：岩浆只吃这一张，且原版也是这样
            sampler2D _ShapeLightTexture0; float2 _ShapeLightBlendFactors0;
#ifdef USE_SHAPE_LIGHT_TYPE_1
            sampler2D _ShapeLightTexture1; float2 _ShapeLightBlendFactors1;
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_2
            sampler2D _ShapeLightTexture2; float2 _ShapeLightBlendFactors2;
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_3
            sampler2D _ShapeLightTexture3; float2 _ShapeLightBlendFactors3;
#endif
@HELPERS@
@LIGHT@
            v2f vert (appdata_t v)
            {
                v2f o;
@VERT@
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float2 suv = i.screenPos.xy / max(i.screenPos.w, 1e-5);
                float t = _Time.y;
@FRAG@
            }
            ENDCG
        }
    }
    Fallback Off
}
'''


def _liq_shader(props, decl, frag, helpers="", vert=None, light=None):
    """拼一个液体 shader；NAME 留给最后写盘时 % 格式化。"""
    light_code = _LIQ_LIGHT if light is None else light
    return (_LIQ_BASE.replace("@PROPS@", props.strip("\n"))
                    .replace("@DECL@", decl.strip("\n"))
                    .replace("@HELPERS@", (_LIQ_NOISE + helpers).strip("\n"))
                    .replace("@LIGHT@", light_code.strip("\n"))
                    .replace("@VERT@", vert if vert else _LIQ_DEFAULT_VERT)
                    .replace("@FRAG@", frag.strip("\n")))


def _liq_props(tex1, tex2, label1, label2, extra=""):
    p = '        %s ("%s", 2D) = "white" {}\n        %s ("%s", 2D) = "white" {}\n' % (
        tex1, label1, tex2, label2)
    if extra:
        p += extra
    return p + '        _RendererColor ("Renderer Color", Color) = (1,1,1,1)\n'


# 纯水：屏幕空间水纹 + 背景倒影（背景按水纹的 rg 做 0.15 的折射扰动）
SH_LIQ_WATER = _liq_shader(
    props=_liq_props(_LIQ_TEX1, _LIQ_TEX2, "Water Surface", "Liquid Mask"),
    decl="            sampler2D %s;\n            sampler2D %s;\n"
         "            sampler2D _CameraSortingLayerTexture;\n"
         "            float _CuBgOk;" % (
        _LIQ_TEX1, _LIQ_TEX2),
    frag=r'''                float2 surfUV = ciSurfUV(suv, i.uv, t);
                fixed4 surf = tex2D(%s, surfUV);
                float mask = tex2D(%s, i.uv).w;
                // _CameraSortingLayerTexture 由 2D 渲染器提供；没提供时（_CuBgOk=0）退回液面色，
                // 否则采到未绑定纹理会整片洋红噪点。
                fixed3 bg = surf.rgb;
                if (_CuBgOk > 0.5)
                {
                    bg = tex2D(_CameraSortingLayerTexture,
                               float2(suv.x + surf.r * 0.15, 1.1 - suv.y + surf.g * 0.15)).rgb;
                }
                fixed3 col = lerp(surf.rgb, bg, 0.5) * i.color.rgb;
                float a = mask * (0.65 + 0.35 * surf.b) * i.color.a;
                if (a <= 0.002) discard;
                return fixed4(ciShapeLight(col, suv), saturate(a));''' % (_LIQ_TEX1, _LIQ_TEX2))

# 雨：RainMat 的贴图属性名和液体不是一套（_SampleTexture2D_435d… / _4a4e…），
# 之前临时挂脏水模板，属性名对不上 => 采样拿到白图，雨看起来像什么都没有。
_LIQ_TEX1_RAIN = "_SampleTexture2D_435d1cc1870a4957a8fd368742c119e4_Texture_1_Texture2D"
_LIQ_TEX2_RAIN = "_SampleTexture2D_4a4e932e2304493fb47c99c2e99c25b2_Texture_1_Texture2D"

SH_LIQ_RAIN = _liq_shader(
    props=_liq_props(_LIQ_TEX1_RAIN, _LIQ_TEX2_RAIN, "Rain A", "Rain B"),
    decl="            sampler2D %s;\n            sampler2D %s;" % (_LIQ_TEX1_RAIN, _LIQ_TEX2_RAIN),
    vert=r'''                float3 wp = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.pos = mul(UNITY_MATRIX_VP, float4(wp, 1.0));
                o.uv = v.uv;
                o.color = v.color * _RendererColor;
                o.screenPos = ComputeScreenPos(o.pos);
                o.world = wp;''',
    frag=r'''                // 原版 GLSL：两张图都按【世界坐标】取样，不是屏幕/粒子 uv —— 之前按 uv 取，
                // 取到的位置 alpha 几乎全 0，雨就整个看不见了。
                float2 uvA = i.world.xy * 0.05 + float2(0.0, _Time.x * 15.0);  // 世界尺度 0.05 = 雨点细 2.5 倍；时间系数同比放大保持下落速度
                float2 uvB = (i.world.xy - _WorldSpaceCameraPos.xy * 0.2) * 0.032;
                float4 ta = tex2D(%s, uvA);
                float4 tb = tex2D(%s, uvB);
                fixed2 ab = lerp(ta.xw, tb.xw, tb.w);      // 亮度/透明度按 B 的 alpha 插值
                fixed3 col = ab.x * i.color.rgb * fixed3(0.6159547, 0.4840742, 0.6731780);
                float a = ab.y * i.color.a;
                // 只要丝状细雨的中间段：低 alpha 的雾状底噪直接掐掉（更细、更稀、也省填充率），
                // 高 alpha 的核心保留，所以雨还是看得见。
                a = smoothstep(0.22, 0.80, a) * 0.85;
                if (a <= 0.01) discard;
                return fixed4(max(col, 0.0), saturate(a));''' % (_LIQ_TEX1_RAIN, _LIQ_TEX2_RAIN))

# 脏水/地下水：先围绕 0.2176 压对比度（0.4 倍），再乘 0.591/0.488/0.426 的土色
SH_LIQ_DIRT = _liq_shader(
    props=_liq_props(_LIQ_TEX1, _LIQ_TEX2, "Dirt Surface", "Liquid Mask"),
    decl="            sampler2D %s;\n            sampler2D %s;" % (_LIQ_TEX1, _LIQ_TEX2),
    frag=r'''                float2 surfUV = ciSurfUV(suv, i.uv, t);
                fixed4 surf = tex2D(%s, surfUV);
                float mask = tex2D(%s, i.uv).w;
                fixed3 base = (surf.rgb - 0.217637643) * 0.4 + 0.217637643;
                fixed3 col = base * i.color.rgb * fixed3(0.591114223, 0.488356382, 0.425611287);
                float a = mask * (0.65 + 0.35 * surf.b) * i.color.a;
                if (a <= 0.002) discard;
                return fixed4(ciShapeLight(col, suv), saturate(a));''' % (_LIQ_TEX1, _LIQ_TEX2))

# 油：颜色整体乘 2，alpha 再乘 (0.5 + 0.5*遮罩)，边缘更透
SH_LIQ_OIL = _liq_shader(
    props=_liq_props(_LIQ_TEX1, _LIQ_TEX2, "Oil Surface", "Liquid Mask"),
    decl="            sampler2D %s;\n            sampler2D %s;" % (_LIQ_TEX1, _LIQ_TEX2),
    frag=r'''                float2 surfUV = ciSurfUV(suv, i.uv, t);
                fixed4 surf = tex2D(%s, surfUV);
                float mask = tex2D(%s, i.uv).w;
                // 原版 oil 在取完图之后还要按 4 格一层做一次随机插值再乘上去（u_xlat1.x），
                // 油面那层层游动的深浅全靠它；只乘 2 的话就是一整块不会动的死黑。
                float n = ciNoise(i.uv * 4.0 + float2(0.0, -t * 0.015));
                fixed3 col = surf.rgb * i.color.rgb * 2.0 * (0.45 + 1.10 * n);
                float a = mask * (0.95 + 0.05 * surf.b) * (0.5 + 0.5 * mask) * i.color.a;
                if (a <= 0.002) discard;
                return fixed4(col, saturate(a));''' % (_LIQ_TEX1, _LIQ_TEX2))

# 树液：偏琥珀色（G 0.4598 / B 0.1085），alpha 0.9 + 0.1*贴图蓝
SH_LIQ_SAP = _liq_shader(
    props=_liq_props(_LIQ_TEX1, _LIQ_TEX2, "Sap Surface", "Liquid Mask"),
    decl="            sampler2D %s;\n            sampler2D %s;" % (_LIQ_TEX1, _LIQ_TEX2),
    frag=r'''                float2 surfUV = ciSurfUV(suv, i.uv, t);
                fixed4 surf = tex2D(%s, surfUV);
                float mask = tex2D(%s, i.uv).w;
                fixed3 col = surf.rgb * fixed3(1.0, i.color.g, i.color.b)
                             * fixed3(i.color.r, 0.45983234, 0.108526155);
                float a = mask * (0.9 + 0.1 * surf.b) * i.color.a;
                if (a <= 0.002) discard;
                return fixed4(ciShapeLight(col, suv), saturate(a));''' % (_LIQ_TEX1, _LIQ_TEX2))

# 水藻：贴图乘 (0.54,1.51,0.63) + 格子辉光乘 (0.656,5.99,0.254)，alpha 取辉光与液面亮的较大者
SH_LIQ_ALGAE = _liq_shader(
    props=_liq_props(_LIQ_TEX1, _LIQ_TEX2, "Algae Surface", "Liquid Mask"),
    decl="            sampler2D %s;\n            sampler2D %s;" % (_LIQ_TEX1, _LIQ_TEX2),
    helpers=_LIQ_SPARKLE,
    frag=r'''                float2 surfUV = ciSurfUV(suv, i.uv, t);
                fixed4 surf = tex2D(%s, surfUV);
                float mask = tex2D(%s, i.uv).w;
                // 原版"荧光"是逐格整颗点亮（_TimeParameters.x*0.3 驱动格内圆点游走），
                // 亮格直接加到 G≈6；之前那版只在格线附近点一下，实机看着跟清水没差别。
                float2 cc = floor(i.world.xy);
                float2 fp = frac(i.world.xy);
                float2 ph = float2(ciHash((uint)(int)cc.x, (uint)(int)cc.y),
                                   ciHash((uint)(int)cc.y + 7919u, (uint)(int)cc.x + 1069u));
                float2 ctr = float2(0.5, 0.5)
                           + (ph - 0.5) * 0.45 * float2(sin(t * 0.3 + ph.x * 6.2831853),
                                                         cos(t * 0.3 + ph.y * 6.2831853));
                float glow = (length(fp - ctr) < 0.17) ? 1.0 : 0.0;
                fixed3 col = (surf.rgb * fixed3(0.54, 1.51, 0.63)
                              + glow * fixed3(0.656393588, 5.99215698, 0.254383892)) * i.color.rgb;
                float a = mask * max(glow, 0.8 + 0.2 * surf.b) * i.color.a;
                if (a <= 0.002) discard;
                return fixed4(col, saturate(a));''' % (_LIQ_TEX1, _LIQ_TEX2))

# 岩浆：世界坐标取贴图（0.025 缩放），法线图偏移 0.18，颜色 = 岩浆图 * max(受光, 自发光)，alpha 恒 1
SH_LIQ_MAGMA = _liq_shader(
    props='        _MagmaTex ("Magma", 2D) = "white" {}\n'
          '        _EmmisTex ("Emissive", 2D) = "white" {}\n'
          '        _PerlinTex ("Perlin", 2D) = "white" {}\n'
          '        _RendererColor ("Renderer Color", Color) = (1,1,1,1)\n',
    decl="            sampler2D _MagmaTex;\n            sampler2D _EmmisTex;\n"
         "            sampler2D _PerlinTex;",
    light="",
    vert=r'''                float3 wp = mul(unity_ObjectToWorld, v.vertex).xyz;
                wp.y += 0.4 * ciNoise(v.vertex.xy * 4.0);
                o.pos = mul(UNITY_MATRIX_VP, float4(wp, 1.0));
                o.uv = v.uv;
                o.color = v.color * _RendererColor;
                o.screenPos = ComputeScreenPos(o.pos);
                o.world = wp;''',
    frag=r'''                float2 tuv = i.world.xy * float2(0.01, 0.015);
                float per = tex2D(_PerlinTex, tuv).x - 0.3;
                float2 uv2 = i.world.xy * 0.025 + per * 0.18;
                uv2.x += dot(_Time.yx, float2(0.0075, 0.01));
                fixed3 mag = tex2D(_MagmaTex, uv2).rgb;
                fixed3 emi = tex2D(_EmmisTex, uv2).rgb;
                fixed3 lit = tex2D(_ShapeLightTexture0, float2(suv.x, 1.0 - suv.y)).rgb;
                fixed3 col = mag * max(lit, emi) * i.color.rgb;
                if (i.color.a <= 0.0) discard;
                return fixed4(max(col, 0.0), i.color.a);''')

# 红泥：世界坐标 0.035 取样，噪声给一点纵向偏移，alpha 恒 1
SH_LIQ_SLUDGE = _liq_shader(
    props='        _Sludge ("Sludge", 2D) = "white" {}\n'
          '        _RendererColor ("Renderer Color", Color) = (1,1,1,1)\n',
    decl="            sampler2D _Sludge;",
    frag=r'''                float2 nz = float2(ciWarp(i.world.xy * 1.7), 0.0);
                float2 uv2 = i.world.xy * 0.035 + float2(0.0, nz.x * 0.02);
                fixed3 col = tex2D(_Sludge, uv2).rgb * i.color.rgb;
                if (i.color.a <= 0.0) discard;
                return fixed4(ciShapeLight(col, suv), i.color.a);''')

# 液面填充（容器里的液体）：_MainTex 按四边形 uv，_FillAmount 以上全部裁掉
SH_LIQ_FILL = _liq_shader(
    props='        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}\n'
          '        _FillAmount ("Fill Amount", Range(0,1)) = 1\n'
          '        _RendererColor ("Renderer Color", Color) = (1,1,1,1)\n',
    decl="            sampler2D _MainTex;\n            float _FillAmount;",
    frag=r'''                fixed4 c = tex2D(_MainTex, i.uv);
                c.a *= (i.uv.y >= _FillAmount) ? 0.0 : 1.0;
                c *= i.color;
                if (c.a <= 0.002) discard;
                return fixed4(ciShapeLight(c.rgb, suv), saturate(c.a));''')

# 兼容旧名：以前水面走 SH_WATER、其余液体走 SH_LIQUID
SH_WATER = SH_LIQ_WATER
SH_LIQUID = SH_LIQ_DIRT

# 主画面合成 pass（MainPassScreen.mat → "Shader Graphs/ScreenPass"）。
# 原版 GLSL 在 sh102_spec/Shader_Graphs_ScreenPass.glsl：疼痛红晕（世界锚定血溅图）、
# 低氧暗角、体力的反锐化、意识掉的隧状模糊、寒霜冰纹、过热暖偏、脏屏格挡、
# 错乱色偏、震荡扭动、饱和/亮度/夜视/色阶量化。
# 这一层以前是直通，所以实机上「受伤红屏」「缺氧发黑」「眩晕发飘」全都不见了。
SH_SCREEN = r'''Shader "%(NAME)s"
{
    Properties
    {
        _BlitTexture ("Source", 2D) = "white" {}
        _MainTex ("Source", 2D) = "white" {}
        _BlitScaleBias ("Scale Bias", Vector) = (1,1,0,0)
        _ScreenIce ("Screen Ice", 2D) = "black" {}
        _SampleTexture2D_7208f093b39a4b4bbcd5a9d0c30e47c2_Texture_1_Texture2D ("Dirt", 2D) = "black" {}
        _SampleTexture2D_6f4676ee6a194673957ea638ac6e3bc9_Texture_1_Texture2D ("Dirt Mask", 2D) = "black" {}
        _SampleTexture2D_7c233926384f459ea956215906aed791_Texture_1_Texture2D ("Blood", 2D) = "black" {}
        _SampleTexture2D_f02d86d5227d471aa3b32755fd86122e_Texture_1_Texture2D ("Blood Noise", 2D) = "gray" {}
        _SampleTexture2D_fc488d78c9744ac29c325d344d9e3721_Texture_1_Texture2D ("Blood Crust", 2D) = "black" {}
        _Pain ("Pain", Float) = 0
        _BloodAmount ("Blood Amount", Float) = 1
        _Consciousness ("Consciousness", Float) = 1
        _Stamina ("Stamina", Float) = 1
        _FrostAmount ("Frost", Float) = 0
        _OverheatAmount ("Overheat", Float) = 0
        _BadFocusAmount ("Bad Focus", Float) = 0
        _InsanityFX ("Insanity FX", Float) = 0
        _BrightMult ("Bright Mult", Float) = 1
        _LowOxyAmt ("Low Oxygen", Float) = 0
        _Dirtyness ("Dirtyness", Float) = 0
        _SaturationMult ("Saturation", Float) = 1
        _Brightness ("Brightness", Float) = 0
        _PosterizeSteps ("Posterize Steps", Float) = 124
        _NightVisAmount ("Night Vision", Float) = 0
        _PlayerPos ("Player Pos", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"

            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            sampler2D _BlitTexture;
            sampler2D _MainTex;                  // cmd.Blit 一定绑这一个；_BlitTexture 是 URP Blitter 的全局，手工 blit 不保证有值
            float4 _BlitScaleBias;
            sampler2D _ScreenIce;
            sampler2D _SampleTexture2D_7208f093b39a4b4bbcd5a9d0c30e47c2_Texture_1_Texture2D;
            sampler2D _SampleTexture2D_6f4676ee6a194673957ea638ac6e3bc9_Texture_1_Texture2D;
            sampler2D _SampleTexture2D_7c233926384f459ea956215906aed791_Texture_1_Texture2D;
            sampler2D _SampleTexture2D_f02d86d5227d471aa3b32755fd86122e_Texture_1_Texture2D;
            sampler2D _SampleTexture2D_fc488d78c9744ac29c325d344d9e3721_Texture_1_Texture2D;

            float _Pain, _BloodAmount, _Consciousness, _Stamina, _FrostAmount;
            float _OverheatAmount, _BadFocusAmount, _InsanityFX, _BrightMult;
            float _LowOxyAmt, _Dirtyness, _SaturationMult, _Brightness;
            float _PosterizeSteps, _NightVisAmount;
            float _CuOrthoSize;
            float4 _PlayerPos;

            v2f vert (uint vid : SV_VertexID)
            {
                v2f o;
                float2 p = float2((vid << 1) & 2, vid & 2);
                o.pos = float4(p * 2 - 1, 0, 1);
                o.uv = p * _BlitScaleBias.xy + _BlitScaleBias.zw;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float2 uv = i.uv;
                // 这一 pass 是自己拼的 clip 空间四边形（SV_VertexID）+ 默认 _BlitScaleBias，
                // 在 Vulkan/D3D 这类「UV 原点在上」的平台上，source→临时RT→source 这一趟会上下翻，
                // 表现是整幅世界倒立。URP 官方的 Blitter 是把翻转折进 _BlitScaleBias 才不翻的，
                // 我们走的是 cmd.Blit，scaleBias 恒为 (1,1,0,0)，所以这里自己翻回来。
                uv.y = 1.0 - uv.y;
                float2 texel = 1.0 / max(_ScreenParams.xy, 1.0);
                float2 d = uv * 2.0 - 1.0;
                float rr = length(d);

                // 精神错乱（_InsanityFX）：原版靠噪声贴图做缓慢扭动 + 色偏，
                // 这里只用最低限度的正弦位移，避免整屏糊成一片。
                if (_InsanityFX > 0.002)
                {
                    float t = _Time.y * 1.3;
                    uv += float2(sin(uv.y * 9.0 + t), cos(uv.x * 7.0 + t * 1.3)) * _InsanityFX * 0.012;
                }

                float3 c = tex2D(_MainTex, uv).rgb;

                // 5 抽样小半径模糊，供体力/意识两条通道用
                float3 bl = c;
                bl += tex2D(_MainTex, uv + float2(texel.x * 1.5, 0.0)).rgb;
                bl += tex2D(_MainTex, uv - float2(texel.x * 1.5, 0.0)).rgb;
                bl += tex2D(_MainTex, uv + float2(0.0, texel.y * 1.5)).rgb;
                bl += tex2D(_MainTex, uv - float2(0.0, texel.y * 1.5)).rgb;
                bl *= 0.2;

                // 体力见底：原版做的是反锐化（画面发硬、发刺），不是压暗
                float sharp = saturate((1.0 - _Stamina) * 1.6) * 0.5;
                c += (c - bl) * sharp;

                // 意识掉线：屏幕四周先糊再压暗（隧状视野）
                float inert = saturate((1.0 - _Consciousness) * 1.4);
                c = lerp(c, bl, saturate(inert * rr));
                c *= lerp(1.0, 0.45, saturate(inert * rr * 0.8));

                // 寒霜：冰纹贴图整体往白上顶，_FrostAmount 控制顶多高
                if (_FrostAmount > 0.01)
                {
                    float3 ice = tex2D(_ScreenIce, uv).rgb;
                    c = max(c, ice - (1.0 - saturate(_FrostAmount)));
                }

                // 失血：_BloodAmount 取 1 是正常，掉血就往灰里推（原版是饱和度倍率）
                float lum = dot(c, float3(0.2126, 0.7152, 0.0722));
                c = lerp(float3(lum, lum, lum), c, saturate(_BloodAmount));

                // 过热：整体往暖橙偏
                c *= lerp(float3(1.0, 1.0, 1.0),
                          float3(1.12, 1.00, 0.84), saturate(_OverheatAmount));

                // 晕眩/呕吐（_BadFocusAmount）：重影 + 四周压暗
                if (_BadFocusAmount > 0.01)
                {
                    float bf = saturate(_BadFocusAmount);
                    float3 ghost = tex2D(_MainTex, uv + float2(0.007, 0.003) * bf).rgb;
                    c = lerp(c, ghost, bf * 0.55);
                    c *= lerp(1.0, 0.72, saturate(rr * bf));
                }

                float3 outc = c;

                // 疼痛：原版是「世界锚定」的血色贴图 —— 把 painimage 以玩家为中心放大取样
                // （缩放 0.01 + pain*0.008），再叠一层 paingrain 颗粒，越疼这圈红越大越亮。
                // 之前我把两张图用反了（painimage 乘了 pain²），所以疼起来只有心跳声、没有红。
                float pain = saturate(_Pain);
                if (pain > 0.001)
                {
                    // 原版这一段是「世界锚定」的：puv = (像素的世界坐标 - 玩家坐标) * (0.01 + pain*0.008) + 0.5。
                    // 相机是正交，所以每像素的世界偏移 = (uv-0.5)*2*(ortho*aspect, ortho)，
                    // 再加上「相机 - 玩家」的差；这样视野缩放改了 ortho 也不会错位。
                    // 老版本这里写死成 (9,5)*(0.01+pain*0.008)，采样窗只覆盖制图中央的一小块，永远是黑的 → 疼起来一点红都没有。
                    float asp = max(_ScreenParams.x, 1.0) / max(_ScreenParams.y, 1.0);
                    float ortho = (_CuOrthoSize > 0.001) ? _CuOrthoSize : 22.5;   // 22.5 是原版 PlayerCamera 的值，兜底用
                    float2 pp = _PlayerPos.xy;
                    if (dot(pp, pp) < 1e-4) pp = _WorldSpaceCameraPos.xy;
                    float2 viewWorld = (uv - 0.5) * 2.0 * float2(ortho * asp, ortho);
                    float2 worldOff = (float2(_WorldSpaceCameraPos.xy) - pp) + viewWorld;
                    float nz = tex2D(_SampleTexture2D_f02d86d5227d471aa3b32755fd86122e_Texture_1_Texture2D, uv).r - 0.5;
                    float2 puv = worldOff * (0.01 + pain * 0.008) + 0.5 + nz * 0.025;
                    float art   = tex2D(_SampleTexture2D_7c233926384f459ea956215906aed791_Texture_1_Texture2D, puv).r;
                    float grain = tex2D(_SampleTexture2D_fc488d78c9744ac29c325d344d9e3721_Texture_1_Texture2D, uv).r;
                    float m = grain * pain * pain + art;
                    m = saturate((m - (1.05 - pain * pain)) * 3.3333333);
                    m = m * m * (3.0 - 2.0 * m);
                    m *= pain;
                    float3 tint = m * float3(0.2634643, -0.0289933, -0.0264125) + float3(0.31198, 0.0389733, 0.0363926);
                    outc = lerp(outc, tint, saturate(m));
                    outc = lerp(outc, max(outc - (grain * 0.05 + 0.04), 0.0), saturate(m));
                }

                // 低氧：原版是 cos 乘积暗角，_LowOxyAmt 一把整屏往黑里收
                float oxy = min(_LowOxyAmt, 3.0);
                if (oxy > 0.002)
                {
                    float vx = clamp(cos(abs(d.x) * oxy * 2.2), 0.0, 1.0);
                    float vy = clamp(cos(abs(d.y) * oxy * 2.2), 0.0, 1.0);
                    outc = lerp(float3(0.028, 0.022, 0.022), outc, vx * vy);
                }

                // 脏屏：格挡贴图的 alpha 当遮罩，往脏色上混
                if (_Dirtyness > 0.01)
                {
                    float ga = tex2D(_SampleTexture2D_6f4676ee6a194673957ea638ac6e3bc9_Texture_1_Texture2D, uv).a;
                    float gm = saturate((ga - (1.0 - 0.66 * _Dirtyness)) * 2.0);
                    gm = gm * gm * (3.0 - 2.0 * gm);
                    float3 dirt = tex2D(_SampleTexture2D_7208f093b39a4b4bbcd5a9d0c30e47c2_Texture_1_Texture2D, uv).rgb;
                    outc = lerp(outc, dirt, gm * saturate(_Dirtyness));
                }

                // 错乱色偏：往暗黄红压
                outc = lerp(outc, outc * float3(1.0, 0.92, 0.72) + float3(0.03, 0.0, 0.0),
                            saturate(_InsanityFX));

                float l2 = dot(outc, float3(0.2126, 0.7152, 0.0722));
                outc = lerp(float3(l2, l2, l2), outc, _SaturationMult);
                outc *= _BrightMult;
                outc = saturate(outc);

                // 夜视：开方提亮（NightVisAmount 只有 Experiment 那类角色有）
                outc = lerp(outc, sqrt(outc), saturate(_NightVisAmount));

                // 色阶量化（原版 124 / 800 阶），_Brightness 是那点抖动亮度
                float q = 1.0 / max(_PosterizeSteps, 1.0);
                float3 base = floor(outc / q) * q;
                outc = base + _Brightness * (sqrt(saturate(base)) - base);

                return fixed4(saturate(outc), 1.0);
            }
            ENDCG
        }
    }
    Fallback Off
}
'''

SH_BONUS = r'''Shader "%(NAME)s"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _GraphTex ("Noise", 2D) = "gray" {}
        _BlurIntensity ("Blur Intensity", Float) = 0
        _DropletAmount ("Droplet Amount", Float) = 0
        _DropletNoise ("Droplet Noise", Float) = 0
        _DropletColor ("Droplet Color", Color) = (1,1,1,0)
        _SampleTexture2D_9ff60a9ed66a4839992ec5a55556a386_Texture_1_Texture2D ("Droplet Distort", 2D) = "gray" {}
        _HungerIntensity ("Hunger", Float) = 0
        _SicknessAmount ("Sickness", Float) = 0
        _Insanity ("Insanity", Float) = 0
        _WaterAmount ("Water", Float) = 0
        _Brightness ("Brightness", Float) = 0
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            sampler2D _MainTex;
            sampler2D _GraphTex;
            sampler2D _SampleTexture2D_9ff60a9ed66a4839992ec5a55556a386_Texture_1_Texture2D;
            float4 _CuScreenSize;   // xy=像素宽高, zw=1/宽高（CuScreenPass 每帧推）

            float _BlurIntensity;
            float _DropletAmount;
            float _DropletNoise;
            float4 _DropletColor;
            float _HungerIntensity;
            float _SicknessAmount;
            float _Insanity;
            float _WaterAmount;
            float _Brightness;

            float ciHash2 (float2 p)
            {
                return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
            }

            // 原版 BonusPass 定水珠圆心的哈希：整数线性同余（1103515245 / 668265261 / 移位异或），
            // 全部对整数格号运算、不经过 sin。手机上 sin 哈希会掉到半精度、整屏返回同一个值，
            // 于是每颗珠子落在格内同一个相对位置，看起来就是一排排整齐的圆点。
            float2 cuDropHash (float2 cell)
            {
                int2 ic = int2(floor(cell));
                uint a = uint(ic.y) ^ 1103515245u;
                uint b = a + uint(ic.x);
                uint c = a * b;
                uint d = (c >> 5u) ^ c;
                uint e = d * 668265261u;
                float v1 = float(e >> 8u);
                float v2 = float((a ^ (e << 3u)) >> 8u);
                return float2(sin(v2 * 5.96046493e-06), cos(v1 * 5.96046493e-06));
            }

            float ciNoise2 (float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float n00 = ciHash2(i);
                float n10 = ciHash2(i + float2(1.0, 0.0));
                float n01 = ciHash2(i + float2(0.0, 1.0));
                float n11 = ciHash2(i + float2(1.0, 1.0));
                return lerp(lerp(n00, n10, f.x), lerp(n01, n11, f.x), f.y);
            }

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float2 uv = i.uv;
                float2 texel = _CuScreenSize.zw;

                // 上岸后挂在镜头上的水珠：照 1.0.2 的 Shader_Graphs_BonusPass.glsl 复刻。
                // 屏幕按宽高比切 10x10 格，每格里一颗随机圆心的小球；滴半径 = 0.30 *
                // _DropletAmount，滴内把画面做小半径折射糊（12 抽样），并按 _DropletColor
                // 做乘法染色。以前是自己编的"色片 + 0.85 混合"，才会铺出满屏浅蓝方块。
                float2 suv = uv;
                float2 drad = uv * 2.0 - 1.0;
                float rr = length(drad);
                float drop = 0.0;
                float3 dropTint = _DropletColor.rgb;
                if (_DropletAmount > 0.002)
                {
                    // 原版第一步：拿 dropletdistort 噪声图把 uv 拉歪一成，再乘宽高比、加随机偏移、
                    // 切 10x10 格做 voronoi。上一版漏了这张扰动图，水珠就成了一排排规整的圆点/方块。
                    float dtex = tex2D(_SampleTexture2D_9ff60a9ed66a4839992ec5a55556a386_Texture_1_Texture2D, uv).x;
                    float2 p = (uv + dtex * 0.1) * float2(1.0, _ScreenParams.y / max(_ScreenParams.x, 1.0)) + _DropletNoise;
                    p *= 10.0;
                    float2 cell = floor(p);
                    float2 f = frac(p);
                    float bestd = 9.0;
                    for (int oy = -1; oy <= 1; oy++)
                    {
                        for (int ox = -1; ox <= 1; ox++)
                        {
                            float2 off = float2(ox, oy);
                            // 原版：每格哈希经 sin/cos 映到格内，再与格内坐标做向量取最短距离
                            float2 pt = 0.5 + 0.5 * cuDropHash(cell + off);
                            bestd = min(bestd, length(f - (off + pt)));
                        }
                    }
                    // mask = 1 - bestd，门槛 1 - _DropletAmount*0.30，再 (x-门槛)*6.667 → smoothstep → *0.77
                    // 门槛与振幅在原版（0.30 / 6.667 / 0.77）基础上按实机观感放宽：
                    // 半径 0.45 格让珠子互相连成一片水膜、边缘给 5.0 更软；
                    // 振幅压到 0.55，水膜铺得开但更透，不至于糊住视野。
                    float thr = 1.0 - saturate(_DropletAmount) * 0.45;
                    drop = saturate((1.0 - bestd - thr) * 5.0);
                    drop = drop * drop * (3.0 - 2.0 * drop) * 0.55;
                }

                // 模糊半径：意识模糊 / 泡水 / 水珠 三者取最大（原版 clamp(_BlurIntensity*r-0.1)）
                float rad = saturate(max(max(_BlurIntensity * rr - 0.1, _WaterAmount), drop));
                float3 c;
                if (rad < 0.004)
                {
                    c = tex2D(_MainTex, suv).rgb;
                }
                else
                {
                    // 原版：16 个偏移各乘 rad 后取样，整体乘 0.0625（16 分之一）平均。
                    // 上一版是 12 抽样、半径 0.015 的自创近似，滴内折射既小又糊不出来。
                    float r = rad;
                    c  = tex2D(_MainTex, suv + float2( 0.01500,  0.00000) * r).rgb;
                    c += tex2D(_MainTex, suv + float2( 0.02121,  0.02121) * r).rgb;
                    c += tex2D(_MainTex, suv + float2( 0.00000,  0.01500) * r).rgb;
                    c += tex2D(_MainTex, suv + float2( 0.01061,  0.01061) * r).rgb;
                    c += tex2D(_MainTex, suv + float2(-0.02121,  0.02121) * r).rgb;
                    c += tex2D(_MainTex, suv + float2(-0.01500,  0.00000) * r).rgb;
                    c += tex2D(_MainTex, suv + float2(-0.02121, -0.02121) * r).rgb;
                    c += tex2D(_MainTex, suv + float2( 0.00000, -0.01500) * r).rgb;
                    c += tex2D(_MainTex, suv + float2( 0.02121, -0.02121) * r).rgb;
                    c += tex2D(_MainTex, suv + float2( 0.00750,  0.00000) * r).rgb;
                    c += tex2D(_MainTex, suv + float2( 0.00000,  0.00750) * r).rgb;
                    c += tex2D(_MainTex, suv + float2(-0.01061,  0.01061) * r).rgb;
                    c += tex2D(_MainTex, suv + float2(-0.01061, -0.01061) * r).rgb;
                    c += tex2D(_MainTex, suv + float2(-0.00750,  0.00750) * r).rgb;
                    c += tex2D(_MainTex, suv + float2( 0.00000, -0.00750) * r).rgb;
                    c += tex2D(_MainTex, suv + float2( 0.01061, -0.01061) * r).rgb;
                    c *= 0.0625;
                }

                // 眩晕（_Insanity）：绕屏幕中心正反取样取平均，只压四周 (rr-0.4)*1.35
                if (_Insanity > 0.002)
                {
                    float t = _Time.y * 4.0;
                    float2 dir = float2(sin(t), cos(t + 3.14159265));
                    float2 off = dir * _Insanity * 0.015;
                    float3 ip = (tex2D(_MainTex, suv + off).rgb + tex2D(_MainTex, suv - off).rgb) * 0.5;
                    c = lerp(c, ip, saturate((rr - 0.4) * 1.35));
                }

                // 饥饿（_HungerIntensity）：原版是一圈随时间从中心向外扫的暗红染色
                //   h = saturate((半径 - t*0.2) * 饥饿)；染色 = h*(h*A + B)
                // 以前写成"四周压暗"，根本不是这一层。
                if (_HungerIntensity > 0.001)
                {
                    float h = saturate((rr - _Time.y * 0.2) * saturate(_HungerIntensity));
                    float3 stain = h * float3(-0.1084295, 0.0011849, -0.0183652) + float3(0.2140411, 0.0250862, 0.0344136);
                    stain *= h;
                    c = lerp(c, stain, h);
                }

                // 滴内染色：乘法混 _DropletColor（水=微青、石油压黑、荧光藻偏绿）
                if (drop > 0.001)
                {
                    c = lerp(c, c * dropTint, drop);
                }

                // 生病（_SicknessAmount）：原版最后的"幻景色散"——一团随时间漂的噪声场
                // 算出长度 len，再给三个通道不同的位移 (0.0430/0.0197/0.0696)，
                // 整体乘 (len-0.5)*sickness*5。以前写成"偏绿发灰"，也不是这一层。
                if (_SicknessAmount > 0.001)
                {
                    float2 sd = drad * _SicknessAmount;
                    float2 qb = uv + _Time.y * 0.03;
                    float bub = 0.5 * ciNoise2(qb * 8.65) + 0.25 * ciNoise2(qb * 34.6) + 0.125 * ciNoise2(qb * 17.3);
                    float2 q = sd + 0.8 * (bub - 0.5);
                    float ln = length(q);
                    float3 fringe = abs(ln * float3(0.0429802, 0.0196905, 0.0695575) - c) - c;
                    c += ((ln - 0.5) * _SicknessAmount * 5.0) * fringe;
                }
                return fixed4(saturate(c), 1.0);
            }
            ENDCG
        }
    }
    Fallback Off
}
'''

SH_ABER = r'''Shader "%(NAME)s"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _SampleTexture2D_c1edee9629f647b689c61d0d9fbc9b3c_Texture_1_Texture2D ("Distort Noise", 2D) = "gray" {}
        _Intensity ("Intensity", Float) = 0
        _Distort ("Distort", Float) = 0
        _FlipScreen ("Flip", Float) = 0
        _EnableExternalAlpha ("External Alpha", Float) = 0
        _Color ("Color", Color) = (1,1,1,1)
        _Flip ("Flip", Color) = (1,1,1,1)
        _RendererColor ("Renderer Color", Color) = (1,1,1,1)
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            sampler2D _MainTex;
            sampler2D _SampleTexture2D_c1edee9629f647b689c61d0d9fbc9b3c_Texture_1_Texture2D;
            float _Intensity, _Distort, _FlipScreen, _EnableExternalAlpha;

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                // 逐句还原 1.0.2 安卓包 Shader Graphs/AberrationShader：
                //   n        = 噪声图.r
                //   off      = (uv*2-1) * n * _Distort      // 径向缩放，越靠边越被拉，痛起来整屏"呼吸/发飘"
                //   u0       = uv + off
                //   蓝       = u0 + ( +0.075*c.x, -0.075*c.y )  c = (uv*2-1)*n*_Intensity
                //   红       = u0 + ( 0,        +0.1*c.y )
                //   绿       = u0 + ( -0.075*c.x, -0.075*c.y )
                // 以前这里是自己编的"三项色散、k=|I|*0.02+|D|*0.06"，方向和量级都不对，疼起来只是轻微偏色。
                float3 n3 = tex2D(_SampleTexture2D_c1edee9629f647b689c61d0d9fbc9b3c_Texture_1_Texture2D, i.uv).xxx;
                float nz = n3.x;
                if (abs(_Intensity) < 0.0005 && abs(_Distort) < 0.0005) return tex2D(_MainTex, i.uv);

                float2 cc = i.uv * 2.0 - 1.0;
                float2 u0 = i.uv + cc * (nz * _Distort);
                float2 cI = cc * (nz * _Intensity);

                float2 uvB = u0 + float2( cI.x * 0.075, -cI.y * 0.075);
                float2 uvR = u0 + float2( 0.0,           cI.y * 0.1);
                float2 uvG = u0 + float2(-cI.x * 0.075, -cI.y * 0.075);

                // 左右翻转照原版放在采样这一层：uv' = uv*(1-2f) + f
                float2 flipMul  = float2(1.0 - 2.0 * _FlipScreen, 1.0);
                float2 flipAdd  = float2(_FlipScreen, 0.0);

                fixed4 c;
                c.r = tex2D(_MainTex, uvR * flipMul + flipAdd).r;
                c.g = tex2D(_MainTex, uvG * flipMul + flipAdd).g;
                c.b = tex2D(_MainTex, uvB * flipMul + flipAdd).b;
                c.a = 1.0;
                return c;
            }
            ENDCG
        }
    }
    Fallback Off
}
'''

# 水面模板已并入上面的液体族（SH_WATER 只是 SH_LIQ_WATER 的别名）。

SH_FOG = r'''Shader "%(NAME)s"
{
    // 复刻 1.0.2 安卓包 Shader Graphs/FogShader（从 hlslcc GLSL 逐句还原）：
    //   1) 用 _CameraInvVP 把屏幕 uv 反投影成世界 xy（原版 hlslcc_mtx4x4unity_MatrixInvVP 那一段），
    //      所以离玩家的距离是"每像素"算出来的，天然是以玩家为中心的径向范围；
    //   2) d = length(world.xy - _PlayerPos.xy)，_PlayerPos 由 PlayerCamera 每帧 SetVector 写入；
    //   3) a = noise*0.5 + (d*0.1 - 1.4)*0.45，再 max(a, d*0.01)、max(a, 0.2)、min(a, 1)；
    //   4) 颜色固定 0.47255 灰，最后乘顶点色（sprite color 的 alpha 就是 SetFog 的雾浓度）。
    // 之前那版用顶点世界坐标算距离：雾片是整张世界大小，屏幕边缘 d 直接几十上百，
    // 于是 d*0.1-1.4 顶满 → 整屏一片白。改成逐像素反投影后就回到"角色周围薄、远处厚"。
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _RendererColor ("Renderer Color", Color) = (1,1,1,1)
        _PlayerPos ("Player Pos", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct appdata_t { float4 vertex : POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; };
            struct v2f
            {
                float4 pos       : SV_POSITION;
                float4 color     : COLOR;
                float2 uv        : TEXCOORD0;
                float4 screenPos : TEXCOORD1;
            };

            sampler2D _MainTex;
            fixed4 _Color, _RendererColor;
            float4 _PlayerPos;
            float4x4 unity_MatrixInvVP;

            v2f vert (appdata_t v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.screenPos = ComputeScreenPos(o.pos);
                o.color = v.color * _Color * _RendererColor;
                return o;
            }

            float hash21 (float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float vnoise (float2 p)
            {
                float2 ip = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                float a = hash21(ip);
                float b = hash21(ip + float2(1.0, 0.0));
                float c = hash21(ip + float2(0.0, 1.0));
                float d = hash21(ip + float2(1.0, 1.0));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float2 suv = i.screenPos.xy / max(i.screenPos.w, 1e-5);
                if (_ProjectionParams.x < 0.0) suv.y = 1.0 - suv.y;

                float aspect = max(_ScreenParams.x, 1.0) / max(_ScreenParams.y, 1.0);
                float2 nuv = float2(suv.x, suv.y / aspect)
                           + _WorldSpaceCameraPos.xy * 0.005
                           + float2(_Time.x * 0.05, 0.0);
                float n = (vnoise(nuv * 20.7) + vnoise(nuv * 10.35 + 7.3)) * 0.5;

                // 逐像素反投影到世界坐标，再算到玩家的距离（原版就是这一步决定"雾以角色为中心")
                float2 ndc = suv * 2.0 - 1.0;
                float4 wp = mul(unity_MatrixInvVP, float4(ndc, 0.0, 1.0));
                float2 wxy = wp.xy / (abs(wp.w) < 1e-5 ? 1.0 : wp.w);

                float2 pp = _PlayerPos.xy;
                if (dot(pp, pp) < 1e-4) pp = _WorldSpaceCameraPos.xy;

                float d = distance(wxy, pp);
                float a = 0.45 * (d * 0.1 - 1.4) + n * 0.5;
                a = max(a, d * 0.01);
                a = max(a, 0.2);
                a = min(a, 1.0);

                fixed4 c = fixed4(0.472552717, 0.472552717, 0.472552717, a);
                return c * i.color;
            }
            ENDCG
        }
    }
    Fallback Off
}'''

SH_LIT = r'''Shader "%(NAME)s"
{
    // 复刻 1.0.2 安卓包 Shader Graphs/HumanShader、Limb 的 Universal2D 受光通道。
    // 原版 albedo 只用 0.8*噪声，颜色全部来自 Light2D 光照图；alpha 取精灵 A。
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _RendererColor ("Renderer Color", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" "CanUseSpriteAtlas"="True" }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_local USE_SHAPE_LIGHT_TYPE_0 USE_SHAPE_LIGHT_TYPE_1 USE_SHAPE_LIGHT_TYPE_2 USE_SHAPE_LIGHT_TYPE_3
            #include "UnityCG.cginc"

            struct appdata_t { float4 vertex : POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; float4 screenPos : TEXCOORD1; };

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            fixed4 _Color, _RendererColor;

            // Light2D 全局数据（Renderer2D 每帧刷）
            float  _UseSceneLighting;
            float  _HDREmulationScale;
#ifdef USE_SHAPE_LIGHT_TYPE_0
            sampler2D _ShapeLightTexture0; float2 _ShapeLightBlendFactors0; float4 _ShapeLightMaskFilter0; float4 _ShapeLightInvertedFilter0;
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_1
            sampler2D _ShapeLightTexture1; float2 _ShapeLightBlendFactors1; float4 _ShapeLightMaskFilter1; float4 _ShapeLightInvertedFilter1;
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_2
            sampler2D _ShapeLightTexture2; float2 _ShapeLightBlendFactors2; float4 _ShapeLightMaskFilter2; float4 _ShapeLightInvertedFilter2;
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_3
            sampler2D _ShapeLightTexture3; float2 _ShapeLightBlendFactors3; float4 _ShapeLightMaskFilter3; float4 _ShapeLightInvertedFilter3;
#endif

            v2f vert (appdata_t v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color * _Color * _RendererColor;
                o.screenPos = ComputeScreenPos(o.pos);
                return o;
            }

            // 原版逐字：frac(sin(dot(uv + t, (12.9898, 78.233))) * 43758.5469)
            float hashNoise (float2 uv, float t)
            {
                float2 p = uv + t;
                return frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5469);
            }

            void AccumLight (sampler2D tex, float2 suv, float2 blend, float4 mask, float4 inv,
                             inout float3 addv, inout float3 mulv)
            {
                float3 L = tex2D(tex, suv).rgb;
                if (dot(mask, mask) != 0.0) L *= dot(float4(1,1,1,1) - inv, mask);
                addv += L * blend.x;
                mulv += L * blend.y;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float2 suv = i.screenPos.xy / max(i.screenPos.w, 1e-5);

                // albedo = 0.8 * 噪声（原版根本不采 _MainTex 的 RGB）
                float3 alb = (0.8 * hashNoise(i.uv, _Time.y)).xxx * i.color.rgb;
                float  a   = tex2D(_MainTex, i.uv).w * i.color.a;
                if (a <= 0.0001) discard;

                float3 addv = 0, mulv = 0;
#ifdef USE_SHAPE_LIGHT_TYPE_0
                AccumLight(_ShapeLightTexture0, suv, _ShapeLightBlendFactors0, _ShapeLightMaskFilter0, _ShapeLightInvertedFilter0, addv, mulv);
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_1
                AccumLight(_ShapeLightTexture1, suv, _ShapeLightBlendFactors1, _ShapeLightMaskFilter1, _ShapeLightInvertedFilter1, addv, mulv);
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_2
                AccumLight(_ShapeLightTexture2, suv, _ShapeLightBlendFactors2, _ShapeLightMaskFilter2, _ShapeLightInvertedFilter2, addv, mulv);
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_3
                AccumLight(_ShapeLightTexture3, suv, _ShapeLightBlendFactors3, _ShapeLightMaskFilter3, _ShapeLightInvertedFilter3, addv, mulv);
#endif
#if !defined(USE_SHAPE_LIGHT_TYPE_0) && !defined(USE_SHAPE_LIGHT_TYPE_1) && !defined(USE_SHAPE_LIGHT_TYPE_2) && !defined(USE_SHAPE_LIGHT_TYPE_3)
                addv = 1.0;      // 没有混合样式数据时按全局白光，避免整片变黑
#endif

                // 原版：out = alb + useScene * (HDR*(addv*alb + mulv) - alb)
                float3 lit = _HDREmulationScale * (addv * alb + mulv) - alb;
                float3 col = alb + lit * _UseSceneLighting;

                return fixed4(max(col, 0.0), a);
            }
            ENDCG
        }
    }
    Fallback Off
}
'''

SH_LIMB = r'''Shader "%(NAME)s"
{
    // 复刻 1.0.2 安卓包 Shader Graphs/Limb。原版是"美术图 + 一整套随运行状态变化的叠加层"：
    //   _Wetness 湿身（uv 沿 v 推 0.4 + 提亮）、_BloodOverlay 血迹（按 uv.y 高度渐显）、
    //   _Dirtyness/_SnowAmount 脏污与积雪（用材质里的遮罩贴图 lerp）、
    //   _SkinDamage 皮肤破裂（噪声阈值以上换成 _BloodLight/_BloodDark 肉色）、
    //   _InfectionPercent 感染、_Pain 疼痛（时间滚动的噪点往红里推）、_MuscleDamage 肌肉损伤。
    // 之前只做了"美术图 + 受光"，所以刚开局看着正常，玩久了受伤/脏了/湿了就对不上。
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _OverlayTex ("Overlay Texture", 2D) = "white" {}
        _OverlayVis ("Overlay Visibility", Float) = 0
        _Wetness ("Wetness", Float) = 0
        _Dirtyness ("Dirtyness", Float) = 0
        _BloodOverlay ("Blood Overlay", Float) = 0
        _SnowAmount ("Snow Amount", Float) = 0
        _SkinDamage ("Skin Damage", Float) = 0
        _MuscleDamage ("Muscle Damage", Float) = 0
        _InfectionPercent ("Infection Percent", Float) = 0
        _Pain ("Pain", Float) = 0
        _RandomSeed ("Random Seed", Float) = 0
        _BloodDark ("Blood Dark", Color) = (0.7255,0.4449,0.0706,1)
        _BloodLight ("Blood Light", Color) = (1,0.8578,0,1)
        _Color ("Tint", Color) = (1,1,1,1)
        _RendererColor ("Renderer Color", Color) = (1,1,1,1)
        _SampleTexture2D_e790f639f30e4348add2107bda1c0181_Texture_1_Texture2D ("Wet Mask", 2D) = "black" {}
        _SampleTexture2D_722a3646334c45d58299ef3dd9fd21be_Texture_1_Texture2D ("Blood Tex", 2D) = "black" {}
        _SampleTexture2D_7c98fa358cda470586a331202c5ca577_Texture_1_Texture2D ("Pain Tex", 2D) = "black" {}
        _SampleTexture2D_b18c07c6f1ad40fbb83aa524debfc19c_Texture_1_Texture2D ("Dirt Mask", 2D) = "gray" {}
        _SampleTexture2D_2b1c14afc7804182bca65b5e1d40c654_Texture_1_Texture2D ("Wet Shine", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" "CanUseSpriteAtlas"="True" }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_local USE_SHAPE_LIGHT_TYPE_0 USE_SHAPE_LIGHT_TYPE_1 USE_SHAPE_LIGHT_TYPE_2 USE_SHAPE_LIGHT_TYPE_3
            #include "UnityCG.cginc"

            struct appdata_t { float4 vertex : POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; float4 screenPos : TEXCOORD1; };

            sampler2D _MainTex;
            sampler2D _OverlayTex;
            float _OverlayVis;
            float _Wetness;
            float _Dirtyness;
            float _BloodOverlay;
            float _SnowAmount;
            float _SkinDamage;
            float _MuscleDamage;
            float _InfectionPercent;
            float _Pain;
            float _RandomSeed;
            float4 _BloodDark;
            float4 _BloodLight;
            fixed4 _Color, _RendererColor;
            sampler2D _SampleTexture2D_e790f639f30e4348add2107bda1c0181_Texture_1_Texture2D;
            sampler2D _SampleTexture2D_722a3646334c45d58299ef3dd9fd21be_Texture_1_Texture2D;
            sampler2D _SampleTexture2D_7c98fa358cda470586a331202c5ca577_Texture_1_Texture2D;
            sampler2D _SampleTexture2D_b18c07c6f1ad40fbb83aa524debfc19c_Texture_1_Texture2D;
            sampler2D _SampleTexture2D_2b1c14afc7804182bca65b5e1d40c654_Texture_1_Texture2D;

            float  _UseSceneLighting;
            float  _HDREmulationScale;
#ifdef USE_SHAPE_LIGHT_TYPE_0
            sampler2D _ShapeLightTexture0; float2 _ShapeLightBlendFactors0; float4 _ShapeLightMaskFilter0; float4 _ShapeLightInvertedFilter0;
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_1
            sampler2D _ShapeLightTexture1; float2 _ShapeLightBlendFactors1; float4 _ShapeLightMaskFilter1; float4 _ShapeLightInvertedFilter1;
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_2
            sampler2D _ShapeLightTexture2; float2 _ShapeLightBlendFactors2; float4 _ShapeLightMaskFilter2; float4 _ShapeLightInvertedFilter2;
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_3
            sampler2D _ShapeLightTexture3; float2 _ShapeLightBlendFactors3; float4 _ShapeLightMaskFilter3; float4 _ShapeLightInvertedFilter3;
#endif

            float Hash21 (float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float ValueNoise (float2 p)
            {
                float2 ip = floor(p);
                float2 fp = frac(p);
                float2 u = fp * fp * (3.0 - 2.0 * fp);
                float a = Hash21(ip);
                float b = Hash21(ip + float2(1, 0));
                float c = Hash21(ip + float2(0, 1));
                float d = Hash21(ip + float2(1, 1));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            v2f vert (appdata_t v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color * _Color * _RendererColor;
                o.screenPos = ComputeScreenPos(o.pos);
                return o;
            }

            void AccumLight (sampler2D tex, float2 suv, float2 blend, float4 mask, float4 inv,
                             inout float3 addv, inout float3 mulv)
            {
                float3 L = tex2D(tex, suv).rgb;
                if (dot(mask, mask) != 0.0) L *= dot(float4(1,1,1,1) - inv, mask);
                addv += L * blend.x;
                mulv += L * blend.y;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float2 suv = i.screenPos.xy / max(i.screenPos.w, 1e-5);

                // 湿身：原版拿一张遮罩贴图的 x 推 uv 的 v 轴（*0.4）
                float2 uv = i.uv;
                float wetMask = tex2D(_SampleTexture2D_e790f639f30e4348add2107bda1c0181_Texture_1_Texture2D, uv).x;
                uv.y += wetMask * _Wetness * 0.4;

                float4 art = tex2D(_MainTex, uv);
                float3 alb = art.rgb;
                alb = lerp(alb, tex2D(_OverlayTex, i.uv).rgb, saturate(_OverlayVis));
                float a = art.a * i.color.a;
                if (a <= 0.0001) discard;

                // 皮肤破裂：噪声阈值以上的像素换成肉色（_BloodLight → _BloodDark）。
                // 门槛严格按原版 GLSL：threshold = 1 - _SkinDamage*0.005。
                // 注意噪声必须是 [0,1) 的平滑值噪声，不能先 saturate 到 1.0 再判 ——
                // 之前写成 saturate(noise*1.4)，满耐久的角色也有近三成像素等于 1.0，
                // 于是全身随机冒出黄白斑，就是实机上看到的那身"多出来的东西"。
                float sn = ValueNoise(i.uv * 22.0 + _RandomSeed);
                float snTh = 1.0 - _SkinDamage * 0.005;
                if (sn >= snTh)
                {
                    float t = saturate((sn - snTh) / max(1.0 - snTh, 1e-4));
                    t = t * t * (3.0 - 2.0 * t);
                    alb = lerp(_BloodLight.rgb, _BloodDark.rgb, t);
                }

                // 血迹：按 uv.y 从上往下渐显（_BloodOverlay 越大覆盖越高）
                float4 bt = tex2D(_SampleTexture2D_722a3646334c45d58299ef3dd9fd21be_Texture_1_Texture2D, i.uv);
                float bf = saturate((i.uv.y - (1.0 - _BloodOverlay)) * 6.6667);
                bf = bf * bf * (3.0 - 2.0 * bf);
                alb = lerp(alb, bt.rgb, bt.a * bf);

                // 湿身提亮
                float ws = tex2D(_SampleTexture2D_2b1c14afc7804182bca65b5e1d40c654_Texture_1_Texture2D, i.uv).x * _Wetness;
                alb = alb * (1.0 - _Wetness * 0.5) + ws * 0.2;

                // 脏污/积雪：用材质里的遮罩贴图 lerp 到"压暗" / "提亮"的目标色
                float dm = saturate(tex2D(_SampleTexture2D_b18c07c6f1ad40fbb83aa524debfc19c_Texture_1_Texture2D, i.uv).x);
                dm = dm * dm * (3.0 - 2.0 * dm);
                float3 dirtyTarget = 1.0 - _Dirtyness * float3(0.856, 0.923, 0.953) + _SnowAmount * 0.5;
                alb = lerp(alb, dirtyTarget * 0.5 + alb * 0.5, dm * saturate(_Dirtyness + _SnowAmount));

                // 疼痛：时间滚动的噪点把颜色往红里推
                float2 puv = i.uv + _Time.xx * 5.0;
                float3 pn = tex2D(_SampleTexture2D_7c98fa358cda470586a331202c5ca577_Texture_1_Texture2D, puv).rgb * saturate(_Pain);
                alb = alb + pn * (float3(1, 0, 0) - alb);

                alb *= i.color.rgb;

                float3 addv = 0, mulv = 0;
#ifdef USE_SHAPE_LIGHT_TYPE_0
                AccumLight(_ShapeLightTexture0, suv, _ShapeLightBlendFactors0, _ShapeLightMaskFilter0, _ShapeLightInvertedFilter0, addv, mulv);
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_1
                AccumLight(_ShapeLightTexture1, suv, _ShapeLightBlendFactors1, _ShapeLightMaskFilter1, _ShapeLightInvertedFilter1, addv, mulv);
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_2
                AccumLight(_ShapeLightTexture2, suv, _ShapeLightBlendFactors2, _ShapeLightMaskFilter2, _ShapeLightInvertedFilter2, addv, mulv);
#endif
#ifdef USE_SHAPE_LIGHT_TYPE_3
                AccumLight(_ShapeLightTexture3, suv, _ShapeLightBlendFactors3, _ShapeLightMaskFilter3, _ShapeLightInvertedFilter3, addv, mulv);
#endif
#if !defined(USE_SHAPE_LIGHT_TYPE_0) && !defined(USE_SHAPE_LIGHT_TYPE_1) && !defined(USE_SHAPE_LIGHT_TYPE_2) && !defined(USE_SHAPE_LIGHT_TYPE_3)
                addv = 1.0;
#endif

                float3 lit = _HDREmulationScale * (addv * alb + mulv) - alb;
                float3 col = alb + lit * _UseSceneLighting;

                return fixed4(max(col, 0.0), a);
            }
            ENDCG
        }
    }
    Fallback Off
}
'''

SH_WALLHOLE = r'''Shader "%(NAME)s"
{
    // 复刻 1.0.2 安卓包 Shader Graphs/WallHole（洞壁上的"洞/窗"）。
    // 原版完全不采光图（UnityPerMaterial 只有 _MainTex/_RainTex/_Ground/_TopColor/_GroundColor/_RainIntensity），
    // 而是用屏幕坐标画一条 地面色→顶色 的竖向渐变，叠三层值噪声、_Ground 贴图、_RainTex 提亮，
    // 最后按到中心的距离把中心提成白芯。_MainTex 的 A 只当洞口遮罩（0 就丢弃）。
    // 之前这批名字被兜底成 SH_BLANK（返回透明），所以洞里什么都没有。
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Ground ("Ground Texture", 2D) = "white" {}
        _RainTex ("Rain Texture", 2D) = "white" {}
        _TopColor ("Top Color", Color) = (0.3301,0.5943,0.3168,0)
        _GroundColor ("Ground Color", Color) = (0.1132,0.0967,0.0967,0)
        _RainIntensity ("Rain Intensity", Range(0,1)) = 0
        _Color ("Tint", Color) = (1,1,1,1)
        _RendererColor ("Renderer Color", Color) = (1,1,1,1)
    }
    SubShader
    {
        // 原版导出的标签是 RenderType=Opaque：靠 _MainTex 的 A 做 discard 裁切、并且写深度。
        // 之前按半透精灵写成 Transparent + ZWrite Off，这张"背景板"就排到透明队列最后画，
        // 直接压到地形/人物前面把整屏糊住（层 10 那片暗红石纹就是这么来的）。
        Tags { "Queue"="Geometry" "IgnoreProjector"="True" "RenderType"="Opaque" "PreviewType"="Plane" }
        Cull Off
        Lighting Off
        // 只挪到 Geometry 队列（不透明 pass 先画），但不写深度：它是一张整屏背景板，
        // 写深度反而可能把后面的东西咬掉。地形是透明队列，后画天然盖在它上面。
        ZWrite Off
        Blend Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct appdata_t { float4 vertex : POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; fixed4 color : COLOR; float2 uv : TEXCOORD0; float4 screenPos : TEXCOORD1; };

            sampler2D _MainTex;
            sampler2D _Ground;
            sampler2D _RainTex;
            float4 _TopColor;
            float4 _GroundColor;
            float _RainIntensity;
            fixed4 _Color;
            fixed4 _RendererColor;

            float Hash21 (float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float ValueNoise (float2 p)
            {
                float2 ip = floor(p);
                float2 fp = frac(p);
                float2 u = fp * fp * (3.0 - 2.0 * fp);
                float a = Hash21(ip);
                float b = Hash21(ip + float2(1, 0));
                float c = Hash21(ip + float2(0, 1));
                float d = Hash21(ip + float2(1, 1));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            v2f vert (appdata_t v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color * _Color * _RendererColor;
                o.screenPos = ComputeScreenPos(o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float4 art = tex2D(_MainTex, i.uv);
                if (art.a <= 0.0001) discard;

                float2 suv = i.screenPos.xy / max(i.screenPos.w, 1e-5);

                // 竖向渐变：x = 1-屏幕y，g = x*x，_GroundColor（下）→ _TopColor（上）
                float g = 1.0 - suv.y;
                g = g * g;
                float3 grad = lerp(_GroundColor.rgb, _TopColor.rgb, g);

                // 三层值噪声，频率 37.5/18.75/9.375，纵向随时间极慢滚动（原版 _Time*0.01）
                float ty = suv.y + _Time.y * 0.01;
                float n1 = ValueNoise(float2(suv.x * 37.5, ty * 37.5));
                float n2 = ValueNoise(float2(suv.x * 18.75, ty * 18.75));
                float n3 = ValueNoise(float2(suv.x * 9.375, ty * 9.375));
                float n = n1 * 0.125 + n2 * 0.25 + n3 * 0.5;
                n = n * 0.64 - 0.2176;
                n = n * 1.25 + 0.2176;
                float3 col = grad + n * g;

                // _Ground 贴图：原版拿它的 A 通道当插值权重
                float4 gtex = tex2D(_Ground, suv);
                col = lerp(col, gtex.rgb, gtex.a);

                // 雨：原版 col/(1-rain) 提亮
                float rain = tex2D(_RainTex, suv * 4.0).a;
                rain = clamp(rain, 0.000001, 0.999);
                col = col + _RainIntensity * (col / (1.0 - rain) - col);

                // 中心白芯：越靠洞中心越亮，边缘回到本色
                float aspect = _ScreenParams.x / max(_ScreenParams.y, 1.0);
                float2 pp = (suv * 2.0 - 1.0) * float2(aspect, 1.0) + float2(0.7, -0.5);
                float d = sqrt(dot(pp, pp));
                float s = saturate(d * 20.0);
                s = s * s * (3.0 - 2.0 * s);
                col = lerp(float3(1, 1, 1), col, s);

                return fixed4(max(col, 0.0) * i.color.rgb, i.color.a);
            }
            ENDCG
        }
    }
    Fallback Off
}
'''

SH_SDF = r'''Shader "%(NAME)s"
{
    Properties
    {
        _MainTex ("Font Atlas", 2D) = "white" {}
        _FaceColor ("Face Color", Color) = (1,1,1,1)
        _FaceDilate ("Face Dilate", Range(-1,1)) = 0
        _OutlineColor ("Outline Color", Color) = (0,0,0,1)
        _OutlineWidth ("Outline Thickness", Range(0,1)) = 0
        _OutlineSoftness ("Outline Softness", Range(0,1)) = 0
        _GradientScale ("Gradient Scale", Float) = 5
        _TextureWidth ("Texture Width", Float) = 512
        _TextureHeight ("Texture Height", Float) = 512
        _ScaleX ("Scale X", Float) = 1
        _ScaleY ("Scale Y", Float) = 1
        _Sharpness ("Sharpness", Range(-1,1)) = 0
        _PerspectiveFilter ("Perspective Filter", Range(0,1)) = 0.875
        _ClipRect ("Clip Rect", Vector) = (-32767,-32767,32767,32767)
        _MaskSoftnessX ("Mask Softness X", Float) = 0
        _MaskSoftnessY ("Mask Softness Y", Float) = 0
        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
        // 下面这些是原 TMP 材质序列化、但我们重写的 shader 没声明的属性，
        // 缺一个 Unity 就在运行时报一条 "doesn't have a float or range property"，
        // 列出来只为静默告警、材质能正常绑定，fragment 里不参与计算。
        _WeightNormal ("Weight Normal", Range(0,1)) = 0
        _WeightBold ("Weight Bold", Range(0,1)) = 0.75
        _Bevel ("Bevel", Range(0,1)) = 0
        _BevelWidth ("Bevel Width", Range(0,1)) = 0
        _BevelRoundness ("Bevel Roundness", Range(0,1)) = 0
        _BevelClamp ("Bevel Clamp", Float) = 0
        _BevelOffset ("Bevel Offset", Float) = 0
        _GlowPower ("Glow Power", Range(0,1)) = 0.75
        _GlowOffset ("Glow Offset", Range(-1,1)) = 0
        _GlowInner ("Glow Inner", Range(0,1)) = 0.05
        _GlowOuter ("Glow Outer", Range(0,1)) = 0.05
        _GlowColor ("Glow Color", Color) = (0,1,0,0.5)
        _UnderlayColor ("Underlay Color", Color) = (0,0,0,0.5)
        _UnderlayDilate ("Underlay Dilate", Range(0,1)) = 0
        _UnderlaySoftness ("Underlay Softness", Range(0,1)) = 0
        _UnderlayOffsetX ("Underlay Offset X", Float) = 0
        _UnderlayOffsetY ("Underlay Offset Y", Float) = 0
        _FaceUVSpeedX ("Face UV Speed X", Float) = 0
        _FaceUVSpeedY ("Face UV Speed Y", Float) = 0
        _OutlineUVSpeedX ("Outline UV Speed X", Float) = 0
        _OutlineUVSpeedY ("Outline UV Speed Y", Float) = 0
        _VertexOffsetX ("Vertex Offset X", Float) = 0
        _VertexOffsetY ("Vertex Offset Y", Float) = 0
        _ScaleRatioA ("Scale Ratio A", Float) = 1
        _ScaleRatioB ("Scale Ratio B", Float) = 1
        _ScaleRatioC ("Scale Ratio C", Float) = 1
        _ShaderFlags ("Shader Flags", Float) = 0
        _EnvMatrixRotation ("Env Matrix Rotation", Vector) = (0,0,0,0)
        _MaskCoord ("Mask Coord", Vector) = (0,0,32767,32767)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" "CanUseSpriteAtlas"="True" }
        Cull Off
        Lighting Off
        ZWrite Off
        ZTest LEqual
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct appdata_t
            {
                float4 vertex : POSITION;
                float4 color  : COLOR;
                float2 uv     : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos   : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv    : TEXCOORD0;
            };

            sampler2D _MainTex;
            fixed4 _FaceColor;
            fixed4 _OutlineColor;
            float _OutlineWidth;
            float _OutlineSoftness;
            float _ClipRect0;
            float4 _ClipRect;

            v2f vert (appdata_t v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                // r159：图集是真正的距离场（原版 m_AtlasRenderMode=4134 SDFAA）。
                // 编码约定：0.5=字形轮廓，1 像素距离 = 1/(2*9) 的 alpha 步进。
                // 因此 (a-0.5)*18 就是"纹理像素单位的带符号距离"。
                // 抗锯齿宽度取 fwidth：屏幕 1 像素对应多少纹理距离，字号越小它越大，
                // 天然随缩放自适应 —— 这是距离场能在大图集缩小 4 倍时仍然锐利的关键，
                // 换成固定像素宽的阈值带就又会糊（r155/r156 就是这么翻的车）。
                float d = tex2D(_MainTex, i.uv).a;
                float dist = (d - 0.5) * 18.0;
                // r160：带宽收窄到 0.45 像素、并给轮廓加一个正偏置（按 w 缩放）。
                // 原因：112px 字模在屏幕上被缩小 4~7 倍，双线性平均会把 6~14px 的笔画
                // 稀释成"灰线"，笔画越细细得越厉害（实机表现：字发虚、像空心）。
                // 偏置等于原版 TMP 的 Face Dilate：小字号自动加粗、大字号几乎不动。
                float w = max(fwidth(d) * 18.0 * 0.45, 0.35);
                float dist2 = dist + w * 0.8;
                float a = smoothstep(-w, w, dist2);
                fixed4 col = _FaceColor * i.color;
                if (_OutlineWidth > 0.001)
                {
                    float oa = saturate(0.5 + (dist2 + _OutlineWidth * 9.0) / w * 0.5);
                    col = lerp(_OutlineColor * fixed4(i.color.rgb, 1), col, a);
                    a = lerp(oa, a, a);
                    a = max(a, oa * _OutlineColor.a);
                }
                col.a *= a;
                clip(col.a - 0.003);
                return col;
            }
            ENDCG
        }
    }
    Fallback Off
}
'''

# r161：TMP 官方 TextMeshPro/Mobile/Distance Field 着色器（3.0.x 原版源码，
# 去掉 CustomEditor 与 UnityUI.cginc 仅此两处改动）。之前几轮用的是自己写的
# SDF 近似公式，问题：
#   1) 原版是预乘混合（Blend One OneMinusSrcAlpha），面颜色在顶点里已经乘过 alpha，
#      我们自己那版用 SrcAlpha 再乘一次，细笔画就被二次压暗 → "发虚、像空心"；
#   2) 原版抗锯齿带宽是顶点算出来的 scale（由字号与 _GradientScale 决定），
#      比屏空间 fwidth 更贴近 TMP 的图集约定；
#   3) 轮廓/柔和度/底衬都是在顶点里算好再插值，边缘不会来回抖。
# 直接用官方源码，一个字都不改，这才是"照原版"。
_CI_DIR = os.path.dirname(os.path.abspath(__file__))
_tmp_auth_path = os.path.join(_CI_DIR, "tmp_shader", "TMP_SDF_Mobile.txt")
SH_TMP_AUTH = open(_tmp_auth_path, encoding="utf-8").read()

SH_BITMAP = r'''Shader "%(NAME)s"
{
    Properties
    {
        _MainTex ("Font Atlas", 2D) = "white" {}
        _FaceColor ("Face Color", Color) = (1,1,1,1)
        _Color ("Color", Color) = (1,1,1,1)
        _ClipRect ("Clip Rect", Vector) = (-32767,-32767,32767,32767)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" "CanUseSpriteAtlas"="True" }
        Cull Off
        Lighting Off
        ZWrite Off
        ZTest LEqual
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct appdata_t { float4 vertex : POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; fixed4 color : COLOR; float2 uv : TEXCOORD0; };

            sampler2D _MainTex;
            fixed4 _FaceColor;
            fixed4 _Color;

            v2f vert (appdata_t v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 c = tex2D(_MainTex, i.uv);
                fixed4 col = _FaceColor * _Color * i.color;
                col.a *= c.a;
                clip(col.a - 0.003);
                return col;
            }
            ENDCG
        }
    }
    Fallback Off
}
'''

_BLIT_PASS = r'''        Pass
        {
            Name "%(PASS)s"
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"

            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            sampler2D _BlitTexture;
            float4 _BlitScaleBias;

            v2f vert (uint vid : SV_VertexID)
            {
                v2f o;
                float2 p = float2((vid << 1) & 2, vid & 2);
                o.pos = float4(p * 2 - 1, 0, 1);
                o.uv = p * _BlitScaleBias.xy + _BlitScaleBias.zw;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                return tex2D(_BlitTexture, i.uv);
            }
            ENDCG
        }
'''

# 没有任何贴图可用、又铺满整个屏幕的覆盖层：雾、雪、辐射背景、屏幕扭曲、
# 洞口遮罩、观察者滤镜、悬停滤镜。
# 它们原本的计算全在 Shader Graph 节点里，材质上连一张图都没有（_MainTex 是
# {fileID: 0}）。空贴图采样返回纯白，于是这些层把整个画面刷成一片淡色 ——
# 实机上第 9 层整屏浅蓝、第 10 层整屏灰白、第 1 层洞口被盖死，都是这一条。
# 在真实算法补回来之前，让它们什么都不画：宁可少一层氛围，也不能糊屏。
SH_BLANK = r'''Shader "%(NAME)s"
{
    Properties
    {
        _Color ("Tint", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        ZTest Always
        Cull Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 2.0
            #include "UnityCG.cginc"

            struct appdata_t
            {
                float4 vertex : POSITION;
                float4 color  : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
            };

            v2f vert (appdata_t v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                return fixed4(0, 0, 0, 0);
            }
            ENDCG
        }
    }
    Fallback Off
}
'''

SH_BLIT = r'''Shader "%(NAME)s"
{
    Properties
    {
        _BlitTexture ("Source", 2D) = "white" {}
        _BlitScaleBias ("Scale Bias", Vector) = (1,1,0,0)
        _MainTex ("Source", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always
%(PASSES)s    }
    Fallback Off
}
'''

SH_WHITE = r'''Shader "%(NAME)s"
{
    Properties { _MainTex ("Tex", 2D) = "white" {} }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Cull Off
        Lighting Off
        ZWrite Off
        ZTest Always
        Blend One Zero
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            struct appdata_t { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; };
            v2f vert (appdata_t v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); return o; }
            fixed4 frag (v2f i) : SV_Target { return fixed4(1,1,1,1); }
            ENDCG
        }
    }
    Fallback Off
}
'''

SH_ERROR = r'''Shader "%(NAME)s"
{
    Properties { _MainTex ("Tex", 2D) = "white" {} }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            struct appdata_t { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; };
            v2f vert (appdata_t v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); return o; }
            fixed4 frag (v2f i) : SV_Target { return fixed4(1,0,1,1); }
            ENDCG
        }
    }
    Fallback Off
}
'''


SH_NEUTRAL = r'''Shader "%(NAME)s"
{
    Properties { _MainTex ("Tex", 2D) = "white" {} }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Cull Off
        Lighting Off
        ZWrite Off
        ZTest Always
        // 关键：乘法混合 + 输出纯白 = 屏幕像素原样保留。
        // 2D 光照/阴影这层如果整屏覆盖，效果等价于「该 pass 不存在」，
        // 也就是最亮、最安全的兜底；绝不能是 Blend One Zero（会整屏刷白）。
        Blend DstColor Zero
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            struct appdata_t { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; };
            v2f vert (appdata_t v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); return o; }
            fixed4 frag (v2f i) : SV_Target { return fixed4(1,1,1,1); }
            ENDCG
        }
    }
    Fallback Off
}
'''


SH_HEART = r'''Shader "%(NAME)s"
{
    // 复刻 1.0.2 安卓包 Shader Graphs/BlueHeartPulseShader：
    //   环形波：以物体自身原点为圆心，半径 = _DesiredDistance（脚本按 timeSincePulsed*50 推），
    //   环宽 = _EdgeSize，alpha = clamp(1 - |d - _DesiredDistance| / _EdgeSize, 0, 1) * _Color.a * 顶点色.a
    //   颜色 = 顶点色.rgb * _Color.rgb
    // 这支以前被兜底成"全透明"，所以第 11 层的蓝心只出声、不出波纹。
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Ring Color", Color) = (0,1,1,1)
        _DesiredDistance ("Ring Radius", Float) = 0
        _EdgeSize ("Ring Width", Float) = 1
        _RendererColor ("Renderer Color", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct appdata_t { float4 vertex : POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float4 color : COLOR; float3 world : TEXCOORD0; };

            fixed4 _Color, _RendererColor;
            float _DesiredDistance;
            float _EdgeSize;

            v2f vert (appdata_t v)
            {
                v2f o;
                float3 wp = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.pos = mul(UNITY_MATRIX_VP, float4(wp, 1.0));
                o.color = v.color * _RendererColor;
                o.world = wp;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                // 注意：HLSL 里矩阵是"行主序"，[3] 取到的是第 4 行 = (0,0,0,1)，平移量被读成 0 ——
                // 这就是"波纹环永远画在世界原点、怎么挪物体都不动"的根因。
                // 原版是 GLSL，GLSL 的 m[3] 是第 4 列＝平移量，照抄到 HLSL 就错了。
                // 正确取法：_m03_m13_m23（Unity 的平移分量命名）。
                float3 center = unity_ObjectToWorld._m03_m13_m23;
                float d = distance(i.world, center);
                float ring = 1.0 - abs(d - _DesiredDistance) / max(_EdgeSize, 1e-4);
                float a = max(ring, 0.0) * _Color.a * i.color.a;
                if (a <= 0.002) discard;
                fixed3 c = i.color.rgb * _Color.rgb;
                return fixed4(max(c, 0.0), saturate(a));
            }
            ENDCG
        }
    }
    Fallback Off
}'''


SH_DAMAGE = r'''Shader "%(NAME)s"
{
    // 1.0.2 安卓包 Shader Graphs/DamageScreen 的忠实移植（sh102_spec/Shader_Graphs_DamageScreen.glsl）：
    //   1) 脑伤/失血：按 (_BrainDamage + _Bloodloss) 做 5 抽样位移模糊 + 去饱和 + 压暗
    //      （原版还带一段 HSV 色相环偏移，这里保留去饱和与压暗两支，避免整屏翻彩）
    //   2) 眼伤/瞎眼 _EyeDamage：这是一个"视野遮罩"——受伤越重，四周越黑、越灰，
    //      朝受伤那一侧（_DirectionMult 决定左右）压得更狠；_EyeDamage >= 1 时整屏近全黑。
    //      PlayerCamera 给的值：单眼瞎 = 1，双眼瞎/蒙眼 = 2（这里 clamp 到 1 → 全黑）；
    //      另外还会叠 strokeAmount * 0.7 / 100。
    //      之前这一层没实现，所以"眼睛受伤/彻底瞎了都不遮"。
    //   3) 辐射 _RadAmount：原版白点噪，逻辑照旧
    Properties
    {
        _MainTex ("Source", 2D) = "white" {}
        _BlitTexture ("Source", 2D) = "white" {}
        _RadTex ("Rad", 2D) = "white" {}
        _BrainTex ("Brain", 2D) = "white" {}
        _RadAmount ("Rad Amount", Float) = 0
        _EyeDamage ("Eye Damage", Float) = 0
        _BrainDamage ("Brain Damage", Float) = 0
        _Bloodloss ("Bloodloss", Float) = 0
        _DirectionMult ("Direction Mult", Float) = 1
        _Pos ("Pos", Vector) = (0,0,0,0)
        _CuEyeCare ("Eye Care", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            sampler2D _RadTex;
            sampler2D _BrainTex;
            float4 _RadTex_ST;
            float _RadAmount;
            float _EyeDamage, _BrainDamage, _Bloodloss, _DirectionMult;
            float4 _Pos;
            float _CuEyeCare;

            struct appdata_t { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            v2f vert (appdata_t v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float2 uv = i.uv;
                float3 src = tex2D(_MainTex, uv).rgb;

                float brain = saturate(_BrainDamage);
                float loss  = saturate(_Bloodloss);
                float eye   = saturate(_EyeDamage);

                // --- 脑伤 / 失血：原版是"方格玻璃 + 4 抽样位移模糊 + 去掉 0.2176 基底" ---
                // 这一步决定整屏的观感：先在 1/4 屏幕像素的格子里算一个棱面因子，
                // 用它把位移模糊后的像素做去饱和/过饱和，再整体压掉一层灰底。
                // 以前我只写了"模糊 + 去饱和 + 压暗"，所以全黑时是灰白雾，不是原版那层暗调。
                float3 c = src;
                if (brain > 0.0005 || loss > 0.0005)
                {
                    // 1) 屏幕 4 像素一格的棱面因子
                    float2 spx = _ScreenParams.xy * 0.25;
                    float2 u2 = uv + 0.5;
                    float2 tq = frac(u2 * spx + 0.25) - 0.5;
                    float2 fq = abs(tq) * 4.0 - 1.0;
                    float2 ddxu = ddx(u2 * spx);
                    float2 ddyu = ddy(u2 * spx);
                    float2 gg = sqrt(float2(dot(ddxu, ddxu), dot(ddyu, ddyu)));
                    float2 scl = 0.35 / max(gg, float2(1e-5, 1e-5));
                    float fade = sqrt(saturate(1.1 - max(gg.x, gg.y)));
                    scl = clamp(scl * fq, -1.0, 1.0);
                    float lattice = fade * scl.x * scl.y;
                    float kk = (lattice * 0.5 + 0.5) * brain * 2.5 + 1.0;

                    // 2) 十字 4 抽样（权重 0.3/0.3/0.2/0.2）
                    float2 oo = float2(0.0028638, 0.0086) * (brain + loss);
                    float3 b = tex2D(_MainTex, uv + float2(oo.x, 0.0)).rgb * 0.3
                             + tex2D(_MainTex, uv - float2(oo.x, 0.0)).rgb * 0.3;
                    b      += tex2D(_MainTex, uv + float2(0.0, oo.y)).rgb * 0.2
                             + tex2D(_MainTex, uv - float2(0.0, oo.y)).rgb * 0.2;
                    float lb = dot(b, float3(0.2126729, 0.7151522, 0.0721750));
                    c = lb + (b - lb) * kk;
                    c -= 0.2176376;

                    // 3) 脑噪声：取两帧滚动噪声，按 brain 放大。
                    //    原版这里把颜色写成 `c.yzx * nz + 0.2176`，但那个通道轮换只是喂给它后面
                    //    那段 HSV 色相环（hue = |h + brain*0.25|）用的，色相重建时会把顺序还原回来。
                    //    我们没移植那段 HSV（会整屏翻彩），如果只留轮换就等于每帧把 R/B 对调：
                    //    蓝绿的洞窟被换成黄绿、暗部被压成一块，看起来就是"一进图整屏浓绿雾、
                    //    细节糊成一片"，而且门槛只有 _Bloodloss>0.0005 —— 掉两点血就全屏起雾，
                    //    正是用户说的"受伤机制发射太早"。所以轮换必须一起去掉。
                    float2 t1 = uv * 0.5 + _Time.y * float2(0.01, 0.007);
                    float2 t2 = uv * 0.5 - _Time.y * float2(0.0, 0.007);
                    float nz = (tex2D(_BrainTex, t1).x + tex2D(_BrainTex, t2).x) * 0.5 - 0.025;
                    nz = nz * brain * 3.0 + 1.0;
                    if (_CuEyeCare > 0.5)
                    {
                        // 护眼模式：同一个滚动噪声，本来这一步是把画面「乘亮」（nz 最高到 ~3.9，
                        // 就是脑伤那道白闪），这里镜像成「乘暗」：亮多少就暗多少，
                        // nz 顶到 2 以上是纯黑；脑子恢复时 brain→0、nz→1，dark→1，画面自己慢慢清晰。
                        float dark = saturate(2.0 - nz);
                        c = c * dark;
                    }
                    else
                    {
                        c = c * nz + 0.2176376;
                    }
                }

                // --- 眼伤遮罩（原版是"横向半屏明暗分界"，不是圆形视野收缩）---
                // DamageScreen.glsl 里 eye<=1 档的遮罩值：
                //     m = ((dx + 8*dir) * dir) * 0.1 + |dy| * 0.05
                // 即以人物为中心、朝伤眼那一侧迅速压黑，另一侧保持照亮；|dy| 让上下越远越亮。
                // 所以单眼失明的观感是"只有半个屏幕能看见，另一边全黑"。
                // eye>=2（双眼瞎/蒙眼）才切到径向版本 1 - 距离*0.067，只留人物周围一点余光。
                if (eye > 0.002)
                {
                    float dir = (_DirectionMult >= 0.0) ? 1.0 : -1.0;
                    float dx = (uv.x - 0.5) * 2.0 * 9.0;   // 屏幕半宽按 9 个世界单位算
                    float dy = (uv.y - 0.5) * 2.0 * 5.0;   // 半高按 5
                    float lateral = ((dx + 8.0 * dir) * dir) * 0.1 + abs(dy) * 0.05;
                    float mask = 1.0 + saturate(_EyeDamage) * (lateral - 1.0);
                    float radial = 1.0 - length(float2(dx, dy)) * 0.067;
                    mask = lerp(mask, radial, saturate(_EyeDamage - 1.0));
                    mask = saturate(mask);
                    float sm = saturate((mask - 0.5) * 2.04081631);
                    sm = sm * sm * (3.0 - 2.0 * sm);
                    float lum2 = dot(c, float3(0.2126, 0.7152, 0.0722));
                    c = sm * c + lum2;
                    c *= mask;
                }

                // --- 辐射白点 ---
                float rad = saturate(_RadAmount);
                if (rad > 0.001)
                {
                    float t  = _Time.y;
                    float tx = t * 0.05;           // 原版 _TimeParameters.x = t/20
                    float r1 = frac(sin(dot(float2(tx, tx), float2(12.9898005, 78.2330017))) * 43758.5469);
                    float r2 = frac(sin(dot(float2(t,  t),  float2(12.9898005, 78.2330017))) * 43758.5469);
                    float2 suv = uv * float2(0.5, 0.35) + float2(r1 * 1000.0, r2 * 800.0);
                    float3 sp = tex2D(_RadTex, suv).rgb;
                    float thr = 1.05 - rad;        // _RadAmount 越大阈值越低 -> 点越多
                    c = max(c, step(thr, sp));
                }
                return fixed4(saturate(c), 1.0);
            }
            ENDCG
        }
    }
    Fallback Off
}'''


SH_RAD = r'''Shader "%(NAME)s"
{
    // 复刻 1.0.2 安卓包 Shader Graphs/RadBackground：
    // alpha = clamp(uv.y * 5.5, 0, 1)；颜色固定 (0.8963, 0.1878, 0.1878) 红，再乘顶点色。
    // 之前这批被兜底成 SH_BLANK（全透明），所以辐射区一点红都看不到。
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _RendererColor ("Renderer Color", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct appdata_t { float4 vertex : POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; };

            fixed4 _Color, _RendererColor;

            v2f vert (appdata_t v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color * _Color * _RendererColor;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float a = clamp(i.uv.y * 5.5, 0.0, 1.0) * i.color.a;
                if (a <= 0.0) discard;
                fixed3 c = fixed3(0.8962694, 0.1878208, 0.1878208) * i.color.rgb;
                return fixed4(max(c, 0.0), saturate(a));
            }
            ENDCG
        }
    }
    Fallback Off
}'''


def pick_template(name):
    n = name.lower()
    # 观察者那只是 SpriteRenderer 画的实体（不是全屏 pass），必须走自己的模板：
    # 材质里没有绑定贴图，靠 [PerRendererData] _MainTex 由 SpriteRenderer 逐帧喂进来。
    # 早先把它当"无贴图全屏"归到 blank → 蜗牛追杀挑战里那只眼睛整只不显示。
    if "observershader" in n:
        return "observer", SH_OBSERVER
    # 先判"完全无贴图又要铺满屏"的那批：它们的材质里一张图都没有，
    # 走任何采样模板都只会得到纯白，把整屏刷成一层淡色。
    # 名字按实机对应：雾/雪/辐射背景/屏幕扭曲/洞口遮罩/悬停滤镜，
    # 以及全部全屏后处理。
    for kw in ("snowfall", "screenspacedistortion", "hovershader"):
        if kw in n:
            return "blank", SH_BLANK
    # 洞壁上的"洞"：原版是屏幕空间渐变+噪声+雨，完全不采光图，必须单独一套。
    # （曾经归到 blank，返回全透明，所以天堂模式满墙看不见洞）
    # 辐射背景：原版就是一条 uv.y*5.5 的红渐变，别再当空壳
    if "blueheartpulse" in n:
        return "heart", SH_HEART
    if "radbackground" in n:
        return "rad", SH_RAD
    if "wallhole" in n:
        return "wallhole", SH_WALLHOLE
    # 这四个是 Camera 上真正执行的全屏后处理 pass（见 CuScreenPass.cs）。
    # BonusPass 承担模糊：意识模糊、缺氧、双眼没了、泡水都汇到 _BlurIntensity。
    # Aberration 承担色散扭曲。ScreenPass / DamageScreen 仍先直通，等模糊这层上机稳定再开。
    if "bonuspass" in n:
        return "bonus", SH_BONUS
    if "aberrationshader" in n:
        return "aber", SH_ABER
    if "damagescreen" in n:
        return "damage", SH_DAMAGE
    if "screenpass" in n:
        return "screen", SH_SCREEN
    if "textmeshpro" in n:
        if "bitmap" in n or "sprite" in n:
            return "bitmap", SH_BITMAP
        return "tmp_sdf", SH_TMP_AUTH
    if "fallbackerror" in n:
        return "error", SH_ERROR
    # 地形/背景用的 URP 2D 精灵着色：这一层才承担全局压暗+暗角+颗粒
    if n.startswith("universal render pipeline/2d/sprite-lit") or n.startswith("universal render pipeline/2d/sprite-unlit"):
        return "sprite_post", SH_SPRITE_POST
    if "light2d" in n or "shadow" in n:
        # 曾经的 SH_WHITE 是 Blend One Zero —— 2D 光照 pass 整屏覆盖后
        # 把整个游戏画面刷成纯白（r34 截图 3 的大面积白/浅灰）。
        # 换成乘法中性白：屏幕原样保留，只是没有光照明暗。
        return "neutral", SH_NEUTRAL
    # Hidden/ 前缀基本都是 URP 内部全屏 blit / 后处理 pass，统一按拷贝 pass 处理
    if name.startswith("Hidden/"):
        return "blit", SH_BLIT
    if "blit" in n or "sampling" in n:
        return "blit", SH_BLIT
    # Shader Graph 里有一批是全屏后处理（色差眩晕、受击屏幕、加分闪屏、淡入淡出…），
    # 它们不是精灵，按精灵模板走会用精灵的透明混合去盖整屏 → 画面发灰/发花。
    # 这类统一按直通 blit，等于不改变画面。
    if name.startswith("Shader Graphs/"):
        for kw in ("screen", "aberration", "bonuspass", "post", "fade", "overlay",
                   "glitch", "vignette", "grain", "blur", "distort", "warp"):
            if kw in n:
                return "blit", SH_BLIT
    # 水面单独一套：按 1.0.2 包里的 GLSL 复刻（倒影+噪声+液面遮罩），不是加透明度。
    # 起雾/多雨：原版是屏幕空间"离玩家距离"径向灰雾，属于玩法难度，必须保真不许砍。
    if "fogshader" in n:
        return "fog", SH_FOG

    # 肢体/肉体（角色、商人）：采 _MainTex 美术图 + _OverlayTex 血迹 + 受光。
    if "limbmaterial" in n or n.endswith("/limb") or n == "limb":
        return "limb", SH_LIMB

    # HumanShader 原版 albedo 就是 0.8*噪声，只取 _MainTex 的 A，走噪声受光模板。
    if "humanshader" in n:
        return "lit", SH_LIT

    # 七种液体各走各的模板，全部按 1.0.2 原版 GLSL 复刻（贴图属性名、alpha、受光都不同）。
    # 之前一律吃 SH_LIQUID 采 _MainTex，而这些材质里没有 _MainTex（fileID 0）→ 每格水都贴成默认白图。
    if "dirtwatershader" in n:
        return "liquid", SH_LIQ_DIRT
    if "watershader" in n:
        return "liquid", SH_LIQ_WATER
    if "algaeshader" in n:
        return "liquid", SH_LIQ_ALGAE
    if "oilshader" in n:
        return "liquid", SH_LIQ_OIL
    if "sapshader" in n:
        return "liquid", SH_LIQ_SAP
    if "magmashader" in n:
        return "liquid", SH_LIQ_MAGMA
    if "redsludgeshader" in n:
        return "liquid", SH_LIQ_SLUDGE
    if "liquidfill" in n:
        return "liquid", SH_LIQ_FILL
    # 雨：RainMat 的贴图属性名和液体不同，必须走自己的模板（否则取白图=看不见雨）
    if "rainshader" in n:
        return "liquid", SH_LIQ_RAIN
    # 渐进破坏必须单独一套：它的观感全靠 _Progress 推两张叠加层，
    # 走普通精灵模板就只剩第一张图，被打和没被打一模一样。
    if "progressivedestruct" in n or "destruct" in n:
        return "destruct", SH_DESTRUCT
    return "sprite", SH_SPRITE


# --------------------------------------------------------------------------
# 1+2 TMP 字体
# --------------------------------------------------------------------------
def tmp_font_fix():
    tex_guid = {}       # guid -> (basename, path)
    tex_by_name = {}    # basename(no ext) -> guid
    for meta in glob.glob(os.path.join(ROOT, "Assets", "Texture2D", "*.png.meta")):
        t = read(meta)
        m = re.search(r"guid: ([0-9a-f]{32})", t)
        if not m:
            continue
        base = os.path.basename(meta)[: -len(".png.meta")]
        tex_guid[m.group(1)] = base
        tex_by_name[base.lower()] = m.group(1)

    def sort_key(name):
        m = re.search(r"(\d+)$", name)
        return int(m.group(1)) if m else 0

    fixed_fonts = []
    for f in glob.glob(os.path.join(ROOT, "Assets", "MonoBehaviour", "*.asset")):
        t = read(f)
        if "m_AtlasTextures" not in t:
            continue
        mm = re.search(r"(  m_AtlasTextures:\n)((?:  - .*\n)*)", t)
        if not mm:
            continue
        block = mm.group(2)
        guids = re.findall(r"guid: ([0-9a-f]{32})", block)
        missing = [g for g in guids if g not in tex_guid]
        if not missing:
            continue
        fname = os.path.basename(f)[: -len(".asset")]
        stem = re.split(r"[ _-]", fname)[0].lower()
        cands = [
            (n, g)
            for n, g in tex_by_name.items()
            if n.startswith(stem) and "atlas" in n
        ]
        if not cands:
            log("WARN font %s atlas missing, no candidates: %s" % (fname, missing))
            continue
        # 去重（同一 name 只在 dict 里一份），按尾部编号排序
        cands = sorted(set(cands), key=lambda x: (sort_key(x[0]), x[0]))
        new_block = "".join(
            "  - {fileID: 2800000, guid: %s, type: 3}\n" % g for _, g in cands
        )
        t = t[: mm.start(2)] + new_block + t[mm.end(2):]
        write(f, t)
        fixed_fonts.append((fname, len(cands), guids[0][:8] if guids else "-"))
    log("TMP font atlas rebuilt: %s" % (fixed_fonts or "无需修复"))

    # 图集纹理改可读 + 不压缩（动态字体运行时需要读像素）
    touched = 0
    for meta in glob.glob(os.path.join(ROOT, "Assets", "Texture2D", "*.png.meta")):
        base = os.path.basename(meta).lower()
        if "atlas" not in base:
            continue
        t = read(meta)
        if "isReadable: 1" in t and "textureCompression: 0" in t:
            continue
        t = re.sub(r"isReadable: \d+", "isReadable: 1", t)
        t = re.sub(r"textureCompression: \d+", "textureCompression: 0", t)
        # 平台覆盖的 textureFormat: -1 表示走平台默认压缩格式，动态字体写不进像素，统一钉死 Alpha8
        t = re.sub(r"textureFormat: -1", "textureFormat: 1", t)
        t = re.sub(r"maxTextureSize: (\d+)", lambda m: "maxTextureSize: %d" % max(2048, int(m.group(1))), t)
        t = re.sub(r"alphaIsTransparency: \d+", "alphaIsTransparency: 1", t)
        write(meta, t)
        touched += 1
    log("atlas textures set readable/uncompressed: %d" % touched)


# --------------------------------------------------------------------------
# 3 shader 替换
# --------------------------------------------------------------------------
def feature_pass_shader_names():
    """找出被 FullScreenPassRendererFeature 当 passMaterial 用的 shader 名。

    这些是全屏合成 pass（主画面 MainPassScreen / 伤害 / 昏迷 / 色差），
    必须做成“拷贝输入”的直通 blit，否则会把整屏刷成黑色。
    """
    mat_guid_to_file = {}
    for m in glob.glob(os.path.join(ROOT, "Assets", "Material", "*.mat")):
        if os.path.exists(m + ".meta"):
            g = re.search(r"guid: ([0-9a-f]{32})", read(m + ".meta"))
            if g:
                mat_guid_to_file[g.group(1)] = m
    shader_guid_to_name = {}
    for s in glob.glob(os.path.join(ROOT, "Assets", "Shader", "*.shader")):
        mm = re.search(r'Shader\s+"([^"]+)"', read(s))
        if not mm or not os.path.exists(s + ".meta"):
            continue
        g = re.search(r"guid: ([0-9a-f]{32})", read(s + ".meta"))
        if g:
            shader_guid_to_name[g.group(1)] = mm.group(1)

    names = set()
    for a in glob.glob(os.path.join(ROOT, "Assets", "MonoBehaviour", "*.asset")):
        t = read(a)
        if "passMaterial:" not in t or "injectionPoint:" not in t:
            continue
        g = re.search(r"passMaterial: \{fileID: \d+, guid: ([0-9a-f]{32})", t)
        if not g:
            continue
        mf = mat_guid_to_file.get(g.group(1))
        if not mf:
            continue
        sg = re.search(r"m_Shader: \{fileID: \d+, guid: ([0-9a-f]{32})", read(mf))
        if not sg:
            continue
        nm = shader_guid_to_name.get(sg.group(1))
        if nm:
            names.add(nm)
    return names


def install_tmp_cginc():
    """把官方 TMP shader 依赖的 TMPro_Properties.cginc 放进工程。

    Unity 的 #include 是按文件名在工程里找的，所以直接放在 Assets/Shader/ 下即可；
    .meta 交给 Unity 导入时生成（include 不依赖 guid）。
    """
    src = os.path.join(_CI_DIR, "tmp_shader", "TMPro_Properties.txt")
    dst = os.path.join(ROOT, "Assets", "Shader", "TMPro_Properties.cginc")
    if not os.path.exists(src):
        log("WARN TMPro_Properties 模板缺失，TMP 官方 shader 会编不过")
        return
    write(dst, open(src, encoding="utf-8").read())
    log("installed TMPro_Properties.cginc (%d bytes)" % os.path.getsize(dst))


def shader_fix():
    forced_blit = feature_pass_shader_names()
    log("fullscreen pass shaders (forced blit): %s" % (sorted(forced_blit) or "无"))
    replaced = {}
    for f in glob.glob(os.path.join(ROOT, "Assets", "Shader", "*.shader")):
        t = read(f)
        m = re.search(r'Shader\s+"([^"]+)"', t)
        if not m:
            continue
        name = m.group(1)
        is_dummy = "DummyShaderTextExporter" in t
        if not is_dummy:
            replaced.setdefault("keep", []).append(name)
            continue
        # 专用模板优先：BonusPass(模糊)/Aberration(色散) 现在由 pick_template 给出，
        # 不能再被"全屏 pass 一律直通"这条盖掉；ScreenPass/DamageScreen 仍走直通。
        kind, tpl = pick_template(name)
        if name in forced_blit and "textmeshpro" not in name.lower() and kind in ("sprite", "sprite_post", "liquid"):
            kind, tpl = "blit", SH_BLIT
        if kind == "blit":
            passes = "".join(
                _BLIT_PASS % {"PASS": "Blit%d" % i} for i in range(4)
            )
            content = SH_BLIT % {"NAME": name, "PASSES": passes}
        else:
            content = tpl % {"NAME": name}
        write(f, content)
        replaced.setdefault(kind, []).append(name)
    for k, v in replaced.items():
        if k == "keep":
            log("kept real shaders: %d" % len(v))
            continue
        log("replaced dummy shaders [%s]: %d -> %s" % (k, len(v), ", ".join(sorted(v)[:8]) + (" ..." if len(v) > 8 else "")))


def _section(block, header):
    m = re.search(r"    %s:\n(.*?)(?=\n    m_[A-Z]|\Z)" % re.escape(header), block, re.S)
    return m.group(1) if m else ""


def reconcile_shader_properties():
    """按材质序列化的属性反查 shader Properties，补全缺失声明。

    反导出的 dummy shader 属性不全，材质里绑定的 _FaceTex/_OutlineTex/_BumpMap、
    各类 float/color/int 在 shader 上没声明，运行时 Unity 逐条打
    "Material 'X' with Shader 'Y' doesn't have a ... property"，TMP 文字也会拿不到图集。
    这里把同一 shader 下所有材质用到的属性取并集，缺什么补什么（声明但不参与计算）。
    """
    guid_shader = {}
    for s in glob.glob(os.path.join(ROOT, "Assets", "Shader", "*.shader")):
        mt = s + ".meta"
        if not os.path.exists(mt):
            continue
        g = re.search(r"guid: ([0-9a-f]{32})", read(mt))
        if g:
            guid_shader[g.group(1)] = s

    groups = {}
    for mat in glob.glob(os.path.join(ROOT, "Assets", "Material", "*.mat")):
        t = read(mat)
        mg = re.search(r"m_Shader: \{fileID: \d+, guid: ([0-9a-f]{32})", t)
        if not mg:
            continue
        sf = guid_shader.get(mg.group(1))
        if not sf:
            continue
        g = groups.setdefault(sf, {"tex": set(), "float": set(), "color": set(), "int": set()})

        for n in re.findall(r"^\s+(_\w+):\s*\n", _section(t, "m_TexEnvs"), re.M):
            g["tex"].add(n)
        for n in re.findall(r"^\s+(_\w+):\s*-?[\d.]+", _section(t, "m_Floats"), re.M):
            g["float"].add(n)
        for n in re.findall(r"^\s+(_\w+):\s*\{", _section(t, "m_Colors"), re.M):
            g["color"].add(n)
        for n in re.findall(r"^\s+(_\w+):\s*-?\d+", _section(t, "m_Ints"), re.M):
            g["int"].add(n)

    added_total = 0
    for sf, g in groups.items():
        t = read(sf)
        pm = re.search(r"Properties\s*\{", t)
        if not pm:
            continue
        # 大括号匹配，定位 Properties 块结束位置
        depth = 1
        i = pm.end()
        while depth > 0 and i < len(t):
            if t[i] == "{":
                depth += 1
            elif t[i] == "}":
                depth -= 1
            i += 1
        close = i - 1
        existing = set(re.findall(r"(_\w+)\s*\(", t[pm.start():close]))
        decls = []
        for n in sorted(g["tex"] - existing):
            cube = n == "_Cube"
            decls.append('        %s ("%s", %s) = "white" {}' % (n, n, "Cube" if cube else "2D"))
        for n in sorted(g["float"] - existing):
            decls.append('        %s ("%s", Float) = 0' % (n, n))
        for n in sorted(g["color"] - existing):
            decls.append('        %s ("%s", Color) = (1,1,1,1)' % (n, n))
        for n in sorted(g["int"] - existing):
            decls.append('        %s ("%s", Int) = 0' % (n, n))
        if not decls:
            continue
        t = t[:close] + "\n" + "\n".join(decls) + "\n" + t[close:]
        write(sf, t)
        added_total += len(decls)
    log("shader/material property reconciled: %d declarations added" % added_total)


def shader_guids(names):
    out = {}
    for f in glob.glob(os.path.join(ROOT, "Assets", "Shader", "*.shader")):
        t = read(f)
        m = re.search(r'Shader\s+"([^"]+)"', t)
        if not m:
            continue
        if m.group(1) not in names:
            continue
        mt = f + ".meta"
        if os.path.exists(mt):
            g = re.search(r"guid: ([0-9a-f]{32})", read(mt))
            if g:
                out[m.group(1)] = g.group(1)
    return out


def always_include():
    """把运行时 Shader.Find 的 shader 塞进 AlwaysIncludedShaders。"""
    need = [
        "TextMeshPro/Distance Field",
        "TextMeshPro/Mobile/Distance Field",
        "TextMeshPro/Bitmap",
        "TextMeshPro/Sprite",
        "Universal Render Pipeline/2D/Sprite-Lit-Default",
        "Universal Render Pipeline/2D/Sprite-Unlit-Default",
        "Universal Render Pipeline/Unlit",
        "Universal Render Pipeline/Particles/Unlit",
        "Hidden/Universal/CoreBlit",
        "Hidden/Universal/CoreBlitColorAndDepth",
        "Hidden/Universal/BlitHDROverlay",
        "Hidden/Light2D-Shape",
        "Hidden/Light2D-Point",
        "Hidden/Universal Render Pipeline/FallbackError",
    ]
    guids = shader_guids(set(need))
    if not guids:
        log("WARN AlwaysIncludedShaders: target shader guids not found")
        return
    p = os.path.join(ROOT, "ProjectSettings", "GraphicsSettings.asset")
    t = read(p)
    m = re.search(r"(  m_AlwaysIncludedShaders:\n)((?:  - .*\n)*)", t)
    if not m:
        log("WARN GraphicsSettings has no m_AlwaysIncludedShaders block")
        return
    block = m.group(2)
    added = 0
    for name, g in guids.items():
        line = "  - {fileID: 4800000, guid: %s, type: 3}\n" % g
        if g in block:
            continue
        block += line
        added += 1
    t = t[: m.start(2)] + block + t[m.end(2):]
    write(p, t)
    log("AlwaysIncludedShaders appended %d" % added)


# --------------------------------------------------------------------------
# 6 横屏：ProjectSettings 锁 LandscapeLeft，禁竖屏自动旋转
# --------------------------------------------------------------------------
def orientation_fix():
    p = os.path.join(ROOT, "ProjectSettings", "ProjectSettings.asset")
    if not os.path.exists(p):
        log("WARN ProjectSettings.asset not found")
        return
    t = read(p)
    repl = [
        (r"defaultScreenOrientation: \d+", "defaultScreenOrientation: 3"),
        (r"allowedAutorotateToPortrait: \d+", "allowedAutorotateToPortrait: 0"),
        (r"allowedAutorotateToPortraitUpsideDown: \d+", "allowedAutorotateToPortraitUpsideDown: 0"),
        (r"allowedAutorotateToLandscapeLeft: \d+", "allowedAutorotateToLandscapeLeft: 1"),
        (r"allowedAutorotateToLandscapeRight: \d+", "allowedAutorotateToLandscapeRight: 1"),
        # useOSAutoRotation=1 时 Unity 会无视 defaultInterfaceOrientation，
        # 在清单里写 screenOrientation=0(unspecified)，必须关掉。
        (r"useOSAutorotation: \d+", "useOSAutorotation: 0"),
    ]
    changed = 0
    for pat, sub in repl:
        new, n = re.subn(pat, sub, t)
        if n:
            t = new
            changed += n
    write(p, t)
    log("orientation locked LandscapeLeft (fields changed: %d)" % changed)


# --------------------------------------------------------------------------
# 6b 悬空图集/纹理引用修复：AssetRipper 漏导部分图集，材质 _MainTex 与字体
# m_AtlasTextures 指向不存在的 guid，运行时 TMP 在 GetFallbackMaterial 取
# tex.GetInstanceID() 时空引用（1037 条 NRE）。统一回指一张现存图集。
# --------------------------------------------------------------------------
def repair_missing_atlas_refs():
    existing = set()
    for meta in glob.glob(os.path.join(ROOT, "Assets", "**", "*.meta"), recursive=True):
        mt = read(meta)
        m = re.search(r"guid: ([0-9a-f]{32})", mt)
        if m:
            existing.add(m.group(1))

    # 收集所有现存图集 PNG：guid -> 名字 token 集合（小写，去扩展名/空格/连字符）。
    atlases = []  # (guid, tokens, png_name)
    for pm in glob.glob(os.path.join(ROOT, "Assets", "**", "*.png.meta"), recursive=True):
        t = read(pm)
        gm = re.search(r"guid: ([0-9a-f]{32})", t)
        if not gm:
            continue
        png_name = os.path.basename(pm)[:-5]  # 去 .meta
        tokens = set(re.findall(r"[a-z0-9]+", png_name.lower()))
        atlases.append((gm.group(1), tokens, png_name))

    # 兜底图集：LiberationSans SDF Atlas（通用西文回退）。
    fallback = None
    for guid, tokens, name in atlases:
        if "liberationsans" in tokens:
            fallback = guid
            break
    if fallback is None and atlases:
        fallback = atlases[0][0]
    if not fallback:
        log("WARN repair atlas: no usable fallback atlas texture")
        return

    def pick_atlas(file_name):
        """按文件名族匹配同字体图集；匹配不到就回退兜底图集。"""
        tokens = set(re.findall(r"[a-z0-9]+", os.path.basename(file_name).lower()))
        best, best_score = fallback, 0
        for guid, tok, _ in atlases:
            score = len(tokens & tok)
            if score > best_score:
                best, best_score = guid, score
        return best

    tex_ref = re.compile(
        r"(m_Texture: \{fileID: \d+, guid: )([0-9a-f]{32})(, type: \d+\})"
    )
    # 只回指纹理槽（fileID 2800000）；fallback 字体等其它引用 fileID 不同，不动。
    atlas_ref = re.compile(
        r"(- \{fileID: 2800000, guid: )([0-9a-f]{32})(, type: \d+\})"
    )
    zero = "0" * 32
    fixed = []
    for f in glob.glob(os.path.join(ROOT, "Assets", "**", "*.asset"), recursive=True) + \
             glob.glob(os.path.join(ROOT, "Assets", "**", "*.mat"), recursive=True):
        t = read(f)
        if "guid:" not in t:
            continue
        orig = t
        missing = set(g for g in re.findall(r"guid: ([0-9a-f]{32})", t)
                      if g not in existing and g != zero)
        if not missing:
            continue

        target = pick_atlas(f)

        def repl_tex(m, tgt=target):
            return m.group(1) + tgt + m.group(3)

        t = tex_ref.sub(repl_tex, t)
        t = atlas_ref.sub(repl_tex, t)
        if t != orig:
            write(f, t)
            fixed.append((os.path.relpath(f, ROOT), sorted(g[:8] for g in missing), target[:8]))
    log("missing atlas/tex refs repointed: %d file(s), fallback atlas %s" % (len(fixed), fallback[:8]))
    for rel, ms, tgt in fixed:
        log("  - %s (%s) -> atlas %s" % (rel, ", ".join(ms), tgt))


# --------------------------------------------------------------------------
# 6c 插件清单：强制 launcher activity 横屏（PlayerSettings 未落到清单时的兜底）
# --------------------------------------------------------------------------
def install_android_manifest():
    # 曾经在这里写了一份精简的 Assets/Plugins/Android/AndroidManifest.xml 想锁横屏。
    # 结果適得其反：Unity 把这份文件当 custom main manifest 合并，我们的 <activity>
    # 里没有 <intent-filter>（MAIN/LAUNCHER），打包出来的 APK 就没有启动入口 ——
    # 手机上「已安装」但桌面和应用列表里都没有图标，点不开。而 screenOrientation
    # 又被 PlayerSettings 覆盖回 unspecified(0)，横屏也没锁住，两头都没落好。
    # 现在的做法：清掉这个文件，横屏交给 PlayerSettings + CiDiag 运行时强制。
    d = os.path.join(ROOT, "Assets", "Plugins", "Android")
    manifest = os.path.join(d, "AndroidManifest.xml")
    if os.path.exists(manifest):
        os.remove(manifest)
        log("removed stale custom AndroidManifest.xml (it killed the LAUNCHER entry)")
    else:
        log("no custom AndroidManifest.xml (keep Unity default template)")


# --------------------------------------------------------------------------
# 4 材质：把 Shader Graph 的第一张贴图接到 _GraphTex
# --------------------------------------------------------------------------
def material_fix():
    n = 0
    for mat in glob.glob(os.path.join(ROOT, "Assets", "Material", "*.mat")):
        t = read(mat)
        if "_HasGraphTex" in t:
            continue
        if "m_TexEnvs:" not in t:
            continue
        if re.search(r"_MainTex:\n\s+m_Texture: \{fileID: 2800000", t):
            continue  # 已有可用主贴图
        # 跳过 TMP 材质（它们由 TMP 自己绑定图集）
        if "m_ClipRect" in t and "_FaceColor" in t:
            continue
        texs = re.findall(
            r"      (\w+):\n        m_Texture: \{fileID: 2800000, guid: ([0-9a-f]{32}), type: 3\}", t
        )
        if not texs:
            continue
        prop, guid = texs[0]
        ins = (
            "      _GraphTex:\n"
            "        m_Texture: {fileID: 2800000, guid: %s, type: 3}\n"
            "        m_Scale: {x: 1, y: 1}\n"
            "        m_Offset: {x: 0, y: 0}\n" % guid
        )
        t = t.replace("    m_TexEnvs:\n", "    m_TexEnvs:\n" + ins, 1)
        # 置 _HasGraphTex = 1。注意这里必须兼容 `m_Floats: {}`（空 map 的行内写法）——
        # 之前只 replace "    m_Floats:\n"，遇到 OilShader / SapShader 这种空 map
        # 就静默匹配不到，图接进 _GraphTex 了但开关没打开，shader 那边回退分支永远
        # 不进入，等于白接；液体依旧整块白。
        if re.search(r"\n    m_Floats:\s*\{\}[ \t]*\n", t):
            t = re.sub(r"\n    m_Floats:\s*\{\}[ \t]*\n",
                       "\n    m_Floats:\n      _HasGraphTex: 1\n", t, count=1)
        elif re.search(r"\n    m_Floats:[ \t]*\n", t):
            t = t.replace("    m_Floats:\n", "    m_Floats:\n      _HasGraphTex: 1\n", 1)
        elif re.search(r"\n    m_Colors:\s*\{\}[ \t]*\n", t):
            t = re.sub(r"\n    m_Colors:\s*\{\}[ \t]*\n",
                       "\n    m_Floats:\n      _HasGraphTex: 1\n    m_Colors: {}\n", t, count=1)
        elif re.search(r"\n    m_Colors:[ \t]*\n", t):
            t = t.replace("    m_Colors:\n",
                          "    m_Floats:\n      _HasGraphTex: 1\n    m_Colors:\n", 1)
        elif "    m_SavedProperties:\n" in t:
            t = t.replace("    m_SavedProperties:\n",
                          "    m_SavedProperties:\n    m_Floats:\n      _HasGraphTex: 1\n", 1)
        if not re.search(r"_HasGraphTex:\s*1", t):
            log("WARN %s 没能置上 _HasGraphTex，_GraphTex 会白接" % os.path.basename(mat))
        write(mat, t)
        n += 1
    log("materials wired to _GraphTex: %d" % n)


# --------------------------------------------------------------------------
# 5 关掉自定义全屏 RendererFeature
# --------------------------------------------------------------------------
def keep_features_enabled():
    """全屏合成 pass 已改成直通 shader，保留 RendererFeature 开启，避免整屏被空壳 shader 刷黑。"""
    p = os.path.join(ROOT, "Assets", "MonoBehaviour", "Renderer2D.asset")
    if not os.path.exists(p):
        log("WARN Renderer2D.asset not found")
        return
    t = read(p)
    m = re.search(r"  m_RendererFeatures:\n((?:  - .*\n)*)", t)
    if not m:
        return
    guids = re.findall(r"guid: ([0-9a-f]{32})", m.group(1))
    names = []
    for g in guids:
        for f in glob.glob(os.path.join(ROOT, "Assets", "MonoBehaviour", "*.asset")):
            if os.path.exists(f + ".meta") and g in read(f + ".meta"):
                names.append(os.path.basename(f))
                break
    log("Renderer2D fullscreen passes (blit, kept enabled): %s" % (names or "无"))
    bind_screen_features()


CU_SCREEN_PASS_GUID = "7c1d9e2a4b6f48d3a5c0b7e91f2d3a48"


def bind_screen_features():
    """把四个全屏效果资产重新绑到我们自己的 CuScreenPass 上。

    AssetRipper 把 BonusScreenPass / DamagePass / EffectsPass / AberPass 的
    m_Script 错指到 PostProcessData 的 guid，Unity 里等于「脚本丢失」，
    这四个 pass 从反导出后一次都没执行过：
      - 泡水/缺氧/昏迷不模糊（blurPass._BlurIntensity 没人消费）
      - 受伤失血无红屏（DmgMat 没人消费）
      - 寒霜/过热/疼痛/颗粒化全无（MainPassScreen 没人消费）
    CuScreenPass.cs 按原资产的字段名原样实现，这里只改 m_Script 与启停。
    ScreenPass / DamagePass 先关，等模糊这层上机确认稳定再逐个打开。
    """
    plan = (
        ("BonusScreenPass", 1),   # 模糊：泡水 / 昏迷 / 缺氧
        ("AberPass", 1),          # 色散扭曲，参数为 0 时严格直通
        ("DamagePass", 1),   # 辐射颗粒（_RadAmount）+ 失血红屏，默认参数下严格直通
        ("EffectsPass", 1),   # 主画面合成：疼痛红晕/寒霜/低氧暗角/隧道视野/脏屏，全部靠这一层
    )
    done = []
    for name, active in plan:
        p = os.path.join(ROOT, "Assets", "MonoBehaviour", name + ".asset")
        if not os.path.exists(p):
            log("WARN screen feature asset missing: %s" % name)
            continue
        t = read(p)
        new = re.sub(r"m_Script: \{[^}]*\}",
                     "m_Script: {fileID: 11500000, guid: %s, type: 3}" % CU_SCREEN_PASS_GUID,
                     t, count=1)
        new = re.sub(r"m_Active: \d+", "m_Active: %d" % active, new)
        if new != t:
            write(p, new)
        done.append("%s=%d" % (name, active))
    log("screen effect features bound to CuScreenPass: %s" % ", ".join(done))


def install_cursor_texture():
    """把 PC 的 cursor.png 放进 Resources，供 CuCursor.cs 运行时自绘光标。"""
    src_png = os.path.join(ROOT, "Assets", "Texture2D", "cursor.png")
    src_meta = src_png + ".meta"
    if not os.path.exists(src_png):
        log("WARN cursor.png not found, skip cursor texture")
        return
    dst_png = os.path.join(ROOT, "Assets", "Resources", "ci_cursor.png")
    dst_meta = dst_png + ".meta"
    os.makedirs(os.path.dirname(dst_png), exist_ok=True)
    with open(src_png, "rb") as f:
        data = f.read()
    with open(dst_png, "wb") as f:
        f.write(data)
    meta = read(src_meta)
    guid = "c1c1c1d0c0de4a1c9b7e5f3a2d1b0c9e"
    meta = re.sub(r"guid: [0-9a-f]{32}", "guid: " + guid, meta, count=1)
    meta = re.sub(r"spriteMode: \d+", "spriteMode: 0", meta)
    meta = re.sub(r"isReadable: \d+", "isReadable: 1", meta)
    write(dst_meta, meta)
    log("cursor texture installed: Assets/Resources/ci_cursor.png")


def disable_hdr():
    """关掉 URP 的 HDR。

    r34 上机日志每帧都在刷
    `[Error] Local keyword BLT_DECODE_HDR doesn't exist in the shader`：
    ShaderGraph 反导出后 Blitter/UberPost 的 HDR 变体被 strip 掉了，
    后处理仍按 HDR 纹理解码 → 游戏内整屏过曝发白（截图 3 的大面积白/浅灰）。
    HDR 关掉后 Blit 不再走解码分支，画面恢复正常的 LDR 直出。
    """
    fixed = []
    for p in glob.glob(os.path.join(ROOT, "Assets", "**", "*.asset"), recursive=True):
        t = read(p)
        if "m_SupportsHDR:" not in t:
            continue
        n = re.sub(r"m_SupportsHDR: \d+", "m_SupportsHDR: 0", t)
        if n != t:
            write(p, n)
            fixed.append(os.path.relpath(p, ROOT))
    log("HDR disabled: %s" % (fixed or "未找到 URP asset"))


def main():
    if not os.path.isdir(ROOT):
        print("project dir not found: " + ROOT)
        return 1
    tmp_font_fix()
    install_tmp_cginc()
    shader_fix()
    reconcile_shader_properties()
    material_fix()
    keep_features_enabled()
    install_cursor_texture()
    always_include()
    orientation_fix()
    disable_hdr()
    repair_missing_atlas_refs()
    install_android_manifest()
    print("\n===== fix_render summary =====")
    for line in LOG:
        print(" - " + line)
    return 0


if __name__ == "__main__":
    sys.exit(main())
