#nullable enable

using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Core;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Geometry;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Particles.Systems
{
    /// <summary>像素化色阶雾粒子硬件实例化渲染系统（对应 <c>FogParticle.fx / InstancedTech</c> 与 <c>UnitQuad2D</c>）。</summary>
    public sealed class FogRenderSystem : InstancedShaderRenderSystemBase<FogRenderData>
    {
        private MeshHandle _cachedUnitQuad;

        protected override void OnBeginPack() => _cachedUnitQuad = RenderManager.Meshes.UnitQuad2D;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override MeshHandle ResolveBaseMesh(in ParticleRenderBase render, in FogRenderData shaderData) => _cachedUnitQuad;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected override Vector4 PackCustomData(in ParticleSpatial spatial, in ParticleLife life, in ParticleRenderBase render, in FogRenderData shaderData, in ParticleRenderContext ctx)
        {
            // Custom 布局：[x=整数部形态索引(0..3)+小数部异或噪声种子(0..0.995), y=Life归一化进度(customData1), z=世界速度X(customData2), w=世界速度Y(customData3)]
            Vector3 vel = ctx.IsLocalSpace ? Vector3.TransformNormal(spatial.Velocity, ctx.OriginWorldMatrix) : spatial.Velocity;
            float seed = float.IsFinite(shaderData.NoiseSeed) ? System.Math.Clamp(shaderData.NoiseSeed, 0f, 0.995f) : 0f;
            float packedVariantSeed = (shaderData.VariantIndex & 3) + seed;
            return new Vector4(packedVariantSeed, life.NormalizedAge, vel.X, vel.Y);
        }
    }
}
