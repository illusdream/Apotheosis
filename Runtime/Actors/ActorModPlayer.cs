#nullable enable

using System.Diagnostics.CodeAnalysis;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace Apotheosis.Runtime.Actors
{
    /// <summary>托管并随玩家存档序列化唯一 <see cref="PlayerActor"/> 的 <see cref="ModPlayer"/> 宿主。</summary>
    public sealed class ActorModPlayer : ModPlayer
    {
        private const string KeyPlayerActor = "PlayerActor";

        private ActorHandle _actorHandle;
        private TagCompound? _pendingActorData;

        public ActorHandle ActorHandle => _actorHandle;
        public bool HasActor => TryGetActor(out _);

        public bool TryGetActor([NotNullWhen(true)] out PlayerActor? actor) => ActorSystem.TryGetActor(_actorHandle, out actor);

        public override void Initialize()
        {
            _actorHandle = ActorHandle.Invalid;
            _pendingActorData = null;
        }

        public override void LoadData(TagCompound tag)
        {
            // 仅暂存存档数据，避免在主菜单选人预览阶段实例化进全局 ActorSystem
            _actorHandle = ActorHandle.Invalid;
            _pendingActorData = tag.TryGet(KeyPlayerActor, out TagCompound saved) ? saved : null;
        }

        public override void OnEnterWorld()
        {
            if (_actorHandle.HasValue)
            {
                ActorSystem.DestroyActor(_actorHandle, force: true);
                _actorHandle = ActorHandle.Invalid;
            }

            if (_pendingActorData is not null)
            {
                _actorHandle = ActorSystem.RestoreTransientActor(new PlayerActor(Player), _pendingActorData);
                if (!_actorHandle.HasValue)
                    _actorHandle = ActorSystem.CreateActor(new PlayerActor(Player));
            }
            else
            {
                _actorHandle = ActorSystem.CreateActor(new PlayerActor(Player));
            }
        }

        public override void SaveData(TagCompound tag)
        {
            if (TryGetActor(out PlayerActor? actor))
            {
                TagCompound saved = ActorSystem.SerializeActor(actor, includeId: false, includeType: false);
                _pendingActorData = saved;
                tag[KeyPlayerActor] = saved;
            }
            else if (_pendingActorData is not null)
            {
                tag[KeyPlayerActor] = _pendingActorData;
            }
        }

        public override ModPlayer Clone(Player newEntity)
        {
            var clone = (ActorModPlayer)base.Clone(newEntity);
            clone._actorHandle = ActorHandle.Invalid;
            clone._pendingActorData = null;
            return clone;
        }
    }
}
