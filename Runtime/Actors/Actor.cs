#nullable enable

using System.Collections.Generic;
using Terraria.ModLoader.IO;

namespace Apotheosis.Runtime.Actors
{
    /// <summary>承载组件的挂件实体基类。</summary>
    public class Actor
    {
        internal readonly Dictionary<int, Component> Components = new();
        internal int NextComponentId;
        internal bool IsDestroying;

        public int Id { get; internal set; }
        public ActorHandle Handle => new(Id);
        public ActorPersistence Persistence => Id > 0 ? ActorPersistence.World : ActorPersistence.Transient;
        public bool IsAlive { get; internal set; }
        public bool IsEnabled { get; internal set; }
        public int ComponentCount => Components.Count;
        public virtual bool AllowExternalDestroy => true;

        /// <summary>仅在非序列化新建时调用，用于装配默认组件与初始状态。</summary>
        protected internal virtual void Build() { }

        /// <summary>在新建 <see cref="Build"/> 或反序列化完成后统一调用。</summary>
        protected internal virtual void OnCreate() { }

        protected internal virtual void OnEnable() { }
        protected internal virtual void OnDisable() { }
        protected internal virtual void OnDestroy() { }
        protected internal virtual void SaveData(TagCompound tag) { }
        protected internal virtual void LoadData(TagCompound tag) { }

        internal int AttachComponent(Component component)
        {
            int nextId = checked(++NextComponentId);
            Components.Add(nextId, component);
            component.Owner = Handle;
            component.ComponentId = nextId;
            component.IsAttached = true;
            return nextId;
        }
    }
}
