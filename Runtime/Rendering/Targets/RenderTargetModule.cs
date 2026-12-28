#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using Apotheosis.Runtime.Foundation.Collections;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
#if DEBUG
using log4net;
#endif

namespace Apotheosis.Runtime.Rendering.Targets
{
    /// <summary>渲染目标注册、池化复用、持久目标与 MRT 绑定栈管理模块。</summary>
    public sealed class RenderTargetModule
    {
        private const int FirstDynamicSlot = BuiltInRenderTargets.Count + 1;
        private const int InitialScopeStackCapacity = 16;
        private const int DefaultIdleEvictFrames = 300;
        private const int DefaultMaxIdlePerBucket = 8;

        private sealed class SlotEntry
        {
            public readonly IRenderTarget Target;
            public readonly byte Generation;

            public SlotEntry(IRenderTarget target, byte generation)
            {
                Target = target;
                Generation = generation;
            }
        }

        private struct ScopeFrame
        {
            public RenderTargetBinding[]? SavedBindings;
            public int Token;
        }

        // 2048 定长代际槽表（索引 0=Invalid，1..6=BuiltIn，7..2047=动态槽），不可变条目保证跨线程无锁原子读取
        private readonly SlotEntry?[] _slots = new SlotEntry?[RenderTargetHandle.MaxSlots];
        private readonly byte[] _generations = new byte[RenderTargetHandle.MaxSlots];
        private ValueBuffer<ushort> _freeSlots = new(32, 32);
        private ValueBuffer<ushort> _pendingFreeSlots = new(16, 16);
        private readonly Dictionary<string, RenderTargetHandle> _nameToHandle = new(StringComparer.Ordinal);
        private readonly Dictionary<string, PooledFrameRenderTarget> _channelsByName = new(StringComparer.Ordinal);
        private readonly Dictionary<string, PersistentRenderTarget> _persistentByKey = new(StringComparer.Ordinal);
        private readonly Dictionary<RenderTargetPoolKey, List<PooledEntry>> _idleBuckets = new();
        private readonly IndexedSwapList<PooledEntry> _activeEntries = new(16);
        private readonly List<PooledFrameRenderTarget> _activeChannelsThisFrame = new(8);
        private readonly List<PooledFrameRenderTarget> _endFrameChannelScratch = new(8);
        private readonly object _lock = new();

        // 渲染目标压栈与预分配 2~4 路 MRT 缓冲（仅主线程访问，Unload 时派发到主线程重置）
        private ValueBuffer<ScopeFrame> _scopeStack = new(InitialScopeStackCapacity, InitialScopeStackCapacity);
        private int _nextScopeToken;
        private readonly RenderTargetBinding[] _mrt2 = new RenderTargetBinding[2];
        private readonly RenderTargetBinding[] _mrt3 = new RenderTargetBinding[3];
        private readonly RenderTargetBinding[] _mrt4 = new RenderTargetBinding[4];

        private int _nextNewSlot = FirstDynamicSlot;
        private int _activeCount;
        private int _epoch = 1;
        private int _poolEpoch = 1;
        private int _resolutionEpoch = 1;
        private int _refWidth;
        private int _refHeight;
        private int _idleEvictFrames = DefaultIdleEvictFrames;
        private int _maxIdlePerBucket = DefaultMaxIdlePerBucket;

        private long _estimatedPoolVramBytes;
        private long _totalCreated;
        private long _totalReused;
        private long _totalEvicted;
        private long _resizeRebuilds;
        private int _suspectedLeakCount;
#if DEBUG
        private int _lastWarnedLeakCount;
        private ILog? _logger;
#endif

        public RenderTargetModule()
        {
            RegisterBuiltInsLocked();
        }

        public RenderTargetHandle PreDrawOffscreen => BuiltInRenderTargets.PreDrawOffscreen;
        public RenderTargetHandle AfterTiles => BuiltInRenderTargets.AfterTiles;
        public RenderTargetHandle BeforeProjectiles => BuiltInRenderTargets.BeforeProjectiles;
        public RenderTargetHandle AfterProjectiles => BuiltInRenderTargets.AfterProjectiles;
        public RenderTargetHandle AfterDust => BuiltInRenderTargets.AfterDust;
        public RenderTargetHandle AfterInterface => BuiltInRenderTargets.AfterInterface;

        /// <summary>当前模块加载周期代际号（卸载时递增，用于使跨重载注册凭证失效）。</summary>
        public int Epoch => Volatile.Read(ref _epoch);

        /// <summary>当前存活渲染目标槽位总数（含 6 个内置主屏槽与活跃动态槽）。</summary>
        public int ActiveCount => Volatile.Read(ref _activeCount);

        /// <summary>空闲 RT 超过该帧数未被租借时自动释放（默认 300 帧）。</summary>
        public int IdleEvictFrames
        {
            get => Volatile.Read(ref _idleEvictFrames);
            set => Volatile.Write(ref _idleEvictFrames, Math.Max(1, value));
        }

        /// <summary>同一物理规格桶内最多保留的空闲 RT 数量（默认 8）。</summary>
        public int MaxIdlePerBucket
        {
            get => Volatile.Read(ref _maxIdlePerBucket);
            set => Volatile.Write(ref _maxIdlePerBucket, Math.Max(1, value));
        }

        /// <summary>通过强类型枚举获取内置渲染目标句柄。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RenderTargetHandle Get(BuiltInRenderTarget builtIn) => BuiltInRenderTargets.Get(builtIn);

        /// <summary>通过全局唯一名称获取已注册渲染目标句柄；未注册或已释放时抛出异常。</summary>
        public RenderTargetHandle Get(string name)
        {
            if (TryGetHandle(name, out RenderTargetHandle handle))
                return handle;

            throw new KeyNotFoundException($"未找到名为 \"{name}\" 的已注册渲染目标。");
        }

