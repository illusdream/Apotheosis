#nullable enable

using Friflo.Engine.ECS;

namespace Apotheosis.Content.Particles
{
    /// <summary>A 界通用菱形珠光微粒 Shader（<c>ARealmPearlParticle.fx / InstancedTech</c>）专属渲染组件。</summary>
    public struct ARealmPearlRenderData : IComponent
    {
        /// <summary>每粒子固定随机种子（<c>[0, 1)</c>，映射至 <c>InstCustom.x</c>）。</summary>
        public float Seed;

        /// <summary>亮度/细胞闪烁倍率（默认 <c>1.0</c>，映射至 <c>InstCustom.w</c>）。</summary>
        public float Brightness;

        public ARealmPearlRenderData(float seed, float brightness = 1f)
        {
            Seed = seed;
            Brightness = brightness >= 0f ? brightness : 1f;
        }
    }
}
