#nullable enable

using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Animation.Serialization;
using Apotheosis.Runtime.Animation.Skeleton;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Foundation.Serialization.Hosting;
using Apotheosis.Runtime.Timeline.Serialization;
using Terraria.ModLoader;

namespace Apotheosis
{
    /// <summary>Apotheosis 模组主入口。</summary>
    public partial class Apotheosis : Mod
    {
        public Apotheosis()
        {
            ConfigureDebugTool();
        }

        /// <summary>双端集中注册核心注册表与内置 JSON 资产解析器。</summary>
        public override void Load()
        {
            ApotheosisBootstrap.EnsureCoreRegistriesInitialized();
            base.Load();

            // 双端无条件注册动画域 JSON 资产解析器，供启动期预加载与按需读取复用。
            JsonAssetManager.RegisterJsonModel<AnimationClip>(".anim");
            JsonAssetManager.RegisterLoader<SkeletonAsset>(".skel", static bytes => JsonSerialization.FromUtf8Bytes<SkeletonData>(bytes).ToAsset());
            JsonAssetManager.RegisterJsonModel<TimelineData>(".timeline");
        }

        partial void ConfigureDebugTool();
    }
}
