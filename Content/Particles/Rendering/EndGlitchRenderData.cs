#nullable enable

using Friflo.Engine.ECS;

namespace Apotheosis.Content.Particles
{
    /// <summary>终焉撕裂故障粒子 Shader（<c>EndGlitchParticle.fx / InstancedTech</c>）专属渲染组件。</summary>
    public struct EndGlitchRenderData : IComponent
    {
        /// <summary>粒子生成时注入的固定随机种子（<c>[0, 1)</c>，映射至 <c>InstCustom.x</c>）。</summary>
        public float Seed;

        public EndGlitchRenderData(float seed) => Seed = seed;
    }
}
