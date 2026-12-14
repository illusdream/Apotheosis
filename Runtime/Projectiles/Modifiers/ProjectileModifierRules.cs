#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Terraria;
using Terraria.ID;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>弹幕修饰策略的确定性静态规则表与零副作用策略解析器。</summary>
    public static class ProjectileModifierRules
    {
        private static readonly int[] VanillaExcluded = { ProjectileID.PortalGun, ProjectileID.PortalGunBolt, ProjectileID.PortalGunGate, ProjectileID.LastPrismLaser, ProjectileID.MedusaHeadRay };
        private static readonly int[] VanillaSourceRelayTypes =
        {
            ProjectileID.Phantasm, ProjectileID.VortexBeater, ProjectileID.LaserMachinegun, ProjectileID.ChargedBlasterCannon, ProjectileID.Celeb2Weapon, ProjectileID.DD2PhoenixBow,
        };
        private static readonly int[] VanillaNumericOnlyTypes =
        {
            ProjectileID.LastPrism, ProjectileID.MedusaHead, ProjectileID.ChargedBlasterLaser, ProjectileID.Arkhalis, ProjectileID.Terragrim, ProjectileID.PiercingStarlight,
            ProjectileID.SolarWhipSword, ProjectileID.FinalFractal, ProjectileID.JoustingLance, ProjectileID.ShadowJoustingLance, ProjectileID.HallowJoustingLance, ProjectileID.NightsEdge,
            ProjectileID.TrueNightsEdge, ProjectileID.Excalibur, ProjectileID.TrueExcalibur, ProjectileID.TerraBlade2, ProjectileID.TheHorsemansBlade,
        };

        private static readonly HashSet<int> _excluded = new();
        private static readonly HashSet<int> _sourceRelay = new();
        private static readonly HashSet<int> _numericOnly = new();
        private static readonly HashSet<int> _full = new();
        private static byte[] _cache = Array.Empty<byte>();
        private static bool _dirty;
        private static bool _vanillaDefaultsRegistered;

        /// <summary>按指定策略登记弹幕类型（同类型多方登记按 Excluded &gt; SourceRelay &gt; NumericOnly &gt; Full 确定性仲裁）。</summary>
        public static void Register(int projectileType, ProjectileModifierPolicy policy)
        {
            if (projectileType <= 0 || projectileType > ushort.MaxValue)
                return;

            HashSet<int>? target = policy switch
            {
                ProjectileModifierPolicy.Full => _full,
                ProjectileModifierPolicy.NumericOnly => _numericOnly,
                ProjectileModifierPolicy.SourceRelay => _sourceRelay,
                ProjectileModifierPolicy.Excluded => _excluded,
                _ => null,
            };
            if (target is not null && target.Add(projectileType))
                _dirty = true;
        }

        /// <summary>将弹幕类型登记为完全排除。</summary>
        public static void RegisterExcluded(int projectileType) => Register(projectileType, ProjectileModifierPolicy.Excluded);
        /// <summary>将弹幕类型登记为血缘中继发射器。</summary>
        public static void RegisterSourceRelay(int projectileType) => Register(projectileType, ProjectileModifierPolicy.SourceRelay);
        /// <summary>将弹幕类型登记为仅基础数值修饰。</summary>
        public static void RegisterNumericOnly(int projectileType) => Register(projectileType, ProjectileModifierPolicy.NumericOnly);
        /// <summary>将弹幕类型登记为完整修饰。</summary>
        public static void RegisterFull(int projectileType) => Register(projectileType, ProjectileModifierPolicy.Full);

        /// <summary>移除指定弹幕类型在全部策略集合中的登记记录。</summary>
        public static void Unregister(int projectileType)
        {
            if (projectileType <= 0 || projectileType > ushort.MaxValue)
                return;

            if (_excluded.Remove(projectileType) | _sourceRelay.Remove(projectileType) | _numericOnly.Remove(projectileType) | _full.Remove(projectileType))
                _dirty = true;
        }

        /// <summary>清空全部规则集合、查询缓存并重置原版默认登记标记。</summary>
        public static void Clear()
        {
            _excluded.Clear();
            _sourceRelay.Clear();
            _numericOnly.Clear();
            _full.Clear();
            _cache = Array.Empty<byte>();
            _dirty = false;
            _vanillaDefaultsRegistered = false;
        }

        /// <summary>幂等登记原版封闭例外弹幕策略。</summary>
        public static void RegisterVanillaDefaults()
        {
            if (_vanillaDefaultsRegistered)
                return;

            _vanillaDefaultsRegistered = true;
            // 非攻击传送门体及从父体实时覆写伤害的子光束：直接排除避免误耗次数或双倍结算。
            for (int i = 0; i < VanillaExcluded.Length; i++)
                RegisterExcluded(VanillaExcluded[i]);
            // 原版握持发射器控制器：本体不吃修饰与扣次，仅将发射血缘透传给子真弹幕。
            for (int i = 0; i < VanillaSourceRelayTypes.Length; i++)
                RegisterSourceRelay(VanillaSourceRelayTypes[i]);
            // 原版父体覆写子伤发射器、持续激光束、固定手持挥砍剑影与栓系攻击体：仅允许安全基础数值修饰。
            for (int i = 0; i < VanillaNumericOnlyTypes.Length; i++)
                RegisterNumericOnly(VanillaNumericOnlyTypes[i]);
        }

        /// <summary>O(1) 查询指定弹幕类型已登记的策略，未登记时返回 <see cref="ProjectileModifierPolicy.Unset"/>。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ProjectileModifierPolicy GetRegisteredPolicy(int projectileType)
        {
            if (projectileType <= 0 || projectileType > ushort.MaxValue)
                return ProjectileModifierPolicy.Unset;
            if (_dirty)
                EnsureCacheBaked();

            byte[] cache = _cache;
            return projectileType < cache.Length ? (ProjectileModifierPolicy)cache[projectileType] : ProjectileModifierPolicy.Unset;
        }

        /// <summary>对运行时弹幕实例执行零副作用策略解析。</summary>
        public static ProjectileModifierPolicy ResolvePolicy(Projectile? projectile)
        {
            if (projectile is null || projectile.type <= ProjectileID.None || projectile.owner < 0 || projectile.owner >= Main.maxPlayers)
                return ProjectileModifierPolicy.Excluded;
            if ((projectile.hostile && !projectile.friendly) || projectile.minion || projectile.sentry)
                return ProjectileModifierPolicy.Excluded;

            int type = projectile.type;
            if (IsTrueInArray(Main.projHook, type) || IsTrueInArray(Main.projPet, type))
                return ProjectileModifierPolicy.Excluded;

            ProjectileModifierPolicy registered = GetRegisteredPolicy(type);
            if (registered != ProjectileModifierPolicy.Unset)
                return registered;
            if (IsVanillaNumericOnlyFallback(projectile))
                return ProjectileModifierPolicy.NumericOnly;
            if (!projectile.friendly || projectile.damage <= 0)
                return ProjectileModifierPolicy.SourceRelay;

            return projectile.velocity.LengthSquared() < 0.0001f ? ProjectileModifierPolicy.NumericOnly : ProjectileModifierPolicy.Full;
        }

        private static void EnsureCacheBaked()
        {
            int maxType = MaxInSet(_excluded, MaxInSet(_sourceRelay, MaxInSet(_numericOnly, MaxInSet(_full, -1))));
            if (maxType < 0)
            {
                _cache = Array.Empty<byte>();
                _dirty = false;
                return;
            }

            byte[] cache = _cache.Length > maxType ? _cache : new byte[maxType + 1];
            Array.Clear(cache, 0, cache.Length);
            // 按优先级从低到高覆盖写入，确保 Excluded > SourceRelay > NumericOnly > Full。
            BakeSet(cache, _full, (byte)ProjectileModifierPolicy.Full);
            BakeSet(cache, _numericOnly, (byte)ProjectileModifierPolicy.NumericOnly);
            BakeSet(cache, _sourceRelay, (byte)ProjectileModifierPolicy.SourceRelay);
            BakeSet(cache, _excluded, (byte)ProjectileModifierPolicy.Excluded);
            _cache = cache;
            _dirty = false;
        }

        private static int MaxInSet(HashSet<int> set, int currentMax)
        {
            foreach (int type in set)
                if (type > currentMax)
                    currentMax = type;
            return currentMax;
        }

        private static void BakeSet(byte[] cache, HashSet<int> set, byte value)
        {
            foreach (int type in set)
                cache[type] = value;
        }

        private static bool IsVanillaNumericOnlyFallback(Projectile projectile)
        {
            // 仅对原版封闭集合应用 aiStyle 兜底，不对自定义 Mod 弹幕猜测 aiStyle。
            int type = projectile.type;
            if (type >= ProjectileID.Count)
                return false;
            if (IsTrueInArray(ProjectileID.Sets.IsAWhip, type) || IsPositiveInArray(ProjectileID.Sets.YoyosLifeTimeMultiplier, type))
                return true;

            return projectile.aiStyle switch
            {
                ProjAIStyleID.Harpoon or ProjAIStyleID.Flail or ProjAIStyleID.Spear or ProjAIStyleID.Drill or ProjAIStyleID.Flairon or ProjAIStyleID.HeldProjectile
                    or ProjAIStyleID.ThickLaser or ProjAIStyleID.Yoyo or ProjAIStyleID.SleepyOctopod or ProjAIStyleID.PoleSmash or ProjAIStyleID.ForwardStab
                    or ProjAIStyleID.ShortSword or ProjAIStyleID.Whip or ProjAIStyleID.FirstFractal or ProjAIStyleID.Zenith or ProjAIStyleID.NightsEdge => true,
                _ => false,
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsTrueInArray(bool[]? flags, int index) => flags is not null && (uint)index < (uint)flags.Length && flags[index];
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsPositiveInArray(float[]? values, int index) => values is not null && (uint)index < (uint)values.Length && values[index] > 0f;
    }
}
