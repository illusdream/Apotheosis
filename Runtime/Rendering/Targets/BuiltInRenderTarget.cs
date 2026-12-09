#nullable enable

namespace Apotheosis.Runtime.Rendering.Targets
{
    /// <summary>
    /// 内置渲染目标枚举：按固定顺序（0..5）在 <see cref="RenderTargetModule"/> 初始化时自动注册，
    /// 底层均指向 tModLoader 主屏幕目标，区别在于各自的 <see cref="RenderTiming"/> Flush 时机。
    /// </summary>
    public enum BuiltInRenderTarget : byte
    {
        /// <summary>在主屏绑定前提交离屏预绘制命令。</summary>
        PreDrawOffscreen = 0,
        /// <summary>在物块绘制后提交命令。</summary>
        AfterTiles = 1,
        /// <summary>在弹幕绘制前提交命令。</summary>
        BeforeProjectiles = 2,
        /// <summary>在弹幕绘制后提交命令。</summary>
        AfterProjectiles = 3,
        /// <summary>在尘埃绘制后提交命令。</summary>
        AfterDust = 4,
        /// <summary>在界面绘制后提交命令。</summary>
        AfterInterface = 5,
    }

    /// <summary>
    /// 内置渲染目标的标准常量名（配合 <see cref="RenderTargetModule.Get(string)"/> 使用，杜绝手写拼错）。
    /// </summary>
    public static class BuiltInRenderTargetNames
    {
        public const string PreDrawOffscreen = "BuiltIn.PreDrawOffscreen";
        public const string AfterTiles = "BuiltIn.AfterTiles";
        public const string BeforeProjectiles = "BuiltIn.BeforeProjectiles";
        public const string AfterProjectiles = "BuiltIn.AfterProjectiles";
        public const string AfterDust = "BuiltIn.AfterDust";
        public const string AfterInterface = "BuiltIn.AfterInterface";
    }
}