        /// <summary>尝试通过名称获取已注册渲染目标句柄。</summary>
        public bool TryGetHandle(string name, out RenderTargetHandle handle)
        {
            lock (_lock)
            {
                if (_nameToHandle.TryGetValue(name, out handle)
                    && _slots[handle.Index] is SlotEntry entry
                    && entry.Generation == handle.Generation)
                {
                    return true;
                }
            }

            handle = RenderTargetHandle.Invalid;
            return false;
        }

        /// <summary>注册自定义 <see cref="IRenderTarget"/> 并返回代际句柄（同名活跃时返回已有句柄）。</summary>
        public RenderTargetHandle Register(IRenderTarget target)
        {
            ArgumentNullException.ThrowIfNull(target);
            ArgumentException.ThrowIfNullOrWhiteSpace(target.Name);
            if (RenderManager.IsUnloading)
                return RenderTargetHandle.Invalid;

            lock (_lock)
            {
                if (RenderManager.IsUnloading)
                    return RenderTargetHandle.Invalid;

                return RegisterLocked(target);
            }
        }

        /// <summary>注册自定义 <see cref="IRenderTarget"/>，返回代际句柄并输出一对一注册凭证。</summary>
        public RenderTargetHandle Register(IRenderTarget target, out RenderTargetRegistration registration)
        {
            ArgumentNullException.ThrowIfNull(target);
            ArgumentException.ThrowIfNullOrWhiteSpace(target.Name);
            if (RenderManager.IsUnloading)
            {
                registration = RenderTargetRegistration.Empty;
                return RenderTargetHandle.Invalid;
            }

            lock (_lock)
            {
                if (RenderManager.IsUnloading)
                {
                    registration = RenderTargetRegistration.Empty;
                    return RenderTargetHandle.Invalid;
                }

                RenderTargetHandle handle = RegisterLocked(target);
                registration = new RenderTargetRegistration(this, _epoch, handle);
                return handle;
            }
        }

        /// <summary>注册虚拟主屏渲染目标，返回代际句柄并输出一对一注册凭证（同名虚拟主屏目标调用幂等返回已有句柄）。</summary>
        public RenderTargetHandle RegisterVirtualMainScreen(string name, out RenderTargetRegistration registration)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (RenderManager.IsUnloading)
            {
                registration = RenderTargetRegistration.Empty;
                return RenderTargetHandle.Invalid;
            }

            lock (_lock)
            {
                if (RenderManager.IsUnloading)
                {
                    registration = RenderTargetRegistration.Empty;
                    return RenderTargetHandle.Invalid;
                }

                if (_nameToHandle.TryGetValue(name, out RenderTargetHandle existing)
                    && _slots[existing.Index] is SlotEntry occupied
                    && occupied.Generation == existing.Generation)
                {
                    if (occupied.Target is MainScreenRenderTarget)
                    {
                        registration = new RenderTargetRegistration(this, _epoch, existing);
                        return existing;
                    }

                    throw new InvalidOperationException($"渲染目标名称 \"{name}\" 已被非虚拟主屏目标占用。");
                }

                RenderTargetHandle handle = RegisterLocked(new MainScreenRenderTarget(name));
                registration = new RenderTargetRegistration(this, _epoch, handle);
                return handle;
            }
        }

        /// <summary>注销动态注册的渲染目标槽位，并延迟至帧末回收槽位供下一帧复用。</summary>
        public bool Unregister(RenderTargetHandle handle) => UnregisterCore(handle, checkEpoch: false, expectedEpoch: 0);

        internal bool Unregister(RenderTargetHandle handle, int expectedEpoch) => UnregisterCore(handle, checkEpoch: true, expectedEpoch: expectedEpoch);

        /// <summary>无锁原子检查渲染目标句柄在当前周期内是否仍存活。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsAlive(RenderTargetHandle handle)
        {
            int idx = handle.Index;
            byte gen = handle.Generation;
            if (idx == 0 || gen == 0)
                return false;

            SlotEntry? entry = Volatile.Read(ref _slots[idx]);
            return entry is not null && entry.Generation == gen;
        }

        /// <summary>无锁原子检查渲染目标句柄在指定模块周期内是否仍存活。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsAlive(RenderTargetHandle handle, int expectedEpoch)
        {
            if (Volatile.Read(ref _epoch) != expectedEpoch)
                return false;

            return IsAlive(handle);
        }

        /// <summary>无锁原子解析已注册的 <see cref="IRenderTarget"/>。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGet(RenderTargetHandle handle, [NotNullWhen(true)] out IRenderTarget? target)
        {
            int idx = handle.Index;
            byte gen = handle.Generation;
            if (idx != 0 && gen != 0)
            {
                SlotEntry? entry = Volatile.Read(ref _slots[idx]);
                if (entry is not null && entry.Generation == gen)
                {
                    target = entry.Target;
                    return true;
                }
            }

            target = null;
            return false;
        }

        // ==================== 模式 1：瞬时租借 ====================

        /// <summary>从池中租借一个瞬时渲染目标（仅主线程调用，使用完毕通过 <c>using</c> 立即还池）。</summary>
        public PooledRenderTarget Rent(in RenderTargetDescriptor descriptor)
        {
            GraphicsDevice gd = GetRequiredGraphicsDevice("RenderTargetModule.Rent");
            return Rent(gd, in descriptor);
        }

        /// <summary>从池中租借一个瞬时渲染目标（仅主线程调用，使用完毕通过 <c>using</c> 立即还池）。</summary>
        public PooledRenderTarget Rent(GraphicsDevice graphicsDevice, in RenderTargetDescriptor descriptor)
        {
            ArgumentNullException.ThrowIfNull(graphicsDevice);
            descriptor.Validate(nameof(descriptor));
            RenderManager.Shaders.AssertMainThread("RenderTargetModule.Rent");

            if (RenderManager.IsUnloading || graphicsDevice.IsDisposed)
                return default;

            if (!RentEntryInternal(graphicsDevice, in descriptor, isTransientLease: true, out PooledEntry? entry, out int epoch, out int token))
                return default;

            return new PooledRenderTarget(this, entry, epoch, token);
        }

        // ==================== 模式 2：命名帧通道 ====================

