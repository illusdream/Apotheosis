#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Animation.Hosting;
using Apotheosis.Runtime.Animation.Serialization;
using Apotheosis.Runtime.Animation.Skeleton.Adapters;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.PostProcess;
using Terraria;

namespace Apotheosis.DebugTool.LiveLink
{
    /// <summary>描述一个可供 Live Link 发现与访问的活体目标元数据。</summary>
    public sealed class LiveLinkTargetEntry
    {
        private readonly Action<TimelineCompiler, string> _bindSlot;

        /// <summary>目标唯一标识。</summary>
        public string Id { get; }

        /// <summary>面板展示用名称。</summary>
        public string DisplayName { get; }

        /// <summary>目标对象的 CLR 类型名。</summary>
        public string TypeName { get; }

        /// <summary>目标分类（<c>builtin</c>、<c>custom</c> 或 <c>animation_runtime</c>）。</summary>
        public string Kind { get; }

        /// <summary>构造活体目标元数据条目。</summary>
        public LiveLinkTargetEntry(string id, string displayName, string typeName, string kind, Action<TimelineCompiler, string> bindSlot)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
            ArgumentException.ThrowIfNullOrWhiteSpace(typeName);
            ArgumentException.ThrowIfNullOrWhiteSpace(kind);
            ArgumentNullException.ThrowIfNull(bindSlot);

            Id = id;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? id : displayName;
            TypeName = typeName;
            Kind = kind;
            _bindSlot = bindSlot;
        }

