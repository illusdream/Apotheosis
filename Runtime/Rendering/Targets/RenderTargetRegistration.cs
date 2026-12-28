#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Apotheosis.Runtime.Rendering.Targets
{
    /// <summary>动态渲染目标的一对一生命周期注册凭证，仅供注册所有者查询与注销。</summary>
    public sealed class RenderTargetRegistration : IDisposable
    {
        internal static readonly RenderTargetRegistration Empty = new();

        private readonly RenderTargetModule? _module;
        private readonly int _moduleEpoch;
        private readonly RenderTargetHandle _handle;
        private int _disposed;

        private RenderTargetRegistration()
        {
            _disposed = 1;
        }

        internal RenderTargetRegistration(RenderTargetModule module, int moduleEpoch, RenderTargetHandle handle)
        {
            _module = module;
            _moduleEpoch = moduleEpoch;
            _handle = handle;
        }

        /// <summary>该注册凭证对应的渲染目标在当前加载周期内是否仍存活。</summary>
        public bool IsActive
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Volatile.Read(ref _disposed) == 0 && _module is not null && _module.IsAlive(_handle, _moduleEpoch);
        }

        /// <summary>无锁尝试获取存活的渲染目标句柄；已注销或跨卸载周期时返回 <c>false</c>。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetHandle(out RenderTargetHandle handle)
        {
            if (Volatile.Read(ref _disposed) == 0 && _module is not null && _module.IsAlive(_handle, _moduleEpoch))
            {
                handle = _handle;
                return true;
            }

            handle = RenderTargetHandle.Invalid;
            return false;
        }

        /// <summary>幂等注销所绑定的渲染目标槽位。</summary>
        public void Unregister()
        {
            // 严格一次性注销，防止 5-bit 代际回绕 + LIFO 复用后误杀无关新目标
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _module?.Unregister(_handle, _moduleEpoch);
        }

        /// <inheritdoc />
        public void Dispose() => Unregister();
    }
}