        /// <summary>注册命名帧通道（默认当帧首绑清屏为透明），返回代际句柄供 <c>RenderCommand</c> 直接使用。</summary>
        public RenderTargetHandle RegisterPooledChannel(string name, in RenderTargetDescriptor descriptor)
            => RegisterPooledChannelCore(name, in descriptor, Color.Transparent, createRegistration: false, out _);

        /// <summary>注册命名帧通道（支持自定义首绑清屏色）。</summary>
        public RenderTargetHandle RegisterPooledChannel(string name, in RenderTargetDescriptor descriptor, Color? autoClearColor)
            => RegisterPooledChannelCore(name, in descriptor, autoClearColor, createRegistration: false, out _);

        /// <summary>注册命名帧通道并输出一对一注册凭证（默认当帧首绑清屏为透明）。</summary>
        public RenderTargetHandle RegisterPooledChannel(string name, in RenderTargetDescriptor descriptor, out RenderTargetRegistration registration)
            => RegisterPooledChannelCore(name, in descriptor, Color.Transparent, createRegistration: true, out registration);

        /// <summary>注册命名帧通道并输出一对一注册凭证（支持自定义首绑清屏色）。</summary>
        public RenderTargetHandle RegisterPooledChannel(string name, in RenderTargetDescriptor descriptor, Color? autoClearColor, out RenderTargetRegistration registration)
            => RegisterPooledChannelCore(name, in descriptor, autoClearColor, createRegistration: true, out registration);

        private RenderTargetHandle RegisterPooledChannelCore(string name, in RenderTargetDescriptor descriptor, Color? autoClearColor, bool createRegistration, out RenderTargetRegistration registration)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            descriptor.Validate(nameof(descriptor));
            if (RenderManager.IsUnloading)
            {
                registration = RenderTargetRegistration.Empty;
                return RenderTargetHandle.Invalid;
            }

