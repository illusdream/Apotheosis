#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using System.Reflection;
using Apotheosis.DebugTool.Inspector;
using Apotheosis.DebugTool.Theme;
using Apotheosis.Materials;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Emitters.Modules;
using Apotheosis.Runtime.Particles.Emitters.SpawnRules;
using Apotheosis.Runtime.Particles.Params;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Friflo.Engine.ECS;
using Hexa.NET.ImGui;
using Terraria;
using Terraria.ModLoader;
using XnaColor = Microsoft.Xna.Framework.Color;
using XnaQuat = Microsoft.Xna.Framework.Quaternion;
using XnaVec2 = Microsoft.Xna.Framework.Vector2;
using XnaVec3 = Microsoft.Xna.Framework.Vector3;
using XnaVec4 = Microsoft.Xna.Framework.Vector4;

namespace Apotheosis.DebugTool.Panels.Particles
{
    /// <summary>发射器模块栈与生成规则的反射驱动检视器（零硬编码支持任意 <see cref="IParticleSpawnModule"/>）。</summary>
    [NoJIT]
    internal static class ParticleModuleInspector
    {
        internal sealed class ParamBinding
        {
            public readonly ParameterInfo Param;
            public readonly string Label;
            public readonly MemberInfo ReadMember;
            public readonly PropertyInfo? ContainerProperty;
            public readonly Type EditType;
            public readonly DebugFieldAttribute? FieldAttr;
            public readonly ImGuiInspector.NumericBounds Bounds;

            public ParamBinding(ParameterInfo param, MemberInfo readMember, PropertyInfo? containerProperty, Type editType)
            {
                Param = param;
                ReadMember = readMember;
                ContainerProperty = containerProperty;
                EditType = editType;
                FieldAttr = readMember.GetCustomAttribute<DebugFieldAttribute>(inherit: true);
                Label = string.IsNullOrEmpty(FieldAttr?.Label) ? readMember.Name : FieldAttr.Label;
                Bounds = ImGuiInspector.BuildBounds(readMember);
            }

            public object? ReadValue(object module)
            {
                object? target = ContainerProperty is not null ? ContainerProperty.GetValue(module) : module;
                if (target is null) return null;
                return ReadMember is FieldInfo f ? f.GetValue(target) : ((PropertyInfo)ReadMember).GetValue(target);
            }
        }

        internal sealed class ModuleMetadata
        {
            public readonly Type Type;
            public readonly string DisplayName;
            public readonly ParticleSpawnPhase Phase;
            public readonly ConstructorInfo Ctor;
            public readonly ParamBinding[] Bindings;
            public readonly (Type Type, Func<ComponentTypes, bool> Predicate)[] RequiredAll;
            public readonly (string DisplayNames, Func<ComponentTypes, bool>[] Predicates)[] RequiredAny;

            public ModuleMetadata(Type type, string displayName, ParticleSpawnPhase phase, ConstructorInfo ctor, ParamBinding[] bindings,
                (Type, Func<ComponentTypes, bool>)[] requiredAll, (string, Func<ComponentTypes, bool>[])[] requiredAny)
            {
                Type = type; DisplayName = displayName; Phase = phase; Ctor = ctor; Bindings = bindings;
                RequiredAll = requiredAll; RequiredAny = requiredAny;
            }
        }

        internal readonly struct PhaseGroup
        {
            public readonly ParticleSpawnPhase Phase;
            public readonly ModuleMetadata[] Modules;

            public PhaseGroup(ParticleSpawnPhase phase, ModuleMetadata[] modules) { Phase = phase; Modules = modules; }
        }

        internal sealed class ValidationResult
        {
            public readonly List<string> GlobalErrors = new();
            public readonly string?[] ModuleErrors;

            public bool HasErrors => GlobalErrors.Count > 0 || HasModuleErrors;
            public bool HasModuleErrors { get; private set; }

            public ValidationResult(int moduleCount) => ModuleErrors = new string?[moduleCount];

            public void SetModuleError(int index, string message)
            {
                ModuleErrors[index] = string.IsNullOrEmpty(ModuleErrors[index]) ? message : $"{ModuleErrors[index]}; {message}";
                HasModuleErrors = true;
            }
        }

