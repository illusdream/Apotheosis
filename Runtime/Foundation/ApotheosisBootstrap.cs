#nullable enable

using Apotheosis.Runtime.Animation.Skeleton.Adapters;
using Apotheosis.Runtime.Timeline;

namespace Apotheosis.Runtime.Foundation
{
    /// <summary>收口跨宿主纯托管核心注册表的一次性初始化入口。</summary>
    public static partial class ApotheosisBootstrap
    {
        private static bool _initialized;

        /// <summary>幂等初始化多态序列化、属性绑定、原版骨架编解码器与时间轴输入注册表。</summary>
        public static void EnsureCoreRegistriesInitialized()
        {
            if (_initialized)
                return;

            // 按明确顺序收口纯托管注册，供主 Mod 与外置编辑器共享；全部成功后再置位，避免异常锁死重试。
            InitPolymorphicSerialization();
            InitBindings();
            VanillaPlayerRig.EnsureCodecsRegistered();
            TimelineInputRegistry.RegisterAssembly(typeof(ApotheosisBootstrap).Assembly);
            _initialized = true;
        }

        static partial void InitPolymorphicSerialization();
        static partial void InitBindings();
    }
}