            lock (_lock)
            {
                if (RenderManager.IsUnloading)
                {
                    registration = RenderTargetRegistration.Empty;
                    return RenderTargetHandle.Invalid;
                }

                if (_channelsByName.TryGetValue(name, out PooledFrameRenderTarget? existing))
                {
                    if (existing.Descriptor != descriptor || existing.AutoClearColor != autoClearColor)
                        throw new InvalidOperationException($"命名帧通道 \"{name}\" 已按不同规格注册，禁止以冲突参数重复注册。");

                    registration = createRegistration ? new RenderTargetRegistration(this, _epoch, existing.Handle) : RenderTargetRegistration.Empty;
                    return existing.Handle;
                }

                if (_nameToHandle.TryGetValue(name, out RenderTargetHandle occupied)
                    && _slots[occupied.Index] is SlotEntry occupiedEntry
                    && occupiedEntry.Generation == occupied.Generation)
                {
                    throw new InvalidOperationException($"渲染目标名称 \"{name}\" 已被非帧通道目标占用。");
                }

                var channel = new PooledFrameRenderTarget(this, name, in descriptor, autoClearColor);
                RenderTargetHandle handle = RegisterLocked(channel);
                channel.Handle = handle;
                _channelsByName[name] = channel;
                registration = createRegistration ? new RenderTargetRegistration(this, _epoch, handle) : RenderTargetRegistration.Empty;
                return handle;
            }
        }

        /// <summary>按名称获取已注册的命名帧通道。</summary>
        public bool TryGetChannel(string name, [NotNullWhen(true)] out PooledFrameRenderTarget? channel)
        {
            lock (_lock)
            {
                return _channelsByName.TryGetValue(name, out channel);
            }
        }

        /// <summary>按句柄获取已注册的命名帧通道。</summary>
        public bool TryGetChannel(RenderTargetHandle handle, [NotNullWhen(true)] out PooledFrameRenderTarget? channel)
        {
            if (TryGet(handle, out IRenderTarget? target) && target is PooledFrameRenderTarget pooled)
            {
                channel = pooled;
                return true;
            }

            channel = null;
            return false;
        }

        // ==================== 模式 3：跨帧持久 RT ====================

        /// <summary>获取或创建按键索引的跨帧持久渲染目标。</summary>
        public PersistentRenderTarget AcquirePersistent(string key, in RenderTargetDescriptor descriptor)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            descriptor.Validate(nameof(descriptor));

            // 纯 CPU 注册，底层 RenderTarget2D 延迟到主线程首次 Resolve 时惰性分配
            lock (_lock)
            {
                if (_persistentByKey.TryGetValue(key, out PersistentRenderTarget? existing))
                {
                    if (existing.Descriptor != descriptor)
                        throw new InvalidOperationException($"跨帧持久 RT \"{key}\" 已按不同规格创建，请先调用 ReleasePersistent 或保持一致参数。");

                    return existing;
                }

                var persistent = new PersistentRenderTarget(this, key, in descriptor);
                _persistentByKey[key] = persistent;
                return persistent;
            }
        }

        /// <summary>尝试按键获取已存在的跨帧持久渲染目标。</summary>
        public bool TryGetPersistent(string key, [NotNullWhen(true)] out PersistentRenderTarget? target)
        {
            lock (_lock)
            {
                return _persistentByKey.TryGetValue(key, out target);
            }
        }

        /// <summary>释放并销毁指定键的跨帧持久渲染目标。</summary>
        public bool ReleasePersistent(string key)
        {
            PersistentRenderTarget? removed;
            lock (_lock)
            {
                if (!_persistentByKey.Remove(key, out removed))
                    return false;

                // 若曾通过 Register 占槽，同步走 Unregister 完整回收槽位与名称索引，杜绝异名泄漏
                if (_nameToHandle.TryGetValue(key, out RenderTargetHandle handle)
                    && _slots[handle.Index] is SlotEntry slotEntry
                    && slotEntry.Generation == handle.Generation
                    && ReferenceEquals(slotEntry.Target, removed))
                {
                    UnregisterLocked(handle);
                }
            }

            removed.Dispose();
            return true;
        }

        // ==================== 渲染目标作用域栈（1~4 路 MRT 预分配压栈） ====================

        /// <summary>压栈切换至单个渲染目标（传 <c>null</c> 表示后备缓冲），退出作用域自动恢复原绑定。</summary>
        public RenderTargetScope Push(RenderTarget2D? target)
            => PushScopeInternal(GetRequiredGraphicsDevice("RenderTargetModule.Push"), 1, target, null, null, null);

        /// <summary>压栈切换至单个渲染目标（传 <c>null</c> 表示后备缓冲），退出作用域自动恢复原绑定。</summary>
        public RenderTargetScope Push(GraphicsDevice graphicsDevice, RenderTarget2D? target)
            => PushScopeInternal(graphicsDevice, 1, target, null, null, null);

        /// <summary>压栈切换至 2 路 MRT 渲染目标，退出作用域自动恢复原绑定。</summary>
        public RenderTargetScope Push(RenderTarget2D rt0, RenderTarget2D rt1)
            => PushScopeInternal(GetRequiredGraphicsDevice("RenderTargetModule.Push"), 2, rt0, rt1, null, null);

        /// <summary>压栈切换至 2 路 MRT 渲染目标，退出作用域自动恢复原绑定。</summary>
        public RenderTargetScope Push(GraphicsDevice graphicsDevice, RenderTarget2D rt0, RenderTarget2D rt1)
            => PushScopeInternal(graphicsDevice, 2, rt0, rt1, null, null);

        /// <summary>压栈切换至 3 路 MRT 渲染目标，退出作用域自动恢复原绑定。</summary>
        public RenderTargetScope Push(RenderTarget2D rt0, RenderTarget2D rt1, RenderTarget2D rt2)
            => PushScopeInternal(GetRequiredGraphicsDevice("RenderTargetModule.Push"), 3, rt0, rt1, rt2, null);

        /// <summary>压栈切换至 3 路 MRT 渲染目标，退出作用域自动恢复原绑定。</summary>
        public RenderTargetScope Push(GraphicsDevice graphicsDevice, RenderTarget2D rt0, RenderTarget2D rt1, RenderTarget2D rt2)
            => PushScopeInternal(graphicsDevice, 3, rt0, rt1, rt2, null);

        /// <summary>压栈切换至 4 路 MRT 渲染目标，退出作用域自动恢复原绑定。</summary>
        public RenderTargetScope Push(RenderTarget2D rt0, RenderTarget2D rt1, RenderTarget2D rt2, RenderTarget2D rt3)
            => PushScopeInternal(GetRequiredGraphicsDevice("RenderTargetModule.Push"), 4, rt0, rt1, rt2, rt3);

        /// <summary>压栈切换至 4 路 MRT 渲染目标，退出作用域自动恢复原绑定。</summary>
        public RenderTargetScope Push(GraphicsDevice graphicsDevice, RenderTarget2D rt0, RenderTarget2D rt1, RenderTarget2D rt2, RenderTarget2D rt3)
            => PushScopeInternal(graphicsDevice, 4, rt0, rt1, rt2, rt3);

        // ==================== 遥测与主动回收 ====================

        /// <summary>立即在主线程释放池中全部空闲 RT，返回释放数量。</summary>
        public int EvictIdleTargets()
        {
            RenderManager.Shaders.AssertMainThread("RenderTargetModule.EvictIdleTargets");

            int evicted = 0;
            lock (_lock)
            {
                foreach (List<PooledEntry> bucket in _idleBuckets.Values)
                {
                    for (int i = 0; i < bucket.Count; i++)
                    {
                        DisposePooledEntryOnMainThreadLocked(bucket[i]);
                        evicted++;
                    }
                    bucket.Clear();
                }

                _idleBuckets.Clear();
                _totalEvicted += evicted;
            }

            return evicted;
        }

        /// <summary>获取当前 RT 池与持久目标的统计快照。</summary>
        public RenderTargetStats GetStats()
        {
            lock (_lock)
            {
                int activeTransient = 0;
                int activeChannel = 0;
                for (int i = 0; i < _activeEntries.Count; i++)
                {
                    if (_activeEntries[i].IsTransientLease)
                        activeTransient++;
                    else
                        activeChannel++;
                }

                int idleCount = 0;
                foreach (List<PooledEntry> bucket in _idleBuckets.Values)
                    idleCount += bucket.Count;

                long persistentBytes = 0;
                foreach (PersistentRenderTarget persistent in _persistentByKey.Values)
                    persistentBytes += persistent.EstimatedBytes;

                return new RenderTargetStats(_refWidth, _refHeight, activeTransient, activeChannel, idleCount, _channelsByName.Count, _persistentByKey.Count,
                    _estimatedPoolVramBytes, persistentBytes, _totalCreated, _totalReused, _totalEvicted, _resizeRebuilds, _suspectedLeakCount);
            }
        }

        // ==================== 内部协作接口 ====================

        internal bool IsLeaseValid(PooledEntry entry, int poolEpoch, int leaseToken)
        {
            return Volatile.Read(ref _poolEpoch) == poolEpoch && entry.InUse && entry.LeaseToken == leaseToken && !entry.IsDisposed && !entry.Target.IsDisposed;
        }

        internal bool TryRentForChannel(GraphicsDevice gd, in RenderTargetDescriptor descriptor, [NotNullWhen(true)] out PooledEntry? entry, out int epoch, out int token)
        {
            return RentEntryInternal(gd, in descriptor, isTransientLease: false, out entry, out epoch, out token);
        }

        internal void TrackActiveChannel(PooledFrameRenderTarget channel)
        {
            lock (_lock)
            {
                if (!RenderManager.IsUnloading)
                    _activeChannelsThisFrame.Add(channel);
            }
        }

        internal RenderTargetPoolKey ResolveDescriptorKey(GraphicsDevice gd, in RenderTargetDescriptor descriptor)
        {
            UpdateReferenceResolution(gd);
            lock (_lock)
            {
                return descriptor.ResolveKey(Math.Max(1, _refWidth), Math.Max(1, _refHeight));
            }
        }

        internal void NotifyPersistentRebuilt()
        {
            lock (_lock)
            {
                _resizeRebuilds++;
            }
        }

        internal void ReturnLease(PooledEntry entry, int poolEpoch, int leaseToken)
        {
            // 卸载或重载后的陈旧句柄静默忽略，防止污染新周期池状态
            if (Volatile.Read(ref _poolEpoch) != poolEpoch)
                return;

            RenderTarget2D? toDispose = null;

            lock (_lock)
            {
                if (_poolEpoch != poolEpoch || !entry.InUse || entry.LeaseToken != leaseToken)
                    return;

                entry.InUse = false;
                entry.LeaseToken++;
                _activeEntries.Remove(entry);

                if (entry.IsDisposed || entry.Target.IsDisposed)
                {
                    if (!entry.IsDisposed)
                    {
                        entry.IsDisposed = true;
                        _estimatedPoolVramBytes = Math.Max(0, _estimatedPoolVramBytes - entry.EstimatedBytes);
                    }
                    return;
                }

                // 租借期间若发生窗口缩放，旧分辨率屏幕比例 RT 归还时直接淘汰，避免在池中滞留 300 帧
                if (entry.IsScreenRelative && entry.ResolutionEpoch != _resolutionEpoch)
                {
                    toDispose = MarkEntryForDisposalLocked(entry);
                    _totalEvicted++;
                }
                else
                {
                    if (!_idleBuckets.TryGetValue(entry.Key, out List<PooledEntry>? bucket))
                    {
                        bucket = new List<PooledEntry>(4);
                        _idleBuckets[entry.Key] = bucket;
                    }

                    if (bucket.Count >= Volatile.Read(ref _maxIdlePerBucket))
                    {
                        toDispose = MarkEntryForDisposalLocked(entry);
                        _totalEvicted++;
                    }
                    else
                    {
                        entry.LastReturnedFrame = RenderManager.FrameId;
                        bucket.Add(entry);
                    }
                }
            }

            // 兼容后台 ModSystem.Unload() 触发的归还：真正需要释放 GPU 资源时派发到主线程
            GpuResourceHelper.DisposeOnMainThread(toDispose);
        }

        internal void PopScope(GraphicsDevice gd, int expectedDepth, int expectedToken)
        {
            RenderManager.Shaders.AssertMainThread("RenderTargetModule.PopScope");

            int depth = _scopeStack.Count;
            if (expectedToken == 0 || expectedDepth < 0 || expectedDepth >= depth)
                return;

            ref ScopeFrame targetFrame = ref _scopeStack[expectedDepth];
            if (targetFrame.Token != expectedToken)
                return;

            // 若内层作用域遗漏释放，自动回卷清理内层栈帧并恢复当前外层保存的绑定，避免整帧卡死
            if (expectedDepth < depth - 1)
            {
#if DEBUG
                int leakedCount = (depth - 1) - expectedDepth;
                _logger?.Warn($"[RenderTargetModule] 检测到 {leakedCount} 层嵌套 RenderTargetScope 未按序释放，已自动回卷恢复外层绑定。");
#endif
                for (int i = depth - 1; i > expectedDepth; i--)
                {
                    _scopeStack[i] = default;
                }
            }

            RenderTargetBinding[]? saved = targetFrame.SavedBindings;
            targetFrame = default;
            _scopeStack.SetCount(expectedDepth);

            if (!gd.IsDisposed)
            {
                // 若先前保存的外层目标已被释放（如中途切分辨率重建），安全回退到后备缓冲
                bool canRestore = saved is { Length: > 0 };
                if (canRestore)
                {
                    for (int i = 0; i < saved!.Length; i++)
                    {
                        if (saved[i].RenderTarget is null || saved[i].RenderTarget.IsDisposed)
                        {
                            canRestore = false;
                            break;
                        }
                    }
                }

                if (canRestore)
                    gd.SetRenderTargets(saved);
                else
                    gd.SetRenderTarget(null);
            }

            RenderManager.InvalidateViewContext();
        }

        internal void EndFrame()
        {
            RenderManager.Shaders.AssertMainThread("RenderTargetModule.EndFrame");

            // 1. 锁内摘取本帧活跃命名帧通道，锁外归还物理 RT
            _endFrameChannelScratch.Clear();
            lock (_lock)
            {
                if (_activeChannelsThisFrame.Count > 0)
                {
                    _endFrameChannelScratch.AddRange(_activeChannelsThisFrame);
                    _activeChannelsThisFrame.Clear();
                }
            }

            for (int i = 0; i < _endFrameChannelScratch.Count; i++)
                _endFrameChannelScratch[i].EndFrameReturn();
            _endFrameChannelScratch.Clear();

            ulong currentFrame = RenderManager.FrameId;
            ulong evictThreshold = (ulong)Volatile.Read(ref _idleEvictFrames);

            lock (_lock)
            {
                // 2. 淘汰连续闲置超过阈值的空闲 RT，并裁剪空桶避免字典膨胀
                foreach (List<PooledEntry> bucket in _idleBuckets.Values)
                {
                    for (int i = bucket.Count - 1; i >= 0; i--)
                    {
                        PooledEntry entry = bucket[i];
                        bool stale = currentFrame >= entry.LastReturnedFrame && (currentFrame - entry.LastReturnedFrame) > evictThreshold;
                        if (stale || entry.Target.IsDisposed)
                        {
                            bucket.RemoveAt(i);
                            DisposePooledEntryOnMainThreadLocked(entry);
                            _totalEvicted++;
                        }
                    }
                }
                PruneEmptyBucketsLocked();

                // 3. 统计跨帧未归还的瞬时 Rent 租借（命名帧通道已在步骤 1 归还，持久 RT 不在 _activeEntries 中）
                int transientLeaks = 0;
                for (int i = 0; i < _activeEntries.Count; i++)
                {
                    if (_activeEntries[i].IsTransientLease)
                        transientLeaks++;
                }

                _suspectedLeakCount = transientLeaks;
#if DEBUG
                if (transientLeaks > 0 && transientLeaks != _lastWarnedLeakCount)
                {
                    _lastWarnedLeakCount = transientLeaks;
                    _logger?.Warn($"[RenderTargetModule] 检测到 {transientLeaks} 个瞬时 Rent RenderTarget 跨帧未归还，请检查是否遗漏 using / Dispose()。");
                }
                else if (transientLeaks == 0)
                {
                    _lastWarnedLeakCount = 0;
                }
#endif

                // 4. 将本帧注销的动态目标槽位统一归还空闲表复用（RenderManager 保证 Commands.EndFrame 先于此执行）
                if (_pendingFreeSlots.Count > 0)
                {
                    _freeSlots.AddRange(_pendingFreeSlots.AsReadOnlySpan());
                    _pendingFreeSlots.Clear(clearReferences: false);
                }
            }
        }

