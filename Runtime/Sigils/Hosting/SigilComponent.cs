#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Actors;
using Apotheosis.Runtime.Entities;
using Apotheosis.Runtime.Sigils.Serialization;
using Apotheosis.Runtime.Sigils.Simulation;
using Apotheosis.Runtime.Sigils.Topology;
using Terraria.ModLoader.IO;

namespace Apotheosis.Runtime.Sigils.Hosting
{
    /// <summary>将法阵作为载体运行态挂载到 <see cref="Actor"/> 的组件。</summary>
    public sealed class SigilComponent : Component, IActorSerializable
    {
        private const string KeySigil = "Sigil";

        private Sigil _sigil;
        private readonly SigilSimulationConfig? _config;
        private SigilRuntime? _runtime;

        /// <summary>用于序列化与默认构造的无参构造函数。</summary>
        public SigilComponent() : this(new Sigil()) { }

        /// <summary>使用指定法阵构筑与可选模拟配置构造法阵组件。</summary>
        public SigilComponent(Sigil sigil, SigilSimulationConfig? config = null)
        {
            ArgumentNullException.ThrowIfNull(sigil);
            _sigil = sigil;
            _config = config;
        }

        /// <summary>当前组件持有的静态法阵构筑。</summary>
        public Sigil Sigil => _sigil;

        /// <summary>当前关联的存活运行态实例；未挂载或已销毁时为 <c>null</c>。</summary>
        public SigilRuntime? Runtime => SigilManager.IsAlive(_runtime) ? _runtime : null;

        /// <summary>尝试安全获取组件关联的法阵运行态。</summary>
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

        /// <summary>销毁当前运行态并获取可编辑的法阵蓝图。</summary>
        public bool TryGetSigilForEdit([NotNullWhen(true)] out Sigil? sigil)
        {
            if (_sigil is null)
            {
                sigil = null;
                return false;
            }

            SigilManager.Destroy(_runtime);
            _runtime = null;
            sigil = _sigil;
            return true;
        }

        /// <summary>根据当前蓝图和宿主重新创建法阵运行态。</summary>
        public bool RebuildRuntime()
        {
            if (_sigil is null || !IsAttached || !ActorSystem.IsAlive(Owner))
                return false;

            SigilManager.Destroy(_runtime);
            _runtime = null;
            PlayerHandle playerHandle = ActorSystem.TryGetActor(Owner, out PlayerActor? playerActor) ? playerActor.Player.GetHandle() : PlayerHandle.Invalid;
            SigilHost host = SigilHost.ForActor(Owner, playerHandle);
            _runtime = SigilManager.Register(_sigil, in host, _config, initialState: IsActive ? SigilRuntimeState.Active : SigilRuntimeState.BackgroundDecay);
            return _runtime != null;
        }

        protected internal override void OnAttach()
        {
            RebuildRuntime();
        }

        protected internal override void OnEnable()
        {
            if (TryGetRuntime(out SigilRuntime? runtime) && runtime.State != SigilRuntimeState.OrphanDissipating)
                runtime.State = SigilRuntimeState.Active;
        }

        protected internal override void OnDisable()
        {
            if (TryGetRuntime(out SigilRuntime? runtime) && runtime.State != SigilRuntimeState.OrphanDissipating)
                runtime.State = SigilRuntimeState.BackgroundDecay;
        }

        protected internal override void OnDetach()
        {
            SigilRuntime? runtime = _runtime;
            _runtime = null;
            if (!SigilManager.IsAlive(runtime))
                return;

            if (ActorSystem.IsClearingWorld)
                SigilManager.Destroy(runtime);
            else
                SigilManager.DetachCarrier(runtime);
        }

        public void SaveData(TagCompound tag)
        {
            ArgumentNullException.ThrowIfNull(tag);
            tag[KeySigil] = SigilSerializer.Save(_sigil);
        }

        public void LoadData(TagCompound tag)
        {
            ArgumentNullException.ThrowIfNull(tag);
            _sigil = tag.TryGet(KeySigil, out TagCompound sigilTag)
                ? SigilSerializer.Load(sigilTag, SigilManager.RingRegistry, SigilManager.NodeRegistry)
                : new Sigil();

            // Actor 恢复时先读档，再由 OnAttach 首次烘焙。
            if (SigilManager.IsAlive(_runtime))
                RebuildRuntime();
            else
                _runtime = null;
        }
    }
}
