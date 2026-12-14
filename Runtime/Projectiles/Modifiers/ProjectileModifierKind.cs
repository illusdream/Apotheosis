#nullable enable

using System;
using System.Runtime.CompilerServices;
using Terraria;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>弹幕修饰通道的非泛型抽象基类，内置与自定义修饰共用同一管线契约。</summary>
    public abstract class ProjectileModifierKind
    {
        /// <summary>注册时分配的连续通道 ID（未注册时为 -1）。</summary>
        public int KindId { get; internal set; } = -1;
        /// <summary>当前通道唯一绑定的值类型载荷。</summary>
        public abstract Type DataType { get; }
        /// <summary>管线执行顺序（升序执行，默认 0，同值按 KindId 稳定排序）。</summary>
        public virtual int Order => 0;
        /// <summary>是否允许在 <see cref="ProjectileModifierPolicy.NumericOnly"/> 策略下生效。</summary>
        public virtual bool SupportsNumericOnly => false;

        /// <summary>判定当前修饰通道在指定弹幕接入策略下是否允许生效与扣次。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool CanApply(ProjectileModifierPolicy policy) => policy == ProjectileModifierPolicy.Full || (policy == ProjectileModifierPolicy.NumericOnly && SupportsNumericOnly);

        internal abstract IProjectileModifierChannel CreateChannel();
        internal abstract void ResetCache();
        internal abstract void ApplyFromContainers(ProjectileModifierContainer? playerContainer, ProjectileModifierContainer? itemContainer, ref ProjectileModifierContext context, ulong currentTick);
    }

    /// <summary>带值类型数据载荷的通用弹幕修饰通道基类。</summary>
    public abstract class ProjectileModifierKind<TData> : ProjectileModifierKind where TData : struct
    {
        public sealed override Type DataType => typeof(TData);
        /// <summary>聚合起始默认值。</summary>
        protected virtual TData DefaultData => default;
        /// <summary>将单条槽位数据累加至栈上聚合结果。</summary>
        protected abstract void Accumulate(ref TData combined, in TData addition);
        /// <summary>将聚合结果应用到单枚弹幕（默认自动作用于主弹及全部已生成分裂副弹）。</summary>
        protected virtual void ApplyToProjectile(Projectile projectile, in TData data, in ProjectileModifierContext context) { }

        /// <summary>在弹幕出生管线中应用聚合修饰，默认同步作用于主弹幕与全部分裂副弹幕。</summary>
        protected virtual void ApplyOnSpawn(in TData data, ref ProjectileModifierContext context)
        {
            ApplyToProjectile(context.PrimaryProjectile, in data, in context);
            ReadOnlySpan<int> splits = context.SplitIndices;
            if (splits.Length == 0 || Main.projectile is not Projectile[] projs) return;
            int limit = Math.Min(Main.maxProjectiles, projs.Length);
            for (int i = 0; i < splits.Length; i++)
                if ((uint)splits[i] < (uint)limit && projs[splits[i]] is { active: true } split)
                    ApplyToProjectile(split, in data, in context);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void AccumulateInto(ref TData combined, in TData addition) => Accumulate(ref combined, in addition);
        internal sealed override IProjectileModifierChannel CreateChannel() => new ProjectileModifierChannel<TData>();
        internal sealed override void ResetCache() => ProjectileModifierRegistry.ResetCache<TData>();

        internal sealed override void ApplyFromContainers(ProjectileModifierContainer? playerContainer, ProjectileModifierContainer? itemContainer,
            ref ProjectileModifierContext context, ulong currentTick)
        {
            // 先执行策略与存活门控，确保 NumericOnly 或已失活主弹绝不消耗槽位次数。
            if (!CanApply(context.Policy) || context.PrimaryProjectile is not { active: true }) return;
            TData combined = DefaultData;
            bool collected = false;
            if (playerContainer?.GetChannel(KindId) is ProjectileModifierChannel<TData> playerCh) collected |= playerCh.CollectAndConsume(currentTick, this, ref combined);
            if (itemContainer?.GetChannel(KindId) is ProjectileModifierChannel<TData> itemCh) collected |= itemCh.CollectAndConsume(currentTick, this, ref combined);
            if (collected) ApplyOnSpawn(in combined, ref context);
        }
    }
}