#if DEBUG
        internal void SetLogger(ILog? logger) => _logger = logger;
#endif

        internal void ResetForLoad()
        {
            lock (_lock)
            {
                _pendingFreeSlots.Clear(clearReferences: false);
                for (int i = 1; i < FirstDynamicSlot; i++)
                {
                    if (_slots[i] is null)
                    {
                        RegisterBuiltInsLocked();
                        break;
                    }
                }
            }
        }

        internal void Unload()
        {
            List<IRenderTarget>? targetsToDispose = null;
            List<RenderTarget2D>? poolRtsToDispose = null;

            lock (_lock)
            {
                Interlocked.Increment(ref _epoch);
                Interlocked.Increment(ref _poolEpoch);
                _resolutionEpoch++;

                for (int i = 0; i < RenderTargetHandle.MaxSlots; i++)
                {
                    SlotEntry? entry = _slots[i];
                    if (entry is not null)
                    {
                        IRenderTarget target = entry.Target;
                        // PersistentRenderTarget 统一由 _persistentByKey 收集释放，避免重复入队
                        if (!target.IsMainScreen && target is not PersistentRenderTarget)
                        {
                            targetsToDispose ??= new List<IRenderTarget>();
                            targetsToDispose.Add(target);
                        }

                        if (i >= FirstDynamicSlot)
                            _generations[i] = NextGeneration(entry.Generation);

                        Volatile.Write(ref _slots[i], null);
                    }
                }

                foreach (PersistentRenderTarget persistent in _persistentByKey.Values)
                {
                    targetsToDispose ??= new List<IRenderTarget>();
                    targetsToDispose.Add(persistent);
                }

                for (int i = 0; i < _activeEntries.Count; i++)
                {
                    PooledEntry entry = _activeEntries[i];
                    entry.InUse = false;
                    entry.IsDisposed = true;
                    poolRtsToDispose ??= new List<RenderTarget2D>();
                    poolRtsToDispose.Add(entry.Target);
                }

                foreach (List<PooledEntry> bucket in _idleBuckets.Values)
                {
                    for (int i = 0; i < bucket.Count; i++)
                    {
                        PooledEntry entry = bucket[i];
                        entry.IsDisposed = true;
                        poolRtsToDispose ??= new List<RenderTarget2D>();
                        poolRtsToDispose.Add(entry.Target);
                    }
                }

                _nameToHandle.Clear();
                _channelsByName.Clear();
                _persistentByKey.Clear();
                _activeEntries.Clear();
                _idleBuckets.Clear();
                _activeChannelsThisFrame.Clear();
                _freeSlots.Clear(clearReferences: false);
                _pendingFreeSlots.Clear(clearReferences: false);
                _nextNewSlot = FirstDynamicSlot;
                Volatile.Write(ref _activeCount, 0);

                _refWidth = 0;
                _refHeight = 0;
                _estimatedPoolVramBytes = 0;
                _totalCreated = 0;
                _totalReused = 0;
                _totalEvicted = 0;
                _resizeRebuilds = 0;
                _suspectedLeakCount = 0;
#if DEBUG
                _lastWarnedLeakCount = 0;
#endif
            }

            // 仅主线程访问的 _scopeStack / _mrt2..4 以及 GPU 释放全部派发至主线程执行，杜绝后台线程竞态
            GpuResourceHelper.RunOnMainThread(() =>
            {
                _scopeStack.Clear(clearReferences: true);
                Array.Clear(_mrt2);
                Array.Clear(_mrt3);
                Array.Clear(_mrt4);
                _endFrameChannelScratch.Clear();

                if (targetsToDispose is not null)
                {
                    for (int i = 0; i < targetsToDispose.Count; i++)
                        GpuResourceHelper.DisposeSafe(targetsToDispose[i]);
                }

                if (poolRtsToDispose is not null)
                {
                    for (int i = 0; i < poolRtsToDispose.Count; i++)
                        GpuResourceHelper.DisposeSafe(poolRtsToDispose[i]);
                }
            });
        }

        // ==================== 内部实现 ====================

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte NextGeneration(byte generation)
            => generation >= RenderTargetHandle.MaxGeneration ? (byte)1 : (byte)(generation + 1);

        private bool UnregisterCore(RenderTargetHandle handle, bool checkEpoch, int expectedEpoch)
        {
            // 拒绝无效句柄与固定内置槽位（1..6）
            if (handle.Index < FirstDynamicSlot || handle.Generation == 0)
                return false;

            if (checkEpoch && Volatile.Read(ref _epoch) != expectedEpoch)
                return false;

            lock (_lock)
            {
                if (checkEpoch && _epoch != expectedEpoch)
                    return false;

                return UnregisterLocked(handle);
            }
        }

        private bool UnregisterLocked(RenderTargetHandle handle)
        {
            int idx = handle.Index;
            byte gen = handle.Generation;
            if (idx < FirstDynamicSlot || gen == 0)
                return false;

            SlotEntry? entry = _slots[idx];
            if (entry is null || entry.Generation != gen)
                return false;

            Volatile.Write(ref _slots[idx], null);
            if (_nameToHandle.TryGetValue(entry.Target.Name, out RenderTargetHandle mapped) && mapped == handle)
                _nameToHandle.Remove(entry.Target.Name);
            if (entry.Target is PooledFrameRenderTarget channel
                && _channelsByName.TryGetValue(channel.Name, out PooledFrameRenderTarget? mappedChannel)
                && ReferenceEquals(mappedChannel, channel))
            {
                _channelsByName.Remove(channel.Name);
            }

            _generations[idx] = NextGeneration(gen);
            Interlocked.Decrement(ref _activeCount);

            // 延迟到本帧末 EndFrame 再归还 _freeSlots，防止同帧新目标复用该索引导致串绘
            ushort slotIndex = (ushort)idx;
            _pendingFreeSlots.Add(in slotIndex);
            return true;
        }

        private RenderTargetHandle RegisterLocked(IRenderTarget target)
        {
            if (_nameToHandle.TryGetValue(target.Name, out RenderTargetHandle existing))
            {
                SlotEntry? existingEntry = _slots[existing.Index];
                if (existingEntry is not null && existingEntry.Generation == existing.Generation)
                    return existing;

                _nameToHandle.Remove(target.Name);
            }

            // 优先复用已注销动态目标归还的空闲槽位，仅在空闲表为空时推进 _nextNewSlot 分配新槽
            ushort slotIndex;
            if (_freeSlots.Count > 0)
            {
                int lastIdx = _freeSlots.Count - 1;
                slotIndex = _freeSlots[lastIdx];
                _freeSlots.SetCount(lastIdx, clearReferences: false);
            }
            else
            {
                if (_nextNewSlot >= RenderTargetHandle.MaxSlots)
                    throw new InvalidOperationException($"渲染目标数量已达 RenderTargetHandle 上限 ({RenderTargetHandle.MaxSlots})。");

                slotIndex = (ushort)_nextNewSlot++;
            }

            byte gen = _generations[slotIndex];
            if (gen == 0)
            {
                gen = 1;
                _generations[slotIndex] = 1;
            }

            RenderTargetHandle handle = RenderTargetHandle.Create(slotIndex, gen);
            Volatile.Write(ref _slots[slotIndex], new SlotEntry(target, gen));
            _nameToHandle[target.Name] = handle;
            Interlocked.Increment(ref _activeCount);
            return handle;
        }

        private bool RentEntryInternal(GraphicsDevice gd, in RenderTargetDescriptor descriptor, bool isTransientLease, [NotNullWhen(true)] out PooledEntry? entry, out int epoch, out int token)
        {
            UpdateReferenceResolution(gd);

            lock (_lock)
            {
                if (RenderManager.IsUnloading || gd.IsDisposed)
                {
                    entry = null;
                    epoch = 0;
                    token = 0;
                    return false;
                }

                epoch = _poolEpoch;
                RenderTargetPoolKey key = descriptor.ResolveKey(Math.Max(1, _refWidth), Math.Max(1, _refHeight));

                // 优先从同规格空闲栈顶弹出（LIFO 保持热点对象在 GPU 显存中）
                if (_idleBuckets.TryGetValue(key, out List<PooledEntry>? bucket))
                {
                    while (bucket.Count > 0)
                    {
                        int lastIdx = bucket.Count - 1;
                        PooledEntry candidate = bucket[lastIdx];
                        bucket.RemoveAt(lastIdx);

                        if (candidate.IsDisposed || candidate.Target.IsDisposed)
                        {
                            DisposePooledEntryOnMainThreadLocked(candidate);
                            continue;
                        }

                        candidate.IsScreenRelative = descriptor.IsScreenRelative;
                        candidate.ResolutionEpoch = _resolutionEpoch;
                        candidate.InUse = true;
                        candidate.IsTransientLease = isTransientLease;
                        candidate.LeasedFrame = RenderManager.FrameId;
                        candidate.LeaseToken++;
                        _activeEntries.Add(candidate);

                        _totalReused++;
                        entry = candidate;
                        token = candidate.LeaseToken;
                        return true;
                    }
                }

                var rt = new RenderTarget2D(gd, key.Width, key.Height, key.MipMap, key.Format, key.DepthFormat, key.MultiSampleCount, key.Usage);
                var created = new PooledEntry(key, rt, descriptor.IsScreenRelative)
                {
                    ResolutionEpoch = _resolutionEpoch,
                    InUse = true,
                    IsTransientLease = isTransientLease,
                    LeasedFrame = RenderManager.FrameId,
                    LeaseToken = 1,
                };

                _activeEntries.Add(created);
                _totalCreated++;
                _estimatedPoolVramBytes += created.EstimatedBytes;

                entry = created;
                token = created.LeaseToken;
                return true;
            }
        }

        private void UpdateReferenceResolution(GraphicsDevice gd)
        {
            int width;
            int height;

            RenderTarget2D? screenTarget = Main.screenTarget;
            if (screenTarget is not null && !screenTarget.IsDisposed && screenTarget.Width > 0 && screenTarget.Height > 0)
            {
                width = screenTarget.Width;
                height = screenTarget.Height;
            }
            else
            {
                PresentationParameters pp = gd.PresentationParameters;
                width = Math.Max(1, pp.BackBufferWidth);
                height = Math.Max(1, pp.BackBufferHeight);
            }

            lock (_lock)
            {
                if (RenderManager.IsUnloading || (_refWidth == width && _refHeight == height))
                    return;

                bool wasInitialized = _refWidth > 0 && _refHeight > 0;
                _refWidth = width;
                _refHeight = height;

                if (!wasInitialized)
                    return;

                // 窗口分辨率变化时递增代际并立即清理旧尺寸的屏幕比例空闲 RT，固定像素 RT 保持不动
                _resolutionEpoch++;
                _resizeRebuilds++;
                foreach (List<PooledEntry> bucket in _idleBuckets.Values)
                {
                    for (int i = bucket.Count - 1; i >= 0; i--)
                    {
                        PooledEntry entry = bucket[i];
                        if (entry.IsScreenRelative)
                        {
                            bucket.RemoveAt(i);
                            DisposePooledEntryOnMainThreadLocked(entry);
                            _totalEvicted++;
                        }
                    }
                }
                PruneEmptyBucketsLocked();
            }
        }

        private RenderTargetScope PushScopeInternal(GraphicsDevice gd, int targetCount, RenderTarget2D? rt0, RenderTarget2D? rt1, RenderTarget2D? rt2, RenderTarget2D? rt3)
        {
            ArgumentNullException.ThrowIfNull(gd);
            RenderManager.Shaders.AssertMainThread("RenderTargetModule.Push");

            if (RenderManager.IsUnloading || gd.IsDisposed)
                return default;

            // 先校验全部目标有效性再操作 GPU 与栈状态，避免异常后栈深度损坏
            if (targetCount == 1)
            {
                if (rt0 is { IsDisposed: true })
                    throw new ObjectDisposedException(nameof(rt0), "无法绑定已释放的 RenderTarget2D。");
            }
            else
            {
                ValidateMrtTarget(rt0, nameof(rt0));
                ValidateMrtTarget(rt1, nameof(rt1));
                if (targetCount >= 3)
                    ValidateMrtTarget(rt2, nameof(rt2));
                if (targetCount >= 4)
                    ValidateMrtTarget(rt3, nameof(rt3));
            }

            RenderTargetBinding[] prevBindings = gd.GetRenderTargets();

            switch (targetCount)
            {
                case 1:
                    gd.SetRenderTarget(rt0);
                    break;
                case 2:
                    try
                    {
                        _mrt2[0] = new RenderTargetBinding(rt0!);
                        _mrt2[1] = new RenderTargetBinding(rt1!);
                        gd.SetRenderTargets(_mrt2);
                    }
                    finally { Array.Clear(_mrt2); }
                    break;
                case 3:
                    try
                    {
                        _mrt3[0] = new RenderTargetBinding(rt0!);
                        _mrt3[1] = new RenderTargetBinding(rt1!);
                        _mrt3[2] = new RenderTargetBinding(rt2!);
                        gd.SetRenderTargets(_mrt3);
                    }
                    finally { Array.Clear(_mrt3); }
                    break;
                case 4:
                    try
                    {
                        _mrt4[0] = new RenderTargetBinding(rt0!);
                        _mrt4[1] = new RenderTargetBinding(rt1!);
                        _mrt4[2] = new RenderTargetBinding(rt2!);
                        _mrt4[3] = new RenderTargetBinding(rt3!);
                        gd.SetRenderTargets(_mrt4);
                    }
                    finally { Array.Clear(_mrt4); }
                    break;
            }

            int depth = _scopeStack.Count;
            int token = ++_nextScopeToken;
            if (token == 0)
                token = ++_nextScopeToken;

            ref ScopeFrame frame = ref _scopeStack.AddRef();
            frame.SavedBindings = prevBindings;
            frame.Token = token;

            RenderManager.InvalidateViewContext();
            return new RenderTargetScope(this, gd, depth, token);
        }

        private static void ValidateMrtTarget(RenderTarget2D? rt, string paramName)
        {
            ArgumentNullException.ThrowIfNull(rt, paramName);
            if (rt.IsDisposed)
                throw new ObjectDisposedException(paramName, "无法将已释放的 RenderTarget2D 绑定至 MRT。");
        }

        private RenderTarget2D? MarkEntryForDisposalLocked(PooledEntry entry)
        {
            if (entry.IsDisposed)
                return null;

            entry.IsDisposed = true;
            _estimatedPoolVramBytes = Math.Max(0, _estimatedPoolVramBytes - entry.EstimatedBytes);
            return entry.Target;
        }

        private void DisposePooledEntryOnMainThreadLocked(PooledEntry entry)
        {
            RenderTarget2D? rt = MarkEntryForDisposalLocked(entry);
            GpuResourceHelper.DisposeSafe(rt);
        }

        private void PruneEmptyBucketsLocked()
        {
            // .NET Core 3.0+ 保证遍历 Dictionary 期间直接 Remove 不使枚举器失效
            foreach (KeyValuePair<RenderTargetPoolKey, List<PooledEntry>> kv in _idleBuckets)
            {
                if (kv.Value.Count == 0)
                    _idleBuckets.Remove(kv.Key);
            }
        }

        private static GraphicsDevice GetRequiredGraphicsDevice(string caller)
        {
            GraphicsDevice? gd = Main.graphics?.GraphicsDevice;
            if (gd is null || gd.IsDisposed)
                throw new InvalidOperationException($"{caller} 调用时 GraphicsDevice 尚未就绪或已释放。");

            return gd;
        }

        private void RegisterBuiltInsLocked()
        {
            RegisterFixedBuiltInLocked(BuiltInRenderTarget.PreDrawOffscreen, BuiltInRenderTargetNames.PreDrawOffscreen);
            RegisterFixedBuiltInLocked(BuiltInRenderTarget.AfterTiles, BuiltInRenderTargetNames.AfterTiles);
            RegisterFixedBuiltInLocked(BuiltInRenderTarget.BeforeProjectiles, BuiltInRenderTargetNames.BeforeProjectiles);
            RegisterFixedBuiltInLocked(BuiltInRenderTarget.AfterProjectiles, BuiltInRenderTargetNames.AfterProjectiles);
            RegisterFixedBuiltInLocked(BuiltInRenderTarget.AfterDust, BuiltInRenderTargetNames.AfterDust);
            RegisterFixedBuiltInLocked(BuiltInRenderTarget.AfterInterface, BuiltInRenderTargetNames.AfterInterface);
        }

        private void RegisterFixedBuiltInLocked(BuiltInRenderTarget id, string name)
        {
            RenderTargetHandle handle = BuiltInRenderTargets.Get(id);
            int slot = handle.Index;
            var target = new MainScreenRenderTarget(name);
            _generations[slot] = 1;
            if (_slots[slot] is null)
                Interlocked.Increment(ref _activeCount);
            Volatile.Write(ref _slots[slot], new SlotEntry(target, 1));
            _nameToHandle[name] = handle;
        }
    }
}
