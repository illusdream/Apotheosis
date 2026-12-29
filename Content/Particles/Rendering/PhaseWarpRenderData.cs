#nullable enable

using Friflo.Engine.ECS;

namespace Apotheosis.Content.Particles
{
    /// <summary>相位折跃空间切口粒子 Shader（<c>PhaseWarpParticle.fx / InstancedTech</c>）专属渲染组件。</summary>
    public struct PhaseWarpRenderData : IComponent
    {
        /// <summary>每粒子固定随机种子（<c>[0, 1)</c>，映射至 <c>InstCustom.x</c>）。</summary>
        public float Seed;

        /// <summary>外侧放射线 FBM 流动与收缩模式方向（<c>+1</c> 为起点向内吸扯闭合，<c>-1</c> 为落点撑开后向外流动缝合，映射至 <c>InstCustom.z</c>）。</summary>
        public float FlowDir;

        public PhaseWarpRenderData(float seed, float flowDir)
        {
            Seed = seed;
            FlowDir = flowDir >= 0f ? 1f : -1f;
        }
    }
}
