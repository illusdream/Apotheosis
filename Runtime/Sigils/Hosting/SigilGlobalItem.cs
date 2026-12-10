#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Sigils.Serialization;
using Apotheosis.Runtime.Sigils.Simulation;
using Apotheosis.Runtime.Sigils.Topology;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace Apotheosis.Runtime.Sigils.Hosting
{
    /// <summary>在物品实例上托管法阵静态构筑与写时复制运行态生命周期的全局物品宿主。</summary>
    public sealed class SigilGlobalItem : GlobalItem
    {
        private const string KeyModified = "SigilModified";
        private const string KeySigil = "Sigil";

        private Sigil? _sigil;
        private bool _isSigilShared;
        private SigilRuntime? _runtime;

        public override bool InstancePerEntity => true;

        /// <summary>该物品实例是否已完成法阵改造。</summary>
        public bool IsSigilModified { get; private set; }

        /// <summary>当前关联的存活法阵运行态；未激活或已销毁时为 <c>null</c>。</summary>
        public SigilRuntime? Runtime => SigilManager.IsAlive(_runtime) ? _runtime : null;

        public override bool AppliesToEntity(Item entity, bool lateInstantiation) => lateInstantiation && SigilItemHostRules.CanHostSigil(entity);

        /// <summary>尝试获取当前物品存活的法阵运行态。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetRuntime([NotNullWhen(true)] out SigilRuntime? runtime)
        {
            if (SigilManager.IsAlive(_runtime))
            {
                runtime = _runtime;
                return true;
            }

            runtime = null;
            return false;
        }

        internal void EnableSigilModification() => IsSigilModified = true;

        /// <summary>只读查看物品当前持有的静态法阵实例，不触发写时复制。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Sigil? PeekSigil() => _sigil;

        /// <summary>获取用于编辑的独占静态法阵实例；若处于共享状态则先分离拷贝。</summary>
        public bool TryGetSigilForEdit([NotNullWhen(true)] out Sigil? sigil)
        {
            if (!IsSigilModified)
            {
                sigil = null;
                return false;
            }

            if (_sigil is null)
            {
                _sigil = new Sigil();
                _isSigilShared = false;
            }
            else if (_isSigilShared)
            {
                DetachSharedSigil(destroyActiveRuntime: true);
            }

            sigil = _sigil;
            return true;
        }

        public override bool CanStack(Item destination, Item source)
        {
            if (IsSigilModified)
                return false;

            if (source is not null && source.TryGetGlobalItem(out SigilGlobalItem? sourceGlobal) && sourceGlobal is not null && sourceGlobal.IsSigilModified)
                return false;

            return true;
        }

        public override GlobalItem Clone(Item? from, Item to)
        {
            var clone = (SigilGlobalItem)base.Clone(from, to);
            clone._runtime = null;

            // 静态法阵采用零拷贝写时复制，避免预览或联机快照产生无谓分配。
            if (_sigil is not null)
            {
                _isSigilShared = true;
                clone._isSigilShared = true;
            }

            return clone;
        }

        public override void SaveData(Item item, TagCompound tag)
        {
            ArgumentNullException.ThrowIfNull(tag);
            if (!IsSigilModified)
                return;

            tag[KeyModified] = true;
            if (_sigil is not null && _sigil.Rings.Count > 0)
                tag[KeySigil] = SigilSerializer.Save(_sigil);
        }

        public override void LoadData(Item item, TagCompound tag)
        {
            ArgumentNullException.ThrowIfNull(tag);

            if (SigilManager.IsAlive(_runtime))
                SigilManager.Destroy(_runtime);
            _runtime = null;
            _isSigilShared = false;

            IsSigilModified = tag.GetBool(KeyModified);
            if (IsSigilModified && tag.TryGet(KeySigil, out TagCompound sigilTag))
                _sigil = SigilSerializer.Load(sigilTag, SigilManager.RingRegistry, SigilManager.NodeActivator);
            else
                _sigil = null;
        }

        internal void TouchHeldRuntime()
        {
            if (!IsSigilModified || _sigil is null || _sigil.Rings.Count == 0)
                return;

            if (SigilManager.IsAlive(_runtime))
            {
                SigilManager.TouchInventoryHost(_runtime, isActive: true);
                return;
            }

            // 克隆体首次激活运行态前必须拆出独立法阵与节点实例，防止共享状态串扰。
            if (_isSigilShared)
                DetachSharedSigil(destroyActiveRuntime: false);

            _runtime = SigilManager.Register(_sigil, SigilHostKind.InventoryItem);
        }

        private void DetachSharedSigil(bool destroyActiveRuntime)
        {
            if (_sigil is null)
                return;

            _sigil = SigilSerializer.Load(SigilSerializer.Save(_sigil), SigilManager.RingRegistry, SigilManager.NodeActivator);
            _isSigilShared = false;

            if (destroyActiveRuntime)
            {
                if (SigilManager.IsAlive(_runtime))
                    SigilManager.Destroy(_runtime);
                _runtime = null;
            }
        }
    }

    /// <summary>提供与法阵宿主交互的物品扩展方法。</summary>
    public static class SigilItemExtensions
    {
        /// <summary>尝试为单个可承载物品启用法阵改造标记。</summary>
        public static bool TryEnableSigilModification(this Item item)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (item.IsAir || !item.TryGetGlobalItem(out SigilGlobalItem? sigilItem) || sigilItem is null)
                return false;

            if (sigilItem.IsSigilModified)
                return true;

            // 禁止对堆叠数量大于 1 的整组物品直接标记改造。
            if (item.stack != 1)
                return false;

            sigilItem.EnableSigilModification();
            return true;
        }
    }
}
