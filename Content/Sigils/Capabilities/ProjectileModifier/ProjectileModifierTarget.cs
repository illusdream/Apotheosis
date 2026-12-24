#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Projectiles.Modifiers;

namespace Apotheosis.Content.Sigils.Capabilities.ProjectileModifier
{
    /// <summary>向弹幕修饰类法阵效果暴露按通道隐藏句柄的受控读写视图。</summary>
    public ref struct ProjectileModifierTarget
    {
        private readonly ProjectileModifierContainer _container;
        private readonly ref ProjectileModifierHandle[]? _handles;
        private readonly ulong _currentTick;

        /// <summary>绑定指定弹幕修饰容器、按 KindId 索引的句柄槽数组与当前帧号。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ProjectileModifierTarget(ProjectileModifierContainer container, ref ProjectileModifierHandle[]? handles, ulong currentTick)
        {
            ArgumentNullException.ThrowIfNull(container);
            _container = container;
            _handles = ref handles;
            _currentTick = currentTick;
        }

        /// <summary>读取当前目标上指定数据通道的活跃修饰槽位副本。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGet<TData>(out ProjectileModifierSlot<TData> slot) where TData : struct
        {
            if (ProjectileModifierRegistry.TryGetKindId<TData>(out int kindId) && _handles is ProjectileModifierHandle[] handles && (uint)kindId < (uint)handles.Length && handles[kindId].IsValid)
                return _container.TryGet(handles[kindId], _currentTick, out slot);

            slot = default;
            return false;
        }

        /// <summary>设置或原地刷新当前目标上指定数据通道的修饰槽位。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetOrRefresh<TData>(in TData data, int durationTicks, int shots) where TData : struct
        {
            if (!ProjectileModifierRegistry.TryGetKindId<TData>(out int kindId))
                return;

            // 句柄数组按注册 KindId 懒分配与倍增扩容，免去字典查表与类型反射。
            if (_handles is null)
                _handles = new ProjectileModifierHandle[Math.Max(4, kindId + 1)];
            else if (kindId >= _handles.Length)
                Array.Resize(ref _handles, Math.Max(_handles.Length * 2, kindId + 1));

            _container.SetOrRefresh(ref _handles[kindId], in data, durationTicks, shots);
        }

        /// <summary>移除当前目标上指定数据通道的修饰槽位。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Remove<TData>() where TData : struct
        {
            if (ProjectileModifierRegistry.TryGetKindId<TData>(out int kindId) && _handles is ProjectileModifierHandle[] handles && (uint)kindId < (uint)handles.Length && handles[kindId].IsValid)
                return _container.Remove(ref handles[kindId]);

            return false;
        }
    }
}
