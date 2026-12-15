#nullable enable

using System;
using System.Runtime.CompilerServices;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>稳态零 GC 弹幕修饰统一容器，按注册通道懒分配管理全部内置与自定义修饰。</summary>
    public sealed class ProjectileModifierContainer
    {
        private IProjectileModifierChannel?[]? _channels;
        private ushort _nextHandle = 1;

        /// <summary>是否存在至少一条活跃修饰槽位。</summary>
        public bool HasActive
        {
            get
            {
                if (_channels is IProjectileModifierChannel?[] channels)
                    for (int i = 0; i < channels.Length; i++)
                        if (channels[i] is { IsEmpty: false }) return true;
                return false;
            }
        }

        /// <summary>全部通道内的活跃槽位总数。</summary>
        public int Count
        {
            get
            {
                int total = 0;
                if (_channels is IProjectileModifierChannel?[] channels)
                    for (int i = 0; i < channels.Length; i++)
                        if (channels[i] is IProjectileModifierChannel ch) total += ch.Count;
                return total;
            }
        }

        /// <summary>向已注册的修饰通道追加匿名槽位。</summary>
        public void Add<TData>(in TData data, int durationTicks = -1, int shots = -1) where TData : struct
        {
            if (durationTicks != 0 && shots != 0 && ProjectileModifierRegistry.TryGetKindId<TData>(out int kindId))
                GetOrCreateChannel<TData>(kindId).Add(in data, durationTicks, shots);
        }

        /// <summary>按句柄原地刷新对应通道槽位，未找到时清除旧槽并自动发号追加；周期/次数为 0 或未注册时移除旧槽。</summary>
        public void SetOrRefresh<TData>(ref ProjectileModifierHandle handle, in TData data, int durationTicks = -1, int shots = -1) where TData : struct
        {
            if (durationTicks == 0 || shots == 0 || !ProjectileModifierRegistry.TryGetKindId<TData>(out int kindId)) { Remove(ref handle); return; }
            ProjectileModifierChannel<TData> channel = GetOrCreateChannel<TData>(kindId);
            if (handle.IsValid)
            {
                if (channel.TryRefresh(handle, in data, durationTicks, shots)) return;
                // 跨通道刷新或旧槽已过期时先全容器清理，杜绝原通道遗留僵尸槽。
                Remove(ref handle);
            }
            ProjectileModifierHandle allocated = AllocateHandle();
            if (!allocated.IsValid) { handle = ProjectileModifierHandle.Invalid; return; }
            handle = allocated;
            channel.AddWithHandle(allocated, in data, durationTicks, shots);
        }

        /// <summary>按句柄读取指定通道的活跃修饰槽位副本。</summary>
        public bool TryGet<TData>(ProjectileModifierHandle handle, ulong currentTick, out ProjectileModifierSlot<TData> slot) where TData : struct
        {
            if (handle.IsValid && ProjectileModifierRegistry.TryGetKindId<TData>(out int kindId) && GetChannel(kindId) is ProjectileModifierChannel<TData> channel)
                return channel.TryGet(handle, currentTick, out slot);

            slot = default;
            return false;
        }

        /// <summary>按句柄移除对应活跃槽位并将句柄清回无效态，返回是否实际移除了存活槽位。</summary>
        public bool Remove(ref ProjectileModifierHandle handle)
        {
            if (!handle.IsValid) return false;
            ProjectileModifierHandle target = handle;
            handle = ProjectileModifierHandle.Invalid;
            if (_channels is IProjectileModifierChannel?[] channels)
                for (int i = 0; i < channels.Length; i++)
                    if (channels[i] is { IsEmpty: false } ch && ch.Remove(target)) return true;
            return false;
        }

        /// <summary>推进全部非空通道一帧生命周期并清理已到期槽位。</summary>
        public void Tick(ulong currentTick)
        {
            if (_channels is IProjectileModifierChannel?[] channels)
                for (int i = 0; i < channels.Length; i++)
                    if (channels[i] is { IsEmpty: false } ch) ch.Tick(currentTick);
        }

        /// <summary>清空全部通道槽位并保留已分配通道复用。</summary>
        public void Clear()
        {
            if (_channels is IProjectileModifierChannel?[] channels)
                for (int i = 0; i < channels.Length; i++) channels[i]?.Clear();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal IProjectileModifierChannel? GetChannel(int kindId)
            => _channels is IProjectileModifierChannel?[] channels && (uint)kindId < (uint)channels.Length ? channels[kindId] : null;

        private ProjectileModifierChannel<TData> GetOrCreateChannel<TData>(int kindId) where TData : struct
        {
            if (_channels is null) _channels = new IProjectileModifierChannel?[Math.Max(4, kindId + 1)];
            else if (kindId >= _channels.Length) Array.Resize(ref _channels, Math.Max(_channels.Length * 2, kindId + 1));
            if (_channels[kindId] is ProjectileModifierChannel<TData> existing) return existing;
            var created = new ProjectileModifierChannel<TData>();
            _channels[kindId] = created;
            return created;
        }

        private ProjectileModifierHandle AllocateHandle()
        {
            // 单调递增发号，跳过 0 与极罕见回绕时仍存活的槽位句柄，避免跨通道撞号。
            for (int attempt = 0; attempt < ushort.MaxValue; attempt++)
            {
                ushort candidate = _nextHandle++;
                if (candidate == 0) candidate = _nextHandle++;
                var handle = new ProjectileModifierHandle(candidate);
                if (!ContainsHandleInAnyChannel(handle)) return handle;
            }
            return ProjectileModifierHandle.Invalid;
        }

        private bool ContainsHandleInAnyChannel(ProjectileModifierHandle handle)
        {
            if (_channels is IProjectileModifierChannel?[] channels)
                for (int i = 0; i < channels.Length; i++)
                    if (channels[i] is { IsEmpty: false } ch && ch.ContainsHandle(handle)) return true;
            return false;
        }
    }
}