        private static readonly HashSet<Type> NativeInspectorTypes = new()
        {
            typeof(XnaVec2), typeof(XnaVec3), typeof(XnaVec4), typeof(XnaColor), typeof(XnaQuat),
            typeof(FloatRange), typeof(EmitterShape), typeof(RenderTargetHandle), typeof(MaterialHandle),
        };

        private static readonly MethodInfo HasComponentMethodDef = typeof(ParticleModuleInspector).GetMethod(nameof(HasComponentGeneric), BindingFlags.NonPublic | BindingFlags.Static)!;
        private static readonly Dictionary<Type, Func<ComponentTypes, bool>?> ComponentPredicates = new();
        private static readonly Dictionary<uint, int> BurstCountBuffers = new();
        private static Dictionary<Type, ModuleMetadata>? _metadataByType;
        private static PhaseGroup[]? _phaseGroups;

        /// <summary>按执行阶段分组返回全部可添加的具体模块元数据（自动跳过 <see cref="CustomSpawnModule"/>）。</summary>
        public static PhaseGroup[] GetPhaseGroups()
        {
            EnsureCatalog();
            return _phaseGroups!;
        }

        /// <summary>查询指定模块类型的缓存元数据。</summary>
        public static ModuleMetadata? GetMetadata(Type moduleType)
        {
            EnsureCatalog();
            return _metadataByType!.TryGetValue(moduleType, out ModuleMetadata? meta) ? meta : null;
        }

        /// <summary>返回模块友好的短名称。</summary>
        public static string GetDisplayName(Type moduleType)
        {
            string name = moduleType.Name;
            if (name.EndsWith("Module", StringComparison.Ordinal)) name = name[..^6];
            if (name.StartsWith("Init", StringComparison.Ordinal) && name.Length > 4) name = name[4..];
            return name;
        }

        /// <summary>使用默认值或引擎安全初值创建一个新模块实例。</summary>
        public static IParticleSpawnModule? CreateDefaultModule(ModuleMetadata meta, out string? error)
        {
            try
            {
                object?[] args = BuildDefaultArgs(meta.Type, meta.Ctor.GetParameters(), resolveRuntimeMaterial: true);
                error = null;
                return (IParticleSpawnModule)meta.Ctor.Invoke(args);
            }
            catch (Exception ex)
            {
                error = ex.InnerException?.Message ?? ex.Message;
                return null;
            }
        }

        /// <summary>绘制单个模块的构造参数编辑表单；任意参数改动时重建不可变模块实例并返回 true。</summary>
        public static bool DrawModuleEditor(ref IParticleSpawnModule module, out string? rebuildError)
        {
            rebuildError = null;
            if (module is CustomSpawnModule custom)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                ImGui.TextWrapped($"委托自定义模块（Phase: {custom.Phase}），只读保留。");
                ImGui.PopStyleColor();
                return false;
            }

            ModuleMetadata? meta = GetMetadata(module.GetType());
            if (meta is null || meta.Bindings.Length == 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                ImGui.TextUnformatted("（无可匹配的构造参数）");
                ImGui.PopStyleColor();
                return false;
            }

            object?[] args = new object?[meta.Bindings.Length];
            bool changed = false;

            if (ImGuiInspector.BeginPropertyTable("##mod_props", 128f))
            {
                for (int i = 0; i < meta.Bindings.Length; i++)
                {
                    ParamBinding b = meta.Bindings[i];
                    args[i] = b.ReadValue(module);

                    if (TryGetParamValueInnerType(b.EditType, out Type paramInner, out bool isNullableParam))
                    {
                        IParamValueBox? oldBox = args[i] as IParamValueBox;
                        string label = oldBox is not null && oldBox.IsBound
                            ? $"{b.Label} [{ParticleParamKeyRegistry.GetDebugName(oldBox.KeyId)}]"
                            : b.Label;
                        Type drawType = isNullableParam ? typeof(Nullable<>).MakeGenericType(paramInner) : paramInner;
                        object? editedInner = oldBox?.BoxDefaultValue();

                        if (ImGuiInspector.DrawValue(label, drawType, ref editedInner, b.FieldAttr, in b.Bounds, b.Param.Name))
                        {
                            if (editedInner is null)
                                args[i] = null;
                            else if (oldBox is not null)
                                args[i] = oldBox.WithDefaultValue(editedInner);
                            else
                                args[i] = Activator.CreateInstance(typeof(ParamValue<>).MakeGenericType(paramInner), editedInner);

                            changed = true;
                        }
                    }
                    else if (IsEditableStruct(b.EditType) && args[i] is not null)
                    {
                        // 嵌套配置 struct（如 ParticleSheetAnim / ParticleGravity）直接展开到同表行中，保持零硬编码。
                        if (ImGuiInspector.DrawObject(args[i]!, idPrefix: b.Param.Name))
                            changed = true;
                    }
                    else
                    {
                        if (ImGuiInspector.DrawValue(b.Label, b.EditType, ref args[i], b.FieldAttr, in b.Bounds, b.Param.Name))
                            changed = true;
                    }
                }
                ImGuiInspector.EndPropertyTable();
            }

