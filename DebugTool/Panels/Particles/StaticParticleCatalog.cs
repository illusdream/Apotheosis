#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Fields;
using Terraria.ModLoader;

namespace Apotheosis.DebugTool.Panels.Particles
{
    /// <summary>反射发现的静态已烘焙 <see cref="ParticleEmitter"/> 资产条目。</summary>
    internal readonly struct StaticEmitterAsset
    {
        public readonly string DisplayName;
        public readonly string SourcePath;
        public readonly ParticleEmitter Emitter;

        public StaticEmitterAsset(string displayName, string sourcePath, ParticleEmitter emitter)
        {
            DisplayName = displayName;
            SourcePath = sourcePath;
            Emitter = emitter;
        }
    }

    /// <summary>反射发现的静态 <see cref="ForceFieldData"/> 预设条目（保留成员反射信息以支持运行时写回覆盖与撤销）。</summary>
    internal readonly struct StaticForceFieldAsset
    {
        public readonly string DisplayName;
        public readonly string SourcePath;
        public readonly ForceFieldData Data;
        public readonly FieldInfo? WritableField;
        public readonly PropertyInfo? WritableProperty;

        public bool CanOverrideRuntime => WritableField is not null || WritableProperty is not null;

        public StaticForceFieldAsset(string displayName, string sourcePath, in ForceFieldData data, FieldInfo? writableField, PropertyInfo? writableProperty)
        {
            DisplayName = displayName;
            SourcePath = sourcePath;
            Data = data;
            WritableField = writableField;
            WritableProperty = writableProperty;
        }

        public bool TryReadCurrent(out ForceFieldData value)
        {
            try
            {
                if (WritableField is not null && WritableField.GetValue(null) is ForceFieldData fv)
                {
                    value = fv;
                    return true;
                }
                if (WritableProperty is not null && WritableProperty.GetValue(null) is ForceFieldData pv)
                {
                    value = pv;
                    return true;
                }
            }
            catch { /* 忽略反射读取异常 */ }

            value = Data;
            return false;
        }

        public bool TryWrite(in ForceFieldData value, out string? error)
        {
            try
            {
                if (WritableField is not null)
                {
                    WritableField.SetValue(null, value);
                    error = null;
                    return true;
                }
                if (WritableProperty is not null)
                {
                    WritableProperty.SetValue(null, value);
                    error = null;
                    return true;
                }

                error = "该静态力场为只读字段或计算属性，运行时不可直接覆盖（可使用“导出 C# 代码”）。";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>模组程序集静态 <see cref="ParticleEmitter"/> 与 <see cref="ForceFieldData"/> 资产扫描目录。</summary>
    [NoJIT]
    internal sealed class StaticParticleCatalog
    {
        private readonly List<StaticEmitterAsset> _emitters = new();
        private readonly List<StaticForceFieldAsset> _forceFields = new();
        private bool _scanned;

        public IReadOnlyList<StaticEmitterAsset> Emitters
        {
            get
            {
                EnsureScanned();
                return _emitters;
            }
        }

        public IReadOnlyList<StaticForceFieldAsset> ForceFields
        {
            get
            {
                EnsureScanned();
                return _forceFields;
            }
        }

        public void EnsureScanned()
        {
            if (!_scanned)
                Refresh();
        }

        /// <summary>重新扫描本模组程序集中的所有静态 <see cref="ParticleEmitter"/> 与 <see cref="ForceFieldData"/> 成员。</summary>
        public void Refresh()
        {
            _emitters.Clear();
            _forceFields.Clear();
            _scanned = true;

            Assembly assembly = typeof(Apotheosis).Assembly;
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = Array.FindAll(ex.Types, static t => t is not null)!;
            }

            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly;

            for (int i = 0; i < types.Length; i++)
            {
                Type type = types[i];
                if (type.ContainsGenericParameters || type.IsDefined(typeof(CompilerGeneratedAttribute), false))
                    continue;

                string? ns = type.Namespace;
                if (ns is not null && ns.StartsWith("Apotheosis.DebugTool", StringComparison.Ordinal))
                    continue;

                if (type == typeof(ForceFieldData) || type == typeof(ParticleEmitter))
                    continue;

                ScanFields(type, flags);
                ScanProperties(type, flags);
            }

            _emitters.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName));
            _forceFields.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName));
        }

        private void ScanFields(Type type, BindingFlags flags)
        {
            FieldInfo[] fields;
            try { fields = type.GetFields(flags); }
            catch { return; }

            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo field = fields[i];
                if (field.IsDefined(typeof(CompilerGeneratedAttribute), false))
                    continue;

                Type ft = field.FieldType;
                if (ft == typeof(ParticleEmitter))
                {
                    try
                    {
                        if (field.GetValue(null) is ParticleEmitter { IsBaked: true } emitter)
                        {
                            string src = $"{type.Name}.{field.Name}";
                            string label = string.IsNullOrWhiteSpace(emitter.Name) ? src : $"{emitter.Name} ({src})";
                            _emitters.Add(new StaticEmitterAsset(label, src, emitter));
                        }
                    }
                    catch { /* 忽略运行时尚未就绪的静态成员 */ }
                }
                else if (ft == typeof(ForceFieldData))
                {
                    try
                    {
                        if (field.GetValue(null) is ForceFieldData data)
                        {
                            string src = $"{type.Name}.{field.Name}";
                            FieldInfo? writableField = !field.IsInitOnly && !field.IsLiteral ? field : null;
                            _forceFields.Add(new StaticForceFieldAsset($"{src} [{data.Kind}]", src, in data, writableField, null));
                        }
                    }
                    catch { /* 忽略运行时尚未就绪的静态成员 */ }
                }
            }
        }

        private void ScanProperties(Type type, BindingFlags flags)
        {
            PropertyInfo[] props;
            try { props = type.GetProperties(flags); }
            catch { return; }

            for (int i = 0; i < props.Length; i++)
            {
                PropertyInfo prop = props[i];
                if (!prop.CanRead || prop.GetIndexParameters().Length != 0 || prop.IsDefined(typeof(CompilerGeneratedAttribute), false))
                    continue;

                Type pt = prop.PropertyType;
                if (pt == typeof(ParticleEmitter))
                {
                    try
                    {
                        if (prop.GetValue(null) is ParticleEmitter { IsBaked: true } emitter)
                        {
                            string src = $"{type.Name}.{prop.Name}";
                            string label = string.IsNullOrWhiteSpace(emitter.Name) ? src : $"{emitter.Name} ({src})";
                            _emitters.Add(new StaticEmitterAsset(label, src, emitter));
                        }
                    }
                    catch { /* 忽略运行时尚未就绪的静态属性 */ }
                }
                else if (pt == typeof(ForceFieldData))
                {
                    try
                    {
                        if (prop.GetValue(null) is ForceFieldData data)
                        {
                            string src = $"{type.Name}.{prop.Name}";
                            PropertyInfo? writableProp = prop.CanWrite && prop.SetMethod is not null ? prop : null;
                            _forceFields.Add(new StaticForceFieldAsset($"{src} [{data.Kind}]", src, in data, null, writableProp));
                        }
                    }
                    catch { /* 忽略运行时尚未就绪的静态属性 */ }
                }
            }
        }
    }
}
#endif
