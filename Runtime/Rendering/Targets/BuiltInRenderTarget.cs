#nullable enable

using System.Runtime.CompilerServices;

namespace Apotheosis.Runtime.Rendering.Targets
{
    /// <summary>内置渲染目标枚举，按固定顺序对应 6 个内置主屏刷出阶段。</summary>
    public enum BuiltInRenderTarget : byte
    {
        /// <summary>在主屏绑定前提交离屏预绘制命令。</summary>
        PreDrawOffscreen = 1,
        /// <summary>在物块绘制后提交命令。</summary>
        AfterTiles = 2,
        /// <summary>在弹幕绘制前提交命令。</summary>
        BeforeProjectiles = 3,
        /// <summary>在弹幕绘制后提交命令。</summary>
        AfterProjectiles = 4,
        /// <summary>在尘埃绘制后提交命令。</summary>
        AfterDust = 5,
        /// <summary>在界面绘制后提交命令。</summary>
        AfterInterface = 6,
    }

    /// <summary>内置渲染目标常量句柄表与单向转换入口。</summary>
    public static class BuiltInRenderTargets
    {
        /// <summary>内置固定槽位数量。</summary>
        public const int Count = 6;

        /// <summary>主屏绑定前离屏预绘制内置目标句柄。</summary>
        public static RenderTargetHandle PreDrawOffscreen => RenderTargetHandle.Create((int)BuiltInRenderTarget.PreDrawOffscreen, 1);

        /// <summary>物块绘制后内置目标句柄。</summary>
        public static RenderTargetHandle AfterTiles => RenderTargetHandle.Create((int)BuiltInRenderTarget.AfterTiles, 1);

        /// <summary>弹幕绘制前内置目标句柄。</summary>
        public static RenderTargetHandle BeforeProjectiles => RenderTargetHandle.Create((int)BuiltInRenderTarget.BeforeProjectiles, 1);

        /// <summary>弹幕绘制后内置目标句柄。</summary>
        public static RenderTargetHandle AfterProjectiles => RenderTargetHandle.Create((int)BuiltInRenderTarget.AfterProjectiles, 1);

        /// <summary>尘埃绘制后内置目标句柄。</summary>
        public static RenderTargetHandle AfterDust => RenderTargetHandle.Create((int)BuiltInRenderTarget.AfterDust, 1);

        /// <summary>界面绘制后内置目标句柄。</summary>
        public static RenderTargetHandle AfterInterface => RenderTargetHandle.Create((int)BuiltInRenderTarget.AfterInterface, 1);

        /// <summary>将内置目标枚举转换为对应的固定代际句柄。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static RenderTargetHandle Get(BuiltInRenderTarget target)
            => (uint)target >= 1 && (uint)target <= Count ? RenderTargetHandle.Create((int)target, 1) : RenderTargetHandle.Invalid;

        /// <summary>尝试将渲染目标句柄反向解析为内置目标枚举。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetBuiltIn(RenderTargetHandle handle, out BuiltInRenderTarget builtIn)
        {
            int index = handle.Index;
            if (handle.Generation == 1 && index >= 1 && index <= Count)
            {
                builtIn = (BuiltInRenderTarget)(index);
                return true;
            }

            builtIn = default;
            return false;
        }
    }

    /// <summary>内置渲染目标的标准常量名。</summary>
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