            if (!changed) return false;

            try
            {
                module = (IParticleSpawnModule)meta.Ctor.Invoke(args);
                return true;
            }
            catch (Exception ex)
            {
                rebuildError = ex.InnerException?.Message ?? ex.Message;
                return false;
            }
        }

        /// <summary>绘制单条生成规则的编辑控件；改动时返回新的规则实例。</summary>
        public static bool DrawRuleEditor(ref IParticleSpawnRule rule)
        {
            if (rule is SpawnRateRule rateRule)
            {
                object? rate = rateRule.RateOverTime;
                if (ImGuiInspector.BeginPropertyTable("##rule_rate", 110f))
                {
                    bool changed = ImGuiInspector.DrawValue("RateOverTime", typeof(float), ref rate, idSuffix: "rate");
                    ImGuiInspector.EndPropertyTable();
                    if (changed)
                    {
                        float next = rate is float f && float.IsFinite(f) ? MathF.Max(0f, f) : 0f;
                        rule = new SpawnRateRule(next);
                        return true;
                    }
                }
                return false;
            }

            if (rule is SpawnBurstRule burstRule)
            {
                ParticleEmitterBurst b = burstRule.Burst;
                object? time = b.Time;
                int minCount = b.MinCount;
                int maxCount = b.MaxCount;
                object? cycles = b.Cycles;
                object? interval = b.Interval;
                bool changed = false;
                bool cyclesChanged = false;

                if (ImGuiInspector.BeginPropertyTable("##rule_burst", 110f))
                {
                    changed |= ImGuiInspector.DrawValue("Time", typeof(float), ref time, idSuffix: "time");
                    changed |= DrawDeferredNonNegativeInt("MinCount", "min", minCount, out minCount);
                    changed |= DrawDeferredNonNegativeInt("MaxCount", "max", maxCount, out maxCount);
                    cyclesChanged = ImGuiInspector.DrawValue("Cycles", typeof(int), ref cycles, idSuffix: "cycles");
                    changed |= cyclesChanged;
                    changed |= ImGuiInspector.DrawValue("Interval", typeof(float), ref interval, idSuffix: "interval");
                    ImGuiInspector.EndPropertyTable();
                }

                if (!changed) return false;
                float t = time is float tf && float.IsFinite(tf) ? MathF.Max(0f, tf) : 0f;
                int lo = Math.Max(0, minCount);
                int hi = Math.Max(0, maxCount);
                int cy = Math.Max(1, cycles is int ci ? ci : 1);
                float iv = interval is float ivf && float.IsFinite(ivf) ? MathF.Max(0f, ivf) : 0f;
                // 提高 Cycles 至 > 1 且未设间隔时自动补正间隔，防止构造器立即回落为 1。
                if (cyclesChanged && cy > 1 && iv <= 0f) iv = 0.25f;
                rule = new SpawnBurstRule(t, lo, hi, cy, iv);
                return true;
            }

            ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
            ImGui.TextUnformatted($"{rule.GetType().Name}（只读保留）");
            ImGui.PopStyleColor();
            return false;
        }

