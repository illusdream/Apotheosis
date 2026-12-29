#nullable enable

using Apotheosis.Runtime.Particles;
using Terraria;
using Terraria.ModLoader;

namespace Apotheosis.Content.Particles
{
    /// <summary>注册内容层提供的特化粒子硬件实例化渲染系统。</summary>
    public sealed class ParticleContentSystem : ModSystem
    {
        public override void PostSetupContent()
        {
            if (Main.dedServ)
                return;

            ParticleManager.RegisterRenderSystem(new FogRenderSystem());
            ParticleManager.RegisterRenderSystem(new EndGlitchRenderSystem());
            ParticleManager.RegisterRenderSystem(new PhaseWarpRenderSystem());
            ParticleManager.RegisterRenderSystem(new ARealmPearlRenderSystem());
        }
    }
}
