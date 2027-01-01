using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// 反导出时这四个全屏后处理 pass 的脚本类整个丢了（Assets/MonoBehaviour 下的
// BonusScreenPass / DamagePass / EffectsPass / AberPass 四个 .asset 的 m_Script
// 被 AssetRipper 错指到 PostProcessData 的 guid），所以它们从来不会执行，
// 表现为：泡水不模糊、意识模糊/缺氧不模糊、失血疼痛无红屏、寒霜过热无染色。
//
// 这里按原资产里序列化的字段名原样补一个通用 pass，让那四个 .asset 能重新绑上：
//   m_Active / injectionPoint / fetchColorBuffer / requirements /
//   passMaterial / passIndex / bindDepthStencilAttachment / m_Version
//
// 执行方式是最朴素的一次全屏 blit：source -> 临时 RT(用 passMaterial) -> 回到相机色。
// 所以材质 shader 里直接 tex2D(_MainTex, uv) 就是当前画面，可以做模糊/色散/染色。
public class CuScreenPass : ScriptableRendererFeature
{
    public bool m_Active = true;
    public int injectionPoint = 600;
    public bool fetchColorBuffer = true;
    public int requirements = 0;
    // 取证：这支全屏 pass 到底有没有被执行（诊断面板 dmg 行读它）
    public static int DebugRuns = 0;
    public static string DebugLast = "-";

    public Material passMaterial;
    public int passIndex = 0;
    public bool bindDepthStencilAttachment = false;
    public int m_Version = 1;

    CuBlitPass _pass;

    public override void Create()
    {
        _pass = new CuBlitPass();
        _pass.renderPassEvent = RenderPassEvent.AfterRendering;
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData data)
    {
        if (!m_Active || passMaterial == null) return;
        // 相机自己渲染到 RT 的情况（比如被别的系统接管）不要插，避免二次 blit 打架
        if (data.cameraData.cameraType != CameraType.Game && data.cameraData.cameraType != CameraType.SceneView) return;
        // 效果全为 0 时完全跳过：不然每帧白走一次全屏 blit，画面还会被
        // 分辨率往返轻微糊掉。这里按材质上的强度参数判断，够便宜。
        if (!MaterialActive(passMaterial)) return;

        _pass.renderPassEvent = (RenderPassEvent)injectionPoint;
        _pass.material = passMaterial;
        _pass.passIndex = passIndex;
        renderer.EnqueuePass(_pass);
    }

    static readonly string[] GateNames =
    {
        "_BlurIntensity", "_DropletAmount", "_HungerIntensity", "_SicknessAmount",
        "_Insanity", "_Intensity", "_Distort", "_Pain", "_BloodAmount",
        "_FrostAmount", "_OverheatAmount", "_Sickness", "_WaterAmount",
        // 伤害层（DmgMat）：之前这几个都不在门控名单里，DamagePass 永远是"不活动"，
        // 所以眼伤/瞎眼遮罩、脑伤、失血压暗一次都没执行过。
        "_EyeDamage", "_BrainDamage", "_Bloodloss", "_RadAmount"
    };

    static bool MaterialActive(Material m)
    {
        for (int i = 0; i < GateNames.Length; i++)
        {
            if (!m.HasProperty(GateNames[i])) continue;
            if (Mathf.Abs(m.GetFloat(GateNames[i])) > 0.008f) return true;
        }
        return false;
    }

    class CuBlitPass : ScriptableRenderPass
    {
        public Material material;
        public int passIndex;

        static readonly int TempId = Shader.PropertyToID("_CuScreenTmp");

        public override void Execute(ScriptableRenderContext context, ref RenderingData data)
        {
            if (material == null) return;
            global::CiDiag.ScreenPassRan(material);

            RTHandle source = data.cameraData.renderer.cameraColorTargetHandle;
            if (source == null) return;

            var desc = data.cameraData.cameraTargetDescriptor;
            desc.depthBufferBits = 0;
            desc.msaaSamples = 1;

            CommandBuffer cmd = CommandBufferPool.Get("CuScreenPass");
            cmd.GetTemporaryRT(TempId, desc, FilterMode.Bilinear);
            // 材质里算模糊半径/像素偏移都要知道分辨率
            cmd.SetGlobalVector("_CuScreenSize", new Vector4(desc.width, desc.height,
                1f / Mathf.Max(1, desc.width), 1f / Mathf.Max(1, desc.height)));
            // 疼痛红晕是按世界单位钉在玩家身上的贴图，像素->世界要相机正交尺寸；
            // 视野缩放（设置里的 orthographicSize）会改它，所以每帧刷全局。
            Camera srcCam = data.cameraData.camera;
            cmd.SetGlobalFloat("_CuOrthoSize", (srcCam != null && srcCam.orthographic)
                ? srcCam.orthographicSize : 22.5f);

            cmd.Blit(source, TempId, material, passIndex);   // source 绑到材质 _MainTex
            cmd.Blit(TempId, source);                        // 结果写回相机色

            cmd.ReleaseTemporaryRT(TempId);
            context.ExecuteCommandBuffer(cmd);
            CommandBufferPool.Release(cmd);
        }
    }
}