        /// <summary>校验当前模块栈的核心组件完整性与模块间依赖关系，供面板前置标红提示。</summary>
        public static ValidationResult ValidateModules(IReadOnlyList<IParticleSpawnModule> modules)
        {
            var result = new ValidationResult(modules.Count);
            ComponentTypes merged = default;
            for (int i = 0; i < modules.Count; i++)
            {
                ComponentTypes provided = modules[i].ProvidedComponents;
                merged.Add(in provided);
            }

            if (!merged.Has<ParticleLife>()) result.GlobalErrors.Add("缺少 ParticleLife（需添加 Life 模块）");
            if (!merged.Has<ParticleSpatial>()) result.GlobalErrors.Add("缺少 ParticleSpatial（需添加 SpawnShape 模块）");

            bool hasPose2D = merged.Has<ParticlePose2D>();
            bool hasPose3D = merged.Has<ParticlePose3D>();
            if (hasPose2D && hasPose3D) result.GlobalErrors.Add("Pose2D 与 Pose3D 互斥，必须二选一");
            else if (!hasPose2D && !hasPose3D) result.GlobalErrors.Add("缺少姿态模块（需添加 Pose2D 或 Pose3D）");

            for (int i = 0; i < modules.Count; i++)
            {
                ModuleMetadata? meta = GetMetadata(modules[i].GetType());
                if (meta is null) continue;

                for (int r = 0; r < meta.RequiredAll.Length; r++)
                {
                    if (!meta.RequiredAll[r].Predicate(merged))
                        result.SetModuleError(i, $"缺少依赖组件 {meta.RequiredAll[r].Type.Name}");
                }

                for (int r = 0; r < meta.RequiredAny.Length; r++)
                {
                    Func<ComponentTypes, bool>[] preds = meta.RequiredAny[r].Predicates;
                    bool satisfied = false;
                    for (int p = 0; p < preds.Length; p++)
                    {
                        if (preds[p](merged)) { satisfied = true; break; }
                    }
                    if (!satisfied)
                        result.SetModuleError(i, $"至少需要组件之一: {meta.RequiredAny[r].DisplayNames}");
                }
            }

            return result;
        }

        private static void EnsureCatalog()
        {
            if (_metadataByType is not null && _phaseGroups is not null) return;

            var byType = new Dictionary<Type, ModuleMetadata>();
            var addable = new List<ModuleMetadata>();
            Type iface = typeof(IParticleSpawnModule);

            foreach (Type type in typeof(ParticleModuleInspector).Assembly.GetTypes())
            {
                if (type.IsAbstract || type.IsInterface || !iface.IsAssignableFrom(type) || type.ContainsGenericParameters)
                    continue;
                if (type == typeof(CustomSpawnModule))
                    continue;

                if (!TrySelectConstructor(type, out ConstructorInfo? ctor, out ParamBinding[]? bindings))
                    continue;

                ParticleSpawnPhase phase = ProbePhase(type, ctor!);
                ((Type, Func<ComponentTypes, bool>)[] reqAll, (string, Func<ComponentTypes, bool>[])[] reqAny) = BuildRequirements(type);
                var meta = new ModuleMetadata(type, GetDisplayName(type), phase, ctor!, bindings!, reqAll, reqAny);
                byType[type] = meta;
                addable.Add(meta);
            }

            var grouped = new Dictionary<ParticleSpawnPhase, List<ModuleMetadata>>();
            for (int i = 0; i < addable.Count; i++)
            {
                ModuleMetadata m = addable[i];
                if (!grouped.TryGetValue(m.Phase, out List<ModuleMetadata>? list))
                    grouped[m.Phase] = list = new List<ModuleMetadata>();
                list.Add(m);
            }

            var phases = new List<ParticleSpawnPhase>(grouped.Keys);
            phases.Sort();
            var result = new PhaseGroup[phases.Count];
            for (int i = 0; i < phases.Count; i++)
            {
                List<ModuleMetadata> list = grouped[phases[i]];
                list.Sort(static (a, b) => string.CompareOrdinal(a.DisplayName, b.DisplayName));
                result[i] = new PhaseGroup(phases[i], list.ToArray());
            }

            _metadataByType = byType;
            _phaseGroups = result;
        }

