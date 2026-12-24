#nullable enable

using System;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Sigils.Hosting
{
    /// <summary>法阵过渡用临时属性宿主，正式 Entity/Player Stats Modifier 底座落地后删除整个文件。</summary>
    public sealed class SigilTempStatsPlayer : ModPlayer
    {
        private int _manaRegenPenalty;

        /// <summary>当前回蓝惩罚总量。</summary>
        public int ManaRegenPenalty => _manaRegenPenalty;

        /// <summary>增加回蓝惩罚。</summary>
        public void AddManaRegenPenalty(int amount)
        {
            if (amount > 0)
                _manaRegenPenalty += amount;
        }

        /// <summary>减少回蓝惩罚。</summary>
        public void RemoveManaRegenPenalty(int amount)
        {
            if (amount > 0)
                _manaRegenPenalty = Math.Max(0, _manaRegenPenalty - amount);
        }

        public override void PostUpdateEquips()
        {
            if (_manaRegenPenalty > 0)
                Player.manaRegenBonus -= _manaRegenPenalty;
        }

        public override void OnEnterWorld()
        {
            _manaRegenPenalty = 0;
        }
    }
}
