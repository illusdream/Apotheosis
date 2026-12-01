#nullable enable

using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace Apotheosis.Runtime.Actors
{
    /// <summary>随玩家存档读写 Player 持久化 Actor 的 <see cref="ModPlayer"/> 桥接器。</summary>
    public sealed class ActorModPlayer : ModPlayer
    {
        private const string KeyPlayerActors = "PlayerActors";

        private TagCompound? _pendingActorData;
        private int _enteredWorldSession;

        public override void LoadData(TagCompound tag)
        {
            // 仅暂存存档数据，避免在主菜单选人预览阶段实例化进全局 ActorSystem
            _enteredWorldSession = 0;
            _pendingActorData = tag.TryGet(KeyPlayerActors, out TagCompound saved) ? saved : null;
        }

        public override void OnEnterWorld()
        {
            _enteredWorldSession = ActorSystem.WorldSession;
            ActorSystem.DestroyPlayerActors(Player.whoAmI);

            if (_pendingActorData is not null)
                ActorSystem.LoadPlayerActors(Player.whoAmI, _pendingActorData);
        }

        public override void SaveData(TagCompound tag)
        {
            if (_enteredWorldSession != 0 && _enteredWorldSession == ActorSystem.WorldSession)
            {
                TagCompound? saved = ActorSystem.SavePlayerActors(Player.whoAmI);
                _pendingActorData = saved;
                if (saved is not null)
                    tag[KeyPlayerActors] = saved;
            }
            else if (_pendingActorData is not null)
            {
                tag[KeyPlayerActors] = _pendingActorData;
            }
        }

        public override ModPlayer Clone(Player newEntity)
        {
            var clone = (ActorModPlayer)base.Clone(newEntity);
            clone._pendingActorData = null;
            clone._enteredWorldSession = 0;
            return clone;
        }
    }
}
