#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Terraria;

namespace Apotheosis.Runtime.Sigils.Hosting
{
    /// <summary>管理可承载法阵的物品宿主判定规则表。</summary>
    public static class SigilItemHostRules
    {
        private static readonly HashSet<int> _allowedItemTypes = new();
        private static readonly HashSet<int> _deniedItemTypes = new();
        private static readonly List<Func<Item, bool>> _customPredicates = new();

        /// <summary>将指定物品类型加入法阵宿主白名单。</summary>
        public static void AllowItemType(int itemType)
        {
            if (itemType <= 0)
                return;

            _deniedItemTypes.Remove(itemType);
            _allowedItemTypes.Add(itemType);
        }

        /// <summary>将指定物品类型加入法阵宿主黑名单。</summary>
        public static void DenyItemType(int itemType)
        {
            if (itemType <= 0)
                return;

            _allowedItemTypes.Remove(itemType);
            _deniedItemTypes.Add(itemType);
        }

        /// <summary>注册自定义的物品宿主判定谓词。</summary>
        public static void RegisterPredicate(Func<Item, bool> predicate)
        {
            ArgumentNullException.ThrowIfNull(predicate);
            if (!_customPredicates.Contains(predicate))
                _customPredicates.Add(predicate);
        }

        /// <summary>判断指定物品当前是否允许承载法阵。</summary>
        public static bool CanHostSigil([NotNullWhen(true)] Item? item)
        {
            if (item is null || item.IsAir)
                return false;

            // 黑名单优先级最高，先于白名单与自定义谓词拦截。
            if (_deniedItemTypes.Contains(item.type))
                return false;

            if (_allowedItemTypes.Contains(item.type))
                return true;

            for (int i = 0; i < _customPredicates.Count; i++)
            {
                if (_customPredicates[i](item))
                    return true;
            }

            return IsDefaultWeaponHost(item);
        }

        /// <summary>清空全部白名单、黑名单与自定义判定规则。</summary>
        public static void Clear()
        {
            _allowedItemTypes.Clear();
            _deniedItemTypes.Clear();
            _customPredicates.Clear();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsDefaultWeaponHost(Item item)
        {
            // 不限制 maxStack == 1，以兼容 Terraria 1.4.5 同款无词缀武器堆叠。
            return item.damage > 0 && item.ammo == 0 && !item.accessory && !item.consumable && item.pick == 0 && item.axe == 0 && item.hammer == 0;
        }
    }
}
