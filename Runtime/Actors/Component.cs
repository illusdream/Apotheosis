#nullable enable

using Terraria.ModLoader.IO;

namespace Apotheosis.Runtime.Actors
{
    /// <summary>参与逻辑分桶更新的组件接口。</summary>
    public interface IActorUpdatable
    {
        ActorUpdatePhase UpdatePhase => ActorUpdatePhase.Update;
        void Update();
    }

    /// <summary>参与渲染前提交分桶的组件接口。</summary>
    public interface IActorRenderable
    {
        void SubmitRender();
    }

    /// <summary>支持随持久化 Actor 读写的组件接口。</summary>
    public interface IActorSerializable
    {
        void SaveData(TagCompound tag);
        void LoadData(TagCompound tag);
    }

    /// <summary>挂载于 <see cref="Actor"/> 内部的组件基类。</summary>
    public abstract class Component
    {
        public ActorHandle Owner { get; internal set; }
        public int ComponentId { get; internal set; }
        public ComponentHandle Handle => new(Owner, ComponentId);
        public bool SelfEnabled { get; internal set; } = true;
        public bool IsAttached { get; internal set; }
        public bool IsActive { get; internal set; }

        protected internal virtual void OnAttach() { }
        protected internal virtual void OnEnable() { }
        protected internal virtual void OnDisable() { }
        protected internal virtual void OnDetach() { }
    }
}
