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
    /// <summary>A 界通用几何珠光微粒硬件实例化双 Pass 渲染系统（全 A 界同材质自动合批，零拷贝同步提交至主画面与 <c>PostProcess.BloomMask</c>）。</summary>
    public sealed class ARealmPearlRenderSystem : InstancedShaderRenderSystemBase<ARealmPearlRenderData>
    {
        private static readonly object BloomLinkLock = new();
        private static readonly Dictionary<ushort, MaterialHandle> BloomMaterialsByMain = new();
        private static int _bloomLinkEpoch = -1;

        private MeshHandle _cachedUnitQuad;

        /// <summary>为 A 界几何珠光主材质绑定配套的 <c>BloomPass</c> 材质（按材质模块代际自动失效）。</summary>
        public static void RegisterBloomMaterial(MaterialHandle mainMaterial, MaterialHandle bloomMaterial)
        {
            if (!mainMaterial.IsValid || !bloomMaterial.IsValid)
                return;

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
        protected override MeshHandle ResolveBaseMesh(in ParticleRenderBase render, in ARealmPearlRenderData shaderData) => _cachedUnitQuad;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override Vector4 PackCustomData(in ParticleSpatial spatial, in ParticleLife life, in ParticleRenderBase render, in ARealmPearlRenderData shaderData, in ParticleRenderContext ctx)
        {
            // InstCustom 布局：[x=随机种子(0..1), y=2x2图集形态索引(0..3), z=Life归一化进度, w=亮度/闪烁倍率]
            float seed = float.IsFinite(shaderData.Seed) ? shaderData.Seed : 0f;
            float brightness = float.IsFinite(shaderData.Brightness) && shaderData.Brightness >= 0f ? shaderData.Brightness : 1f;
            return new Vector4(seed, shaderData.ShapeIndex & 3, life.NormalizedAge, brightness);
        }

        protected override void OnAfterSubmitBucket(RenderTargetHandle target, MaterialHandle material, MeshHandle instancedMesh, byte subLayer, short sortOrder)
        {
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
