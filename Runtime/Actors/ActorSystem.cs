#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Rendering;
using log4net;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace Apotheosis.Runtime.Actors
{
    /// <summary>全局 Actor 与 Component 托管系统。</summary>
    public sealed class ActorSystem : ModSystem
    {
        private sealed class UpdateBucket<TCallback> where TCallback : class
        {
            private readonly Dictionary<ComponentHandle, (Component Comp, TCallback Cb)> _entries = new();
            private readonly List<(Component Comp, TCallback Cb)> _snapshot = new();
            private bool _dirty;

            public void Add(Component comp, TCallback cb) { _entries[comp.Handle] = (comp, cb); _dirty = true; }
            public void Remove(ComponentHandle handle) { if (_entries.Remove(handle)) _dirty = true; }

            public void ForEach(Action<TCallback> invoke)
            {
                if (_dirty) Rebuild();
                if (_snapshot.Count == 0) return;

                try
                {
                    for (int i = 0; i < _snapshot.Count; i++)
                        if (_snapshot[i].Comp.IsActive) 
                            invoke(_snapshot[i].Cb);
                }
                finally { if (_dirty) Rebuild(); }
            }

            public void Clear() { _entries.Clear(); _snapshot.Clear(); _dirty = false; }

            private void Rebuild()
            {
                _snapshot.Clear();
                foreach (var entry in _entries.Values) _snapshot.Add(entry);
                _dirty = false;
            }
        }

        private const string KeyNextWorldId = "NextWorldId", KeyActors = "Actors", KeyId = "Id", KeyType = "Type", KeyEnabled = "Enabled", KeyData = "Data", KeyComponents = "Components";

        private static readonly Dictionary<int, Actor> _actors = new();
        private static readonly UpdateBucket<IActorUpdatable> _preUpdateBucket = new(), _updateBucket = new(), _lateUpdateBucket = new();
        private static readonly UpdateBucket<IActorRenderable> _renderBucket = new();
        private static readonly Action<IActorUpdatable> InvokeUpdate = static u => u.Update();
        private static readonly Action<IActorRenderable> InvokeRender = static r => r.SubmitRender();

        private static volatile bool _unloading;
        private static bool _isClearingWorld;
        private static int _worldSession = 1;

        // 负数临时 ID 进程内持续递减且跨世界不重置
        private static int _nextTransientId;
        private static int _nextWorldId = 1;
        private static int _nextPlayerId = 1;
        private static ILog? _logger;

        public static int ActiveActorCount => _actors.Count;
        internal static bool IsClearingWorld => _isClearingWorld;
        internal static int WorldSession => Volatile.Read(ref _worldSession);

        // ==================== Actor 接口 ====================

        /// <summary>创建默认基类 Actor 并返回句柄。</summary>
        public static ActorHandle CreateActor(ActorPersistence persistence = ActorPersistence.Transient, int ownerPlayerIndex = RuntimeConstants.InvalidIndex)
            => CreateActor(new Actor(), persistence, ownerPlayerIndex);

        /// <summary>创建指定子类 Actor 并返回句柄。</summary>
        public static ActorHandle CreateActor<TActor>(ActorPersistence persistence = ActorPersistence.Transient, int ownerPlayerIndex = RuntimeConstants.InvalidIndex) where TActor : Actor, new()
            => CreateActor(new TActor(), persistence, ownerPlayerIndex);

        /// <summary>注册外部构造的 Actor，依次触发 <see cref="Actor.Build"/>、<see cref="Actor.OnCreate"/> 与启用。</summary>
        public static ActorHandle CreateActor(Actor actor, ActorPersistence persistence = ActorPersistence.Transient, int ownerPlayerIndex = RuntimeConstants.InvalidIndex)
        {
            ArgumentNullException.ThrowIfNull(actor);
            if (persistence == ActorPersistence.Player && ownerPlayerIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(ownerPlayerIndex), "Player 持久化 Actor 必须指定有效的玩家索引。");
            if (_unloading) return ActorHandle.Invalid;
            if (actor.IsAlive || actor.Id != RuntimeConstants.IndexNone)
                throw new InvalidOperationException("该 Actor 实例已注册，禁止重复注册。");

            int id = AllocateId(persistence);
            InitActor(actor, id, persistence, ownerPlayerIndex);
            _actors.Add(id, actor);

            try
            {
                actor.Build();
                if (!actor.IsAlive || actor.IsDestroying) return ActorHandle.Invalid;
                actor.OnCreate();
                if (!actor.IsAlive || actor.IsDestroying) return ActorHandle.Invalid;
                SetActorEnabledInternal(actor, true);
                return actor.IsAlive ? actor.Handle : ActorHandle.Invalid;
            }
            catch
            {
                if (actor.IsAlive && !actor.IsDestroying) DestroyActorInternal(actor);
                throw;
            }
        }

        public static bool IsAlive(ActorHandle handle) => TryGetLiveActor(handle, out _);
        public static bool TryGetActor(ActorHandle handle, [NotNullWhen(true)] out Actor? actor) => TryGetLiveActor(handle, out actor);

        public static bool SetActorEnabled(ActorHandle handle, bool enabled)
        {
            if (!TryGetLiveActor(handle, out Actor? actor)) return false;
            SetActorEnabledInternal(actor, enabled);
            return true;
        }

        public static bool DestroyActor(ActorHandle handle)
        {
            if (!TryGetLiveActor(handle, out Actor? actor)) return false;
            DestroyActorInternal(actor);
            return true;
        }

        // ==================== Component 接口 ====================

        public static ComponentHandle<T> AddComponent<T>(ActorHandle actorHandle) where T : Component, new() => AddComponent(actorHandle, new T());

        public static ComponentHandle<T> AddComponent<T>(ActorHandle actorHandle, T component) where T : Component
        {
            ArgumentNullException.ThrowIfNull(component);
            if (!TryGetLiveActor(actorHandle, out Actor? actor)) return ComponentHandle<T>.Invalid;
            if (component.IsAttached || component.ComponentId != RuntimeConstants.IndexNone)
                throw new InvalidOperationException($"组件 {component.GetType().Name} 已挂载，禁止重复挂载。");

            var handle = new ComponentHandle<T>(actorHandle, actor.AttachComponent(component));
            try
            {
                component.OnAttach();
                if (component.IsAttached && actor is { IsAlive: true, IsDestroying: false, IsEnabled: true } && component is { SelfEnabled: true, IsActive: false })
                    ActivateComponent(component);
                return component.IsAttached && actor.IsAlive ? handle : ComponentHandle<T>.Invalid;
            }
            catch
            {
                if (component.IsAttached) RemoveComponentInternal(actor, component);
                throw;
            }
        }

        public static bool TryGetComponent(ComponentHandle handle, [NotNullWhen(true)] out Component? component)
        {
            if (handle.HasValue && TryGetLiveActor(handle.Actor, out Actor? actor) && actor.Components.TryGetValue(handle.ComponentId, out Component? found) && found.IsAttached)
            {
                component = found;
                return true;
            }

            component = null;
            return false;
        }

        public static bool TryGetComponent<T>(ComponentHandle handle, [NotNullWhen(true)] out T? component) where T : Component
        {
            if (TryGetComponent(handle, out Component? raw) && raw is T typed) { component = typed; return true; }
            component = null;
            return false;
        }

        public static bool TryGetComponent<T>(ActorHandle actorHandle, out ComponentHandle<T> handle) where T : Component
        {
            if (TryGetLiveActor(actorHandle, out Actor? actor))
            {
                foreach (Component comp in actor.Components.Values)
                    if (comp is T) { handle = new ComponentHandle<T>(actorHandle, comp.ComponentId); return true; }
            }

            handle = ComponentHandle<T>.Invalid;
            return false;
        }

        public static void GetComponents<T>(ActorHandle actorHandle, List<ComponentHandle<T>> destination) where T : Component
        {
            ArgumentNullException.ThrowIfNull(destination);
            destination.Clear();
            if (!TryGetLiveActor(actorHandle, out Actor? actor)) return;

            foreach (Component comp in actor.Components.Values)
                if (comp is T) destination.Add(new ComponentHandle<T>(actorHandle, comp.ComponentId));
        }

        public static bool SetComponentEnabled(ComponentHandle handle, bool enabled)
        {
            if (!handle.HasValue || !TryGetLiveActor(handle.Actor, out Actor? actor) || !actor.Components.TryGetValue(handle.ComponentId, out Component? comp) || !comp.IsAttached)
                return false;
            if (comp.SelfEnabled == enabled) return true;

            comp.SelfEnabled = enabled;
            if (enabled) { if (actor.IsEnabled && !comp.IsActive) ActivateComponent(comp); }
            else if (comp.IsActive) DeactivateComponent(comp);
            return true;
        }

        public static bool RemoveComponent(ComponentHandle handle)
        {
            if (!handle.HasValue || !TryGetLiveActor(handle.Actor, out Actor? actor) || !actor.Components.TryGetValue(handle.ComponentId, out Component? comp))
                return false;
            RemoveComponentInternal(actor, comp);
            return true;
        }

        // ==================== ModSystem 钩子与 Player 桥接 ====================

        public override void Load()
        {
            _unloading = false;
            _isClearingWorld = false;
            _logger = Mod.Logger;
            if (!Main.dedServ) RenderManager.OnPreDrawSubmit += OnPreDrawSubmit;
        }

        public override void OnWorldLoad() => IncrementWorldSession();
        public override void PreUpdateEntities() { if (!_unloading) _preUpdateBucket.ForEach(InvokeUpdate); }

        public override void PostUpdateEverything()
        {
            if (_unloading) return;
            _updateBucket.ForEach(InvokeUpdate);
            if (!_unloading) _lateUpdateBucket.ForEach(InvokeUpdate);
        }

        public override void SaveWorldData(TagCompound tag)
        {
            if (_unloading) return;
            tag[KeyNextWorldId] = _nextWorldId;
            List<TagCompound>? list = SerializeActors(ActorPersistence.World, RuntimeConstants.InvalidIndex);
            if (list is not null) tag[KeyActors] = list;
        }

        public override void LoadWorldData(TagCompound tag)
        {
            if (_unloading) return;
            _nextWorldId = Math.Clamp(tag.ContainsKey(KeyNextWorldId) ? tag.GetInt(KeyNextWorldId) : 1, 1, ActorHandle.PersistenceValueMask);
            if (tag.TryGet(KeyActors, out List<TagCompound> list)) RestoreActors(list, ActorPersistence.World, RuntimeConstants.InvalidIndex);
        }

        public override void OnWorldUnload() { ClearAllActors(); _nextWorldId = 1; _nextPlayerId = 1; IncrementWorldSession(); }

        public override void Unload()
        {
            _unloading = true;
            if (!Main.dedServ) RenderManager.UnsubscribePreDrawSubmit(OnPreDrawSubmit);
            ClearAllActors();
            _nextWorldId = 1;
            _nextPlayerId = 1;
            _logger = null;
            IncrementWorldSession();
        }

        internal static TagCompound? SavePlayerActors(int playerIndex)
        {
            if (_unloading || playerIndex < 0) return null;
            List<TagCompound>? list = SerializeActors(ActorPersistence.Player, playerIndex);
            return list is not null ? new TagCompound { [KeyActors] = list } : null;
        }

        internal static void LoadPlayerActors(int playerIndex, TagCompound tag)
        {
            if (!_unloading && playerIndex >= 0 && tag.TryGet(KeyActors, out List<TagCompound> list))
                RestoreActors(list, ActorPersistence.Player, playerIndex);
        }

        internal static void DestroyPlayerActors(int playerIndex)
        {
            if (playerIndex < 0) return;
            List<Actor>? targets = null;
            foreach (Actor actor in _actors.Values)
                if (actor.IsAlive && !actor.IsDestroying && actor.Persistence == ActorPersistence.Player && actor.OwnerPlayerIndex == playerIndex)
                    (targets ??= new List<Actor>()).Add(actor);

            if (targets is null) return;
            for (int i = 0; i < targets.Count; i++)
                if (targets[i].IsAlive && !targets[i].IsDestroying) DestroyActorInternal(targets[i]);
        }

        // ==================== 内部实现 ====================

        private static void OnPreDrawSubmit()
        {
            if (!_unloading && !Main.gameMenu && !Main.dedServ)
                _renderBucket.ForEach(InvokeRender);
        }

        private static bool TryGetLiveActor(ActorHandle handle, [NotNullWhen(true)] out Actor? actor)
        {
            if (!_unloading && handle.HasValue && _actors.TryGetValue(handle.Id, out Actor? found) && found.IsAlive && !found.IsDestroying)
            {
                actor = found;
                return true;
            }

            actor = null;
            return false;
        }

        private static void InitActor(Actor actor, int id, ActorPersistence persistence, int ownerPlayerIndex)
        {
            actor.Id = id;
            actor.Persistence = persistence;
            actor.OwnerPlayerIndex = persistence == ActorPersistence.Player ? ownerPlayerIndex : RuntimeConstants.InvalidIndex;
            actor.IsAlive = true;
            actor.IsEnabled = false;
            actor.IsDestroying = false;
        }

        private static void SetActorEnabledInternal(Actor actor, bool enabled)
        {
            if (actor.IsEnabled == enabled) return;
            actor.IsEnabled = enabled;

            if (enabled)
            {
                actor.OnEnable();
                if (!actor.IsAlive || actor.IsDestroying || !actor.IsEnabled) return;
                List<Component> snapshot = new(actor.Components.Values);
                for (int i = 0; i < snapshot.Count && actor.IsAlive && !actor.IsDestroying && actor.IsEnabled; i++)
                    if (snapshot[i].IsAttached && snapshot[i].SelfEnabled && !snapshot[i].IsActive) 
                        ActivateComponent(snapshot[i]);
            }
            else
            {
                List<Component> snapshot = new(actor.Components.Values);
                for (int i = snapshot.Count - 1; i >= 0; i--)
                    if (snapshot[i].IsAttached && snapshot[i].IsActive) DeactivateComponent(snapshot[i]);
                if (actor.IsAlive && !actor.IsDestroying && !actor.IsEnabled) 
                    actor.OnDisable();
            }
        }

        private static void DestroyActorInternal(Actor actor)
        {
            actor.IsDestroying = true;
            bool wasEnabled = actor.IsEnabled;
            List<Component> snapshot = new(actor.Components.Values);
            try
            {
                for (int i = snapshot.Count - 1; i >= 0; i--)
                    if (snapshot[i].IsAttached)
                        RemoveComponentInternal(actor, snapshot[i]);

                if (wasEnabled)
                {
                    actor.IsEnabled = false;
                    actor.OnDisable();
                }
                actor.OnDestroy();
            }
            finally
            {
                // 即使中途 OnDetach/OnDisable 抛异常，仍确保所有剩余组件出桶失效，避免死实体组件空转
                for (int i = 0; i < snapshot.Count; i++)
                {
                    Component comp = snapshot[i];
                    if (comp.IsActive)
                    {
                        comp.IsActive = false;
                        UnregisterBuckets(comp);
                    }
                    comp.IsAttached = false;
                }

                actor.Components.Clear();
                actor.IsEnabled = false;
                actor.IsAlive = false;
                actor.IsDestroying = false;
                _actors.Remove(actor.Id);
            }
        }

        private static void RemoveComponentInternal(Actor actor, Component comp)
        {
            if (!comp.IsAttached) return;
            if (comp.IsActive) DeactivateComponent(comp);
            actor.Components.Remove(comp.ComponentId);
            comp.IsActive = false;
            comp.IsAttached = false;
            comp.OnDetach();
        }

        private static void ActivateComponent(Component comp)
        {
            comp.IsActive = true;
            if (comp is IActorUpdatable u) GetUpdateBucket(u.UpdatePhase).Add(comp, u);
            if (!Main.dedServ && comp is IActorRenderable r) _renderBucket.Add(comp, r);
            comp.OnEnable();
        }

        private static void DeactivateComponent(Component comp)
        {
            comp.IsActive = false;
            UnregisterBuckets(comp);
            comp.OnDisable();
        }

        private static void UnregisterBuckets(Component comp)
        {
            if (comp is IActorUpdatable u) GetUpdateBucket(u.UpdatePhase).Remove(comp.Handle);
            if (!Main.dedServ && comp is IActorRenderable) _renderBucket.Remove(comp.Handle);
        }

        private static UpdateBucket<IActorUpdatable> GetUpdateBucket(ActorUpdatePhase phase) => phase switch
        {
            ActorUpdatePhase.PreUpdate => _preUpdateBucket,
            ActorUpdatePhase.LateUpdate => _lateUpdateBucket,
            _ => _updateBucket
        };

        private static int AllocateId(ActorPersistence persistence)
        {
            if (persistence == ActorPersistence.Transient)
            {
                while (true)
                {
                    _nextTransientId = _nextTransientId <= int.MinValue + 1 ? -1 : _nextTransientId - 1;
                    if (!_actors.ContainsKey(_nextTransientId)) return _nextTransientId;
                }
            }

            ref int cursor = ref (persistence == ActorPersistence.World ? ref _nextWorldId : ref _nextPlayerId);
            int mask = persistence == ActorPersistence.Player ? ActorHandle.PlayerPersistenceBit : 0;
            while (cursor > 0 && cursor <= ActorHandle.PersistenceValueMask)
            {
                int id = mask | cursor++;
                if (!_actors.ContainsKey(id)) return id;
            }

            throw new InvalidOperationException($"{persistence} 持久化 Actor ID 已耗尽。");
        }

        private static List<TagCompound>? SerializeActors(ActorPersistence persistence, int ownerPlayerIndex)
        {
            List<TagCompound>? list = null;
            foreach (Actor actor in _actors.Values)
            {
                if (!actor.IsAlive || actor.IsDestroying || actor.Persistence != persistence) continue;
                if (persistence == ActorPersistence.Player && actor.OwnerPlayerIndex != ownerPlayerIndex) continue;

                var actorTag = new TagCompound();
                if (persistence == ActorPersistence.World) actorTag[KeyId] = actor.Id;
                if (actor.GetType() != typeof(Actor)) actorTag[KeyType] = FormatTypeName(actor.GetType());
                if (!actor.IsEnabled) actorTag[KeyEnabled] = false;

                var data = new TagCompound();
                actor.SaveData(data);
                if (data.Count > 0) actorTag[KeyData] = data;

                List<TagCompound>? compTags = null;
                foreach (Component comp in actor.Components.Values)
                {
                    if (comp is not IActorSerializable ser) continue;
                    var compTag = new TagCompound { [KeyType] = FormatTypeName(comp.GetType()) };
                    if (!comp.SelfEnabled) compTag[KeyEnabled] = false;
                    var compData = new TagCompound();
                    ser.SaveData(compData);
                    if (compData.Count > 0) compTag[KeyData] = compData;
                    (compTags ??= new List<TagCompound>()).Add(compTag);
                }

                if (compTags is not null) actorTag[KeyComponents] = compTags;
                (list ??= new List<TagCompound>()).Add(actorTag);
            }

            return list;
        }

        private static void RestoreActors(List<TagCompound> actorTags, ActorPersistence persistence, int ownerPlayerIndex)
        {
            for (int i = 0; i < actorTags.Count; i++)
            {
                TagCompound actorTag = actorTags[i];
                Actor? actor = null;
                try
                {
                    actor = actorTag.ContainsKey(KeyType)
                        ? (ResolveType(actorTag.GetString(KeyType)) is { IsAbstract: false } t && typeof(Actor).IsAssignableFrom(t) ? Activator.CreateInstance(t, true) as Actor : null)
                        : new Actor();
                    if (actor is null) continue;

                    int id;
                    if (persistence == ActorPersistence.World && actorTag.GetInt(KeyId) is int savedId && savedId > 0 && (savedId & ActorHandle.PlayerPersistenceBit) == 0 && !_actors.ContainsKey(savedId))
                    {
                        id = savedId;
                        if (id >= _nextWorldId && id < ActorHandle.PersistenceValueMask) _nextWorldId = id + 1;
                    }
                    else
                    {
                        id = AllocateId(persistence);
                    }

                    InitActor(actor, id, persistence, ownerPlayerIndex);
                    _actors.Add(id, actor);

                    if (actorTag.TryGet(KeyData, out TagCompound data)) actor.LoadData(data);

                    if (actorTag.TryGet(KeyComponents, out List<TagCompound> compTags))
                    {
                        for (int j = 0; j < compTags.Count && actor.IsAlive && !actor.IsDestroying; j++)
                        {
                            TagCompound compTag = compTags[j];
                            if (ResolveType(compTag.GetString(KeyType)) is not { IsAbstract: false } ct || !typeof(Component).IsAssignableFrom(ct) || !typeof(IActorSerializable).IsAssignableFrom(ct))
                                continue;
                            if (Activator.CreateInstance(ct, true) is not Component comp) continue;

                            comp.SelfEnabled = !compTag.ContainsKey(KeyEnabled) || compTag.GetBool(KeyEnabled);
                            actor.AttachComponent(comp);
                            if (compTag.TryGet(KeyData, out TagCompound compData)) ((IActorSerializable)comp).LoadData(compData);
                            comp.OnAttach();
                        }
                    }

                    if (!actor.IsAlive || actor.IsDestroying) continue;
                    actor.OnCreate();
                    if (actor.IsAlive && !actor.IsDestroying && (!actorTag.ContainsKey(KeyEnabled) || actorTag.GetBool(KeyEnabled)))
                        SetActorEnabledInternal(actor, true);
                }
                catch (Exception ex)
                {
                    _logger?.Warn($"[ActorSystem] 恢复持久化 Actor 失败，已跳过该实体: {ex.Message}");
                    if (actor is { IsAlive: true, IsDestroying: false })
                        DestroyActorInternal(actor);
                }
            }
        }

        private static string FormatTypeName(Type type)
            => ReferenceEquals(type.Assembly, typeof(Actor).Assembly) ? (type.FullName ?? type.Name) : (type.AssemblyQualifiedName ?? type.FullName ?? type.Name);

        private static Type? ResolveType(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return null;
            Type? type = typeof(Actor).Assembly.GetType(typeName, false) ?? Type.GetType(typeName, false);
            if (type is not null) return type;

            // 兼容跨 Mod 的独立 AssemblyLoadContext 以及程序集版本号变更后的旧 AssemblyQualifiedName
            int comma = typeName.IndexOf(',');
            string fullName = comma > 0 ? typeName[..comma].Trim() : typeName;
            foreach (Mod mod in ModLoader.Mods)
                if (mod.Code?.GetType(fullName, false) is Type found) return found;
            return null;
        }

        private static void ClearAllActors()
        {
            _isClearingWorld = true;
            try
            {
                if (_actors.Count > 0)
                {
                    List<Actor> snapshot = new(_actors.Values);
                    for (int i = 0; i < snapshot.Count; i++)
                        if (snapshot[i].IsAlive && !snapshot[i].IsDestroying) DestroyActorInternal(snapshot[i]);
                }
            }
            finally
            {
                _actors.Clear();
                _preUpdateBucket.Clear();
                _updateBucket.Clear();
                _lateUpdateBucket.Clear();
                _renderBucket.Clear();
                _isClearingWorld = false;
            }
        }

        private static void IncrementWorldSession()
        {
            int next = _worldSession + 1;
            Volatile.Write(ref _worldSession, next == 0 ? 1 : next);
        }
    }
}
