#nullable enable

using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Core;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Geometry;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Particles.Systems
{
    /// <summary>相位折跃空间切口粒子硬件实例化双 Pass 渲染系统（同网格零拷贝同步提交至主画面与 <c>PostProcess.BloomMask</c>）。</summary>
    public sealed class PhaseWarpRenderSystem : InstancedShaderRenderSystemBase<PhaseWarpRenderData>
    {
        private static readonly object BloomLinkLock = new();
        private static readonly Dictionary<ushort, MaterialHandle> BloomMaterialsByMain = new();
        private static int _bloomLinkEpoch = -1;

        private MeshHandle _cachedUnitQuad;

        /// <summary>为主相位折跃材质绑定配套的 <c>BloomPass</c> 材质（按材质模块代际自动失效）。</summary>
        public static void RegisterBloomMaterial(MaterialHandle mainMaterial, MaterialHandle bloomMaterial)
        {
            if (!mainMaterial.IsValid || !bloomMaterial.IsValid)
                return;

            // 材质句柄按代际复用，代际切换时自动清空旧映射避免跨重载串台
            int epoch = RenderManager.Materials.Epoch;
            lock (BloomLinkLock)
            {
                if (_bloomLinkEpoch != epoch)
                {
                    BloomMaterialsByMain.Clear();
                    _bloomLinkEpoch = epoch;
                }

                BloomMaterialsByMain[mainMaterial.Id] = bloomMaterial;
            }
        }

        private static bool TryGetBloomMaterial(MaterialHandle mainMaterial, out MaterialHandle bloomMaterial)
        {
            if (!mainMaterial.IsValid)
            {
                bloomMaterial = MaterialHandle.Invalid;
                return false;
            }

            int epoch = RenderManager.Materials.Epoch;
            lock (BloomLinkLock)
            {
                if (_bloomLinkEpoch != epoch)
                {
                    BloomMaterialsByMain.Clear();
                    _bloomLinkEpoch = epoch;
                    bloomMaterial = MaterialHandle.Invalid;
                    return false;
                }

                return BloomMaterialsByMain.TryGetValue(mainMaterial.Id, out bloomMaterial) && bloomMaterial.IsValid;
            }
        }

        protected override void OnBeginPack() => _cachedUnitQuad = RenderManager.Meshes.UnitQuad2D;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override MeshHandle ResolveBaseMesh(in ParticleRenderBase render, in PhaseWarpRenderData shaderData) => _cachedUnitQuad;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override Vector4 PackCustomData(in ParticleSpatial spatial, in ParticleLife life, in ParticleRenderBase render, in PhaseWarpRenderData shaderData, in ParticleRenderContext ctx)
        {
            // InstCustom 布局：[x=随机种子(0..1), y=Life归一化进度, z=flowDir(+1起点向内/-1落点向外), w=保留]
            float seed = float.IsFinite(shaderData.Seed) ? shaderData.Seed : 0f;
            float flowDir = shaderData.FlowDir >= 0f ? 1f : -1f;
            return new Vector4(seed, life.NormalizedAge, flowDir, 0f);
        }

        protected override void OnAfterSubmitBucket(RenderTargetHandle target, MaterialHandle material, MeshHandle instancedMesh, byte subLayer, short sortOrder)
        {
            // 主通道绘制后复用同一份 InstancedMesh 零拷贝附加提交 BloomPass 至选择性 BloomMask
            if (!RenderManager.PostProcess.Bloom.IsEffective)
                return;

            RenderTargetHandle bloomTarget = RenderManager.PostProcess.BloomMask;
            if (bloomTarget.Id == 0 || target == bloomTarget)
                return;

            if (TryGetBloomMaterial(material, out MaterialHandle bloomMaterial))
                RenderManager.Commands.Submit(bloomTarget, bloomMaterial, instancedMesh, subLayer, sortOrder);
        }
    }
}
