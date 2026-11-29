#if DEBUG
#nullable enable

using System.Collections.Generic;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Fields;
using Terraria.ModLoader;

namespace Apotheosis.DebugTool.Panels.Particles
{
    /// <summary>静态 <see cref="ParticleEmitter"/> 与 <see cref="ForceFieldData"/> 的运行时热覆盖与无损撤销注册表。</summary>
    [NoJIT]
    internal sealed class StaticOverrideRegistry
    {
        private readonly HashSet<ParticleEmitter> _overriddenEmitters = new();
        private readonly Dictionary<string, (StaticForceFieldAsset Asset, ForceFieldData Original)> _overriddenFields = new();

        public int ActiveOverrideCount => _overriddenEmitters.Count + _overriddenFields.Count;

        /// <summary>向目标静态 <see cref="ParticleEmitter"/> 施加运行时热覆盖（原始蓝图保持完整无损）。</summary>
        public void ApplyEmitterOverride(ParticleEmitter target, ParticleEmitter overrideBlueprint)
        {
            target.SetDebugOverride(overrideBlueprint);
            _overriddenEmitters.Add(target);
        }

        /// <summary>撤销目标静态 <see cref="ParticleEmitter"/> 的运行时覆盖，立即还原其原始定义。</summary>
        public bool RevertEmitterOverride(ParticleEmitter target)
        {
            bool had = target.HasDebugOverride || _overriddenEmitters.Remove(target);
            target.SetDebugOverride(null);
            _overriddenEmitters.Remove(target);
            return had;
        }

        public bool IsEmitterOverridden(ParticleEmitter? target) => target is not null && target.HasDebugOverride;

        /// <summary>向可写静态 <see cref="ForceFieldData"/> 成员写入覆盖值，并在首次覆盖前保存原始快照。</summary>
        public bool ApplyForceFieldOverride(in StaticForceFieldAsset asset, in ForceFieldData newData, out string? error)
        {
            if (!asset.CanOverrideRuntime)
            {
                error = "该静态力场为只读字段或计算属性，运行时不可覆盖（可使用“导出 C# 代码”）。";
                return false;
            }

            if (!_overriddenFields.ContainsKey(asset.SourcePath))
            {
                asset.TryReadCurrent(out ForceFieldData original);
                _overriddenFields[asset.SourcePath] = (asset, original);
            }

            if (!asset.TryWrite(in newData, out error))
                return false;

            return true;
        }

        /// <summary>将静态 <see cref="ForceFieldData"/> 成员还原至首次覆盖前的原始快照。</summary>
        public bool RevertForceFieldOverride(in StaticForceFieldAsset asset, out ForceFieldData restoredOriginal, out string? error)
        {
            if (!_overriddenFields.TryGetValue(asset.SourcePath, out var record))
            {
                asset.TryReadCurrent(out restoredOriginal);
                error = null;
                return false;
            }

            restoredOriginal = record.Original;
            if (!record.Asset.TryWrite(in record.Original, out error))
                return false;

            _overriddenFields.Remove(asset.SourcePath);
            return true;
        }

        public bool TryGetOriginalForceField(in StaticForceFieldAsset asset, out ForceFieldData original)
        {
            if (_overriddenFields.TryGetValue(asset.SourcePath, out var record))
            {
                original = record.Original;
                return true;
            }

            asset.TryReadCurrent(out original);
            return true;
        }

        public bool IsForceFieldOverridden(string? sourcePath)
            => !string.IsNullOrEmpty(sourcePath) && _overriddenFields.ContainsKey(sourcePath);

        /// <summary>撤销全部已激活的静态粒子与力场覆盖（模组卸载或一键还原时调用）。</summary>
        public void RevertAll()
        {
            foreach (ParticleEmitter emitter in _overriddenEmitters)
                emitter.SetDebugOverride(null);
            _overriddenEmitters.Clear();

            foreach (var record in _overriddenFields.Values)
                record.Asset.TryWrite(in record.Original, out _);
            _overriddenFields.Clear();
        }
    }
}
#endif