        private static bool TrySelectConstructor(Type moduleType, out ConstructorInfo? bestCtor, out ParamBinding[]? bestBindings)
        {
            bestCtor = null;
            bestBindings = null;
            int bestMatched = -1, bestDirect = -1;
            bool bestAllMatched = false;

            const BindingFlags propFlags = BindingFlags.Public | BindingFlags.Instance;
            PropertyInfo[] props = moduleType.GetProperties(propFlags);

            foreach (ConstructorInfo ctor in moduleType.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
            {
                ParameterInfo[] parameters = ctor.GetParameters();
                var bindings = new List<ParamBinding>(parameters.Length);
                int matched = 0, direct = 0;

                for (int i = 0; i < parameters.Length; i++)
                {
                    ParameterInfo p = parameters[i];
                    if (TryBindParameter(p, props, out ParamBinding? binding, out bool isDirect))
                    {
                        bindings.Add(binding!);
                        matched++;
                        if (isDirect) direct++;
                    }
                }

                bool allMatched = matched == parameters.Length;
                // 优先 100% 绑定参数；其次覆盖更多扁平化参数（如 Drag/TileCollision），最后优先直接属性匹配（如 Life/SheetAnim）。
                bool better = bestCtor is null
                    || (allMatched && !bestAllMatched)
                    || (allMatched == bestAllMatched && matched > bestMatched)
                    || (allMatched == bestAllMatched && matched == bestMatched && direct > bestDirect);

                if (better)
                {
                    bestCtor = ctor;
                    bestBindings = bindings.ToArray();
                    bestAllMatched = allMatched;
                    bestMatched = matched;
                    bestDirect = direct;
                }
            }

            return bestCtor is not null && bestBindings is not null;
        }

        private static bool TryBindParameter(ParameterInfo param, PropertyInfo[] props, out ParamBinding? binding, out bool isDirect)
        {
            string pName = param.Name ?? string.Empty;
            Type pType = param.ParameterType;

            // 1. 直接匹配模块自身的公开只读属性
            for (int i = 0; i < props.Length; i++)
            {
                PropertyInfo prop = props[i];
                if (!prop.CanRead || prop.GetIndexParameters().Length > 0) continue;
                if (!string.Equals(prop.Name, pName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!IsCompatibleType(pType, prop.PropertyType)) continue;

                binding = new ParamBinding(param, prop, null, prop.PropertyType);
                isDirect = true;
                return true;
            }

            // 2. 向下查找配置 struct 属性内部的同名公开字段或属性
            const BindingFlags memberFlags = BindingFlags.Public | BindingFlags.Instance;
            for (int i = 0; i < props.Length; i++)
            {
                PropertyInfo prop = props[i];
                if (!prop.CanRead || prop.GetIndexParameters().Length > 0 || !IsConfigStruct(prop.PropertyType)) continue;

                foreach (FieldInfo f in prop.PropertyType.GetFields(memberFlags))
                {
                    if (string.Equals(f.Name, pName, StringComparison.OrdinalIgnoreCase) && IsCompatibleType(pType, f.FieldType))
                    {
                        binding = new ParamBinding(param, f, prop, f.FieldType);
                        isDirect = false;
                        return true;
                    }
                }

                foreach (PropertyInfo sub in prop.PropertyType.GetProperties(memberFlags))
                {
                    if (sub.CanRead && sub.GetIndexParameters().Length == 0
                        && string.Equals(sub.Name, pName, StringComparison.OrdinalIgnoreCase) && IsCompatibleType(pType, sub.PropertyType))
                    {
                        binding = new ParamBinding(param, sub, prop, sub.PropertyType);
                        isDirect = false;
                        return true;
                    }
                }
            }

            binding = null;
            isDirect = false;
            return false;
        }

        private static bool IsCompatibleType(Type paramType, Type memberType)
            => paramType == memberType || Nullable.GetUnderlyingType(paramType) == memberType;

        private static bool TryGetParamValueInnerType(Type type, out Type innerType, out bool isNullable)
        {
            Type? underlying = Nullable.GetUnderlyingType(type);
            Type candidate = underlying ?? type;
            if (candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(ParamValue<>))
            {
                innerType = candidate.GetGenericArguments()[0];
                isNullable = underlying is not null;
                return true;
            }

            innerType = null!;
            isNullable = false;
            return false;
        }

        private static bool IsConfigStruct(Type type)
            => type.IsValueType && !type.IsPrimitive && !type.IsEnum && Nullable.GetUnderlyingType(type) is null
               && !NativeInspectorTypes.Contains(type) && !TryGetParamValueInnerType(type, out _, out _);

        private static bool IsEditableStruct(Type type)
        {
            if (!IsConfigStruct(type)) return false;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            foreach (FieldInfo f in type.GetFields(flags))
                if (!f.IsInitOnly && !f.IsLiteral) return true;
            foreach (PropertyInfo p in type.GetProperties(flags))
                if (p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0) return true;
            return false;
        }

        private static ParticleSpawnPhase ProbePhase(Type moduleType, ConstructorInfo ctor)
        {
            try
            {
                // 扫描期严禁触发 DefaultInstancedAlpha 或预设材质懒创建，使用 Invalid 句柄安全探测 Phase。
                object?[] args = BuildDefaultArgs(moduleType, ctor.GetParameters(), resolveRuntimeMaterial: false);
                var instance = (IParticleSpawnModule)ctor.Invoke(args);
                return instance.Phase;
            }
            catch
            {
                return ParticleSpawnPhase.Behavior;
            }
        }

        private static object?[] BuildDefaultArgs(Type moduleType, ParameterInfo[] parameters, bool resolveRuntimeMaterial)
        {
            object?[] args = new object?[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                ParameterInfo p = parameters[i];
                if (p.HasDefaultValue && p.DefaultValue is not DBNull and not Missing)
                {
                    args[i] = p.DefaultValue;
                    continue;
                }
                args[i] = CreateDefaultValue(moduleType, p.ParameterType, p.Name ?? string.Empty, resolveRuntimeMaterial);
            }
            return args;
        }

        private static object? CreateDefaultValue(Type moduleType, Type type, string paramName, bool resolveRuntimeMaterial)
        {
            if (Nullable.GetUnderlyingType(type) is not null) return null;
            if (TryGetParamValueInnerType(type, out Type paramInner, out _))
            {
                object? innerDefault = CreateDefaultValue(moduleType, paramInner, paramName, resolveRuntimeMaterial);
                return Activator.CreateInstance(type, innerDefault);
            }
            if (type == typeof(FloatRange)) return new FloatRange(0.5f, 1.5f);
            if (type == typeof(EmitterShape)) return EmitterShape.Point();
            if (type == typeof(RenderTargetHandle)) return (RenderTargetHandle)BuiltInRenderTarget.AfterProjectiles;
            if (type == typeof(BuiltInRenderTarget)) return BuiltInRenderTarget.AfterProjectiles;
            if (type == typeof(MaterialHandle)) return ResolveDefaultMaterial(moduleType, resolveRuntimeMaterial);
            if (type == typeof(XnaVec2))
                return paramName.Contains("Size", StringComparison.OrdinalIgnoreCase) ? new XnaVec2(16f, 16f) : XnaVec2.Zero;
            if (type == typeof(XnaVec3))
                return paramName.Contains("Scale", StringComparison.OrdinalIgnoreCase) ? XnaVec3.One : XnaVec3.Zero;
            if (type == typeof(XnaVec4)) return XnaVec4.One;
            if (type == typeof(XnaQuat)) return XnaQuat.Identity;
            if (type == typeof(float)) return 1f;
            if (type == typeof(int)) return 1;
            if (type == typeof(short)) return (short)1;
            if (type == typeof(ushort)) return (ushort)1;
            if (type == typeof(byte)) return (byte)1;
            if (type == typeof(bool)) return false;
            if (type == typeof(string)) return string.Empty;
            if (type.IsEnum)
            {
                Array values = Enum.GetValues(type);
                return values.Length > 0 ? values.GetValue(0) : Activator.CreateInstance(type);
            }
            return type.IsValueType ? Activator.CreateInstance(type) : null;
        }

        private static ((Type, Func<ComponentTypes, bool>)[], (string, Func<ComponentTypes, bool>[])[]) BuildRequirements(Type modType)
        {
            var reqAll = new List<(Type, Func<ComponentTypes, bool>)>();
            var seen = new HashSet<Type>();
            foreach (RequiresComponentsAttribute attr in modType.GetCustomAttributes<RequiresComponentsAttribute>(inherit: true))
            {
                foreach (Type compType in attr.ComponentTypes)
                {
                    if (compType is null || !seen.Add(compType)) continue;
                    Func<ComponentTypes, bool>? pred = GetComponentPredicate(compType);
                    if (pred is not null) reqAll.Add((compType, pred));
                }
            }

            var reqAny = new List<(string, Func<ComponentTypes, bool>[])>();
            foreach (RequiresAnyComponentAttribute attr in modType.GetCustomAttributes<RequiresAnyComponentAttribute>(inherit: true))
            {
                var preds = new List<Func<ComponentTypes, bool>>();
                var names = new List<string>();
                foreach (Type compType in attr.ComponentTypes)
                {
                    if (compType is null) continue;
                    Func<ComponentTypes, bool>? pred = GetComponentPredicate(compType);
                    if (pred is not null) { preds.Add(pred); names.Add(compType.Name); }
                }
                if (preds.Count > 0) reqAny.Add((string.Join(" / ", names), preds.ToArray()));
            }

            return (reqAll.ToArray(), reqAny.ToArray());
        }

        private static Func<ComponentTypes, bool>? GetComponentPredicate(Type compType)
        {
            if (ComponentPredicates.TryGetValue(compType, out Func<ComponentTypes, bool>? cached)) return cached;
            if (!compType.IsValueType || !typeof(IComponent).IsAssignableFrom(compType) || compType.ContainsGenericParameters)
                return ComponentPredicates[compType] = null;

            MethodInfo closed = HasComponentMethodDef.MakeGenericMethod(compType);
            return ComponentPredicates[compType] = (Func<ComponentTypes, bool>)Delegate.CreateDelegate(typeof(Func<ComponentTypes, bool>), closed);
        }

        private static MaterialHandle ResolveDefaultMaterial(Type moduleType, bool resolveRuntimeMaterial)
        {
            if (!resolveRuntimeMaterial || Main.dedServ || RenderManager.IsUnloading)
                return MaterialHandle.Invalid;

            MaterialHandle preset = MaterialHandle.Invalid;
            try
            {
                if (moduleType == typeof(InitFogRenderModule)) preset = ParticleMaterials.FogAlpha;
                else if (moduleType == typeof(InitEndGlitchRenderModule)) preset = ParticleMaterials.EndGlitch;
                else if (moduleType == typeof(InitPhaseWarpRenderModule)) preset = ParticleMaterials.PhaseWarp;
                else if (moduleType == typeof(InitARealmPearlRenderModule)) preset = ParticleMaterials.ARealmPearl;
            }
            catch
            {
                // 预设材质尚未就绪时安全回退默认实例化材质，避免添加模块抛错。
            }

            return preset.IsValid ? preset : RenderManager.Materials.DefaultInstancedAlpha;
        }

        private static bool DrawDeferredNonNegativeInt(string label, string idSuffix, int current, out int committed)
        {
            committed = current;
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(label);
            ImGui.TableSetColumnIndex(1);
            ImGui.PushID(idSuffix);
            ImGui.SetNextItemWidth(-1f);

            // 按控件 ID 缓存编辑中整数，仅在回车或失焦后提交，防止输入中途排序交换污染另一端。
            uint itemId = ImGui.GetID("##v");
            bool isBuffered = BurstCountBuffers.TryGetValue(itemId, out int buffered);
            int editVal = isBuffered ? buffered : current;
            bool edited = ImGui.InputInt("##v", ref editVal, 0, 0);
            bool active = ImGui.IsItemActive();
            bool deactivatedAfterEdit = ImGui.IsItemDeactivatedAfterEdit();
            ImGui.PopID();

            if (active)
            {
                BurstCountBuffers[itemId] = editVal;
                return false;
            }
            if (isBuffered) BurstCountBuffers.Remove(itemId);
            if (!deactivatedAfterEdit && !(edited && !isBuffered)) return false;

            committed = Math.Max(0, editVal);
            return true;
        }

        private static bool HasComponentGeneric<T>(ComponentTypes types) where T : struct, IComponent => types.Has<T>();
    }
}
#endif