        /// <summary>无反射地将该目标类型绑定到时间轴编译器的指定槽位。</summary>
        public void BindSlotToCompiler(TimelineCompiler compiler, string slotId)
        {
            ArgumentNullException.ThrowIfNull(compiler);
            ArgumentException.ThrowIfNullOrWhiteSpace(slotId);
            _bindSlot(compiler, slotId);
        }
    }

    /// <summary>表示已解析完成的活体目标元数据及其实例引用。</summary>
    public sealed class LiveLinkTargetResolution
    {
        /// <summary>目标元数据条目。</summary>
        public LiveLinkTargetEntry Entry { get; }

        /// <summary>目标活体对象实例。</summary>
        public object Target { get; }

        /// <summary>构造活体目标解析结果。</summary>
        public LiveLinkTargetResolution(LiveLinkTargetEntry entry, object target)
        {
            Entry = entry ?? throw new ArgumentNullException(nameof(entry));
            Target = target ?? throw new ArgumentNullException(nameof(target));
        }

        /// <summary>无反射地将该目标类型绑定到时间轴编译器的指定槽位。</summary>
        public void BindSlotToCompiler(TimelineCompiler compiler, string slotId) => Entry.BindSlotToCompiler(compiler, slotId);
    }

    /// <summary>统一管理 Live Link 内置与自定义活体目标的弱引用注册表。</summary>
    public static class LiveLinkTargets
    {
        /// <summary>内置后处理 Bloom 配置目标标识。</summary>
        public const string PostProcessBloomId = "postprocess:bloom";

        /// <summary>内置后处理扭曲配置目标标识。</summary>
        public const string PostProcessDistortionId = "postprocess:distortion";

        /// <summary>内置后处理颜色调整配置目标标识。</summary>
        public const string PostProcessColorAdjustmentsId = "postprocess:color_adjustments";

        /// <summary>内置后处理分离色调配置目标标识。</summary>
        public const string PostProcessSplitToningId = "postprocess:split_toning";

        /// <summary>内置后处理 Bloom 动画运行时目标标识。</summary>
        public const string PostProcessBloomAnimId = "postprocess:bloom_anim";

        /// <summary>内置后处理扭曲动画运行时目标标识。</summary>
        public const string PostProcessDistortionAnimId = "postprocess:distortion_anim";

        /// <summary>内置后处理颜色调整动画运行时目标标识。</summary>
        public const string PostProcessColorAdjustmentsAnimId = "postprocess:color_adjustments_anim";

        /// <summary>内置后处理分离色调动画运行时目标标识。</summary>
        public const string PostProcessSplitToningAnimId = "postprocess:split_toning_anim";

        /// <summary>内置本地玩家骨架适配器目标标识。</summary>
        public const string PlayerRigId = "player:rig";

        /// <summary>内置本地玩家动画运行时目标标识。</summary>
        public const string PlayerAnimId = "player:anim";

        /// <summary>内置目标分类名。</summary>
        public const string KindBuiltIn = "builtin";

        /// <summary>自定义目标分类名。</summary>
        public const string KindCustom = "custom";

        /// <summary>动画运行时目标分类名。</summary>
        public const string KindAnimationRuntime = "animation_runtime";

        private static readonly LiveLinkTargetEntry PostProcessBloomEntry = CreateBuiltInEntry<BloomSettings>(PostProcessBloomId, "后处理 / Bloom", KindBuiltIn);
        private static readonly LiveLinkTargetEntry PostProcessDistortionEntry = CreateBuiltInEntry<DistortionSettings>(PostProcessDistortionId, "后处理 / Distortion", KindBuiltIn);
        private static readonly LiveLinkTargetEntry PostProcessColorAdjustmentsEntry = CreateBuiltInEntry<ColorAdjustmentsSettings>(PostProcessColorAdjustmentsId, "后处理 / ColorAdjustments", KindBuiltIn);
        private static readonly LiveLinkTargetEntry PostProcessSplitToningEntry = CreateBuiltInEntry<SplitToningSettings>(PostProcessSplitToningId, "后处理 / SplitToning", KindBuiltIn);
        private static readonly LiveLinkTargetEntry PostProcessBloomAnimEntry = CreateBuiltInEntry<AnimationRuntime>(PostProcessBloomAnimId, "后处理 / Bloom (Anim)", KindAnimationRuntime);
        private static readonly LiveLinkTargetEntry PostProcessDistortionAnimEntry = CreateBuiltInEntry<AnimationRuntime>(PostProcessDistortionAnimId, "后处理 / Distortion (Anim)", KindAnimationRuntime);
        private static readonly LiveLinkTargetEntry PostProcessColorAdjustmentsAnimEntry =
            CreateBuiltInEntry<AnimationRuntime>(PostProcessColorAdjustmentsAnimId, "后处理 / ColorAdjustments (Anim)", KindAnimationRuntime);
        private static readonly LiveLinkTargetEntry PostProcessSplitToningAnimEntry =
            CreateBuiltInEntry<AnimationRuntime>(PostProcessSplitToningAnimId, "后处理 / SplitToning (Anim)", KindAnimationRuntime);
        private static readonly LiveLinkTargetEntry PlayerRigEntry = CreateBuiltInEntry<VanillaPlayerRig>(PlayerRigId, "本地玩家 / VanillaPlayerRig", KindBuiltIn);
        private static readonly LiveLinkTargetEntry PlayerAnimEntry = CreateBuiltInEntry<AnimationRuntime>(PlayerAnimId, "本地玩家 / AnimationRuntime", KindAnimationRuntime);

        private static readonly object SyncLock = new();
        private static readonly OrderedDictionary<string, CustomRegistration> CustomRegistrations = new(StringComparer.Ordinal);
        private static bool _terrariaMainUnavailable;

        /// <summary>以弱引用方式注册自定义活体目标，并捕获零反射的时间轴槽位绑定委托。</summary>
        public static void Register<TTarget>(string id, string displayName, TTarget target) where TTarget : class
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
            ArgumentNullException.ThrowIfNull(target);

            string typeName = typeof(TTarget).FullName ?? typeof(TTarget).Name;
            string kind = typeof(AnimationRuntime).IsAssignableFrom(typeof(TTarget)) ? KindAnimationRuntime : KindCustom;
            // 在泛型调用点直接捕获 BindSlot<TTarget>，避免时间轴编译时使用反射。
            LiveLinkTargetEntry entry = new(id, displayName, typeName, kind, static (compiler, slotId) => compiler.BindSlot<TTarget>(slotId));
            CustomRegistration registration = new(entry, new WeakReference<object>(target));

            lock (SyncLock)
                CustomRegistrations[id] = registration;
        }

        /// <summary>注销指定标识的自定义活体目标。</summary>
        public static bool Unregister(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return false;

            lock (SyncLock)
                return CustomRegistrations.Remove(id);
        }

        /// <summary>清空全部自定义活体目标。</summary>
        public static void Clear()
        {
            lock (SyncLock)
                CustomRegistrations.Clear();
        }

        /// <summary>枚举当前所有可用活体目标并自动清理已回收的弱引用。</summary>
        public static List<LiveLinkTargetEntry> GetSnapshot()
        {
            List<LiveLinkTargetEntry> results = new();
            FillSnapshot(results);
            return results;
        }

        /// <summary>将当前所有可用活体目标填充至调用方列表并自动清理已回收的弱引用。</summary>
        public static void FillSnapshot(List<LiveLinkTargetEntry> destination)
        {
            ArgumentNullException.ThrowIfNull(destination);
            destination.Clear();

            destination.Add(PostProcessBloomEntry);
            destination.Add(PostProcessDistortionEntry);
            destination.Add(PostProcessColorAdjustmentsEntry);
            destination.Add(PostProcessSplitToningEntry);
            destination.Add(PostProcessBloomAnimEntry);
            destination.Add(PostProcessDistortionAnimEntry);
            destination.Add(PostProcessColorAdjustmentsAnimEntry);
            destination.Add(PostProcessSplitToningAnimEntry);

            // 枚举阶段仅检测玩家是否处于世界内，不触发 PlayerAnimationModPlayer 的懒初始化。
            if (TryGetActiveLocalPlayer() is not null)
            {
                destination.Add(PlayerRigEntry);
                destination.Add(PlayerAnimEntry);
            }

            lock (SyncLock)
            {
                if (CustomRegistrations.Count == 0)
                    return;

                List<string>? deadKeys = null;
                foreach (KeyValuePair<string, CustomRegistration> pair in CustomRegistrations)
                {
                    if (pair.Value.TargetRef.TryGetTarget(out _))
                    {
                        destination.Add(pair.Value.Entry);
                    }
                    else
                    {
                        deadKeys ??= new List<string>();
                        deadKeys.Add(pair.Key);
                    }
                }

                if (deadKeys is not null)
                {
                    for (int i = 0; i < deadKeys.Count; i++)
                        CustomRegistrations.Remove(deadKeys[i]);
                }
            }
        }

        /// <summary>按目标标识尝试解析活体对象实例。</summary>
        public static bool TryResolve(string id, [NotNullWhen(true)] out LiveLinkTargetResolution? resolution)
        {
            resolution = null;
            if (string.IsNullOrWhiteSpace(id))
                return false;

            switch (id)
            {
                case PostProcessBloomId:
                    resolution = new LiveLinkTargetResolution(PostProcessBloomEntry, RenderManager.PostProcess.Bloom);
                    return true;
                case PostProcessDistortionId:
                    resolution = new LiveLinkTargetResolution(PostProcessDistortionEntry, RenderManager.PostProcess.Distortion);
                    return true;
                case PostProcessColorAdjustmentsId:
                    resolution = new LiveLinkTargetResolution(PostProcessColorAdjustmentsEntry, RenderManager.PostProcess.ColorAdjustments);
                    return true;
                case PostProcessSplitToningId:
                    resolution = new LiveLinkTargetResolution(PostProcessSplitToningEntry, RenderManager.PostProcess.SplitToning);
                    return true;
                case PostProcessBloomAnimId:
                    resolution = new LiveLinkTargetResolution(PostProcessBloomAnimEntry, RenderManager.PostProcess.BloomAnimation);
                    return true;
                case PostProcessDistortionAnimId:
                    resolution = new LiveLinkTargetResolution(PostProcessDistortionAnimEntry, RenderManager.PostProcess.DistortionAnimation);
                    return true;
                case PostProcessColorAdjustmentsAnimId:
                    resolution = new LiveLinkTargetResolution(PostProcessColorAdjustmentsAnimEntry, RenderManager.PostProcess.ColorAdjustmentsAnimation);
                    return true;
                case PostProcessSplitToningAnimId:
                    resolution = new LiveLinkTargetResolution(PostProcessSplitToningAnimEntry, RenderManager.PostProcess.SplitToningAnimation);
                    return true;
                case PlayerRigId:
                    if (TryGetPlayerAnimationHost(out PlayerAnimationModPlayer? rigHost))
                    {
                        resolution = new LiveLinkTargetResolution(PlayerRigEntry, rigHost.GetOrCreateRig());
                        return true;
                    }
                    return false;
                case PlayerAnimId:
                    if (TryGetPlayerAnimationHost(out PlayerAnimationModPlayer? animHost))
                    {
                        resolution = new LiveLinkTargetResolution(PlayerAnimEntry, animHost.GetOrCreateRuntime());
                        return true;
                    }
                    return false;
            }

            lock (SyncLock)
            {
                if (!CustomRegistrations.TryGetValue(id, out CustomRegistration? registration))
                    return false;

                if (registration.TargetRef.TryGetTarget(out object? target))
                {
                    resolution = new LiveLinkTargetResolution(registration.Entry, target);
                    return true;
                }

                CustomRegistrations.Remove(id);
                return false;
            }
        }

        /// <summary>按目标标识解析活体对象实例，不存在或已回收时返回 <see langword="null"/>。</summary>
        public static LiveLinkTargetResolution? Resolve(string id) => TryResolve(id, out LiveLinkTargetResolution? resolution) ? resolution : null;

        /// <summary>尝试将后处理属性目标标识映射到其对应的动画运行时目标标识。</summary>
        public static bool TryGetPostProcessAnimTargetId(string targetId, [NotNullWhen(true)] out string? animTargetId)
        {
            animTargetId = targetId switch
            {
                PostProcessBloomId => PostProcessBloomAnimId,
                PostProcessDistortionId => PostProcessDistortionAnimId,
                PostProcessColorAdjustmentsId => PostProcessColorAdjustmentsAnimId,
                PostProcessSplitToningId => PostProcessSplitToningAnimId,
                _ => null,
            };
            return animTargetId is not null;
        }

        /// <summary>在兼容无头测试的前提下判断当前是否处于已加载游戏世界中。</summary>
        public static bool IsInWorld() => TryGetActiveLocalPlayer() is not null;

        /// <summary>在兼容无头测试的前提下获取当前世界名称。</summary>
        public static string GetWorldName()
        {
            if (!IsInWorld())
                return string.Empty;

            return ReadTerrariaWorldNameCore();
        }

        private static LiveLinkTargetEntry CreateBuiltInEntry<TTarget>(string id, string displayName, string kind) where TTarget : class
        {
            string typeName = typeof(TTarget).FullName ?? typeof(TTarget).Name;
            return new LiveLinkTargetEntry(id, displayName, typeName, kind, static (compiler, slotId) => compiler.BindSlot<TTarget>(slotId));
        }

        private static Player? TryGetActiveLocalPlayer()
        {
            if (_terrariaMainUnavailable)
                return null;

            try
            {
                return TryGetActiveLocalPlayerCore();
            }
            catch (TypeInitializationException)
            {
                // 无头测试环境未启动完整 Terraria 引擎时，Terraria.Main 静态构造可能失败，缓存标记后静默回退。
                _terrariaMainUnavailable = true;
                return null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Player? TryGetActiveLocalPlayerCore()
        {
            if (Main.gameMenu)
                return null;

            // 无头测试环境下 Main.player 可能未初始化，避免直接读取 Main.LocalPlayer 触发空引用异常。
            Player[]? players = Main.player;
            int myPlayer = Main.myPlayer;
            if (players is null || (uint)myPlayer >= (uint)players.Length)
                return null;

            Player? player = players[myPlayer];
            if (player is null || !player.active)
                return null;

            return player;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ReadTerrariaWorldNameCore() => Main.worldName ?? string.Empty;

        private static bool TryGetPlayerAnimationHost([NotNullWhen(true)] out PlayerAnimationModPlayer? host)
        {
            host = null;
            Player? player = TryGetActiveLocalPlayer();
            if (player is null)
                return false;

            try
            {
                return player.TryGetModPlayer(out host);
            }
            catch
            {
                host = null;
                return false;
            }
        }

        private sealed class CustomRegistration(LiveLinkTargetEntry entry, WeakReference<object> targetRef)
        {
            public LiveLinkTargetEntry Entry { get; } = entry;
            public WeakReference<object> TargetRef { get; } = targetRef;
        }
    }
}
#endif
