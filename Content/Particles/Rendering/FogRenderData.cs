#nullable enable

using Friflo.Engine.ECS;

namespace Apotheosis.Content.Particles
{
    /// <summary>像素化色阶雾粒子 Shader（<c>FogParticle.fx / InstancedTech</c>）专属渲染组件。</summary>
    public struct FogRenderData : IComponent
    {
        /// <summary>雾形态变体帧索引（<c>0..3</c>，对应 1×4 竖排图集中的单帧）。</summary>
        public byte VariantIndex;

        /// <summary>每粒子固定噪声种子（<c>[0, 1)</c>，由出生坐标与速度异或派生，供 Shader 消散边缘噪声使用）。</summary>
        public float NoiseSeed;

        public FogRenderData(byte variantIndex, float noiseSeed = 0f)
        {
            VariantIndex = (byte)(variantIndex & 3);
            NoiseSeed = noiseSeed;
        }
    }
}
