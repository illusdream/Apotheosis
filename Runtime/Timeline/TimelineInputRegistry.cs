#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Timeline.Serialization;

namespace Apotheosis.Runtime.Timeline
{
    /// <summary>轨道运行时按需解析叶目标的强类型委托，支持引用类型与值类型零装箱。</summary>
    public delegate bool TimelineTargetGetter<TLeaf>(out TLeaf target);

    /// <summary>从输入集合根对象提取指定叶目标的强类型委托。</summary>
    public delegate bool TimelineMemberExtractor<in TRoot, TLeaf>(TRoot root, out TLeaf target) where TRoot : TimelineInput;

    /// <summary>时间轴输入成员的静态描述符基类。</summary>
    public abstract class TimelineMemberDescriptor
    {
        internal TimelineMemberDescriptor(string key, Type leafType)
        {
            Key = key;
            LeafType = leafType;
            IsAnimationRuntime = typeof(AnimationRuntime).IsAssignableFrom(leafType);
        }

        /// <summary>成员在输入集合内的唯一键名。</summary>
        public string Key { get; }

        /// <summary>成员提取出的叶目标 CLR 类型。</summary>
        public Type LeafType { get; }

        /// <summary>该成员叶目标是否为 <see cref="AnimationRuntime"/>。</summary>
        public bool IsAnimationRuntime { get; }

        internal abstract ObjectTrack CreateTrack(string internalSlotId);
        internal abstract void CompileTrackData(TimelineTrackData trackData, ObjectTrack slot, in TimelineCompileContext context);
        internal abstract ITimelineTrackRuntime CreateTrackRuntime(TimelineTrack track, TimelineInput root, TimelineRuntime owner);
    }

    /// <summary>绑定具体根输入类型与叶目标类型的静态成员描述符。</summary>
    public sealed class TimelineMemberDescriptor<TRoot, TLeaf> : TimelineMemberDescriptor where TRoot : TimelineInput
    {
        private readonly TimelineMemberExtractor<TRoot, TLeaf> _extractor;

        internal TimelineMemberDescriptor(string key, TimelineMemberExtractor<TRoot, TLeaf> extractor) : base(key, typeof(TLeaf))
        {
            _extractor = extractor;
        }

        internal override ObjectTrack CreateTrack(string internalSlotId) => new ObjectTrack<TLeaf>(internalSlotId);

        internal override void CompileTrackData(TimelineTrackData trackData, ObjectTrack slot, in TimelineCompileContext context)
            => trackData.CompileInto((ObjectTrack<TLeaf>)slot, in context);

        internal override ITimelineTrackRuntime CreateTrackRuntime(TimelineTrack track, TimelineInput root, TimelineRuntime owner)
        {
            // 在闭合泛型内直接强转根对象并构造强类型路由委托，避免值类型叶目标装箱与运行期反射。
            TRoot typedRoot = (TRoot)root;
            TimelineMemberExtractor<TRoot, TLeaf> extractor = _extractor;
            TimelineTargetGetter<TLeaf> getter = (out TLeaf target) => extractor(typedRoot, out target);
            return ((TimelineTrack<TLeaf>)track).CreateRuntime(getter, owner);
        }
    }

    /// <summary>描述一类 <see cref="TimelineInput"/> 的静态元数据与成员路由表。</summary>
    public sealed class TimelineInputDescriptor
    {
        private readonly OrderedDictionary<string, TimelineMemberDescriptor> _members;

        internal TimelineInputDescriptor(string typeId, Type rootType, string? baseTypeId, string defaultId, bool resetOnComplete, OrderedDictionary<string, TimelineMemberDescriptor> members)
        {
            TypeId = typeId;
            RootType = rootType;
            BaseTypeId = baseTypeId;
            DefaultId = defaultId;
            ResetOnComplete = resetOnComplete;
            _members = members;
        }

        /// <summary>注册表中的稳定类型标识。</summary>
        public string TypeId { get; }

        /// <summary>对应的 <see cref="TimelineInput"/> 根类型。</summary>
        public Type RootType { get; }

        /// <summary>可选的继承基类类型标识。</summary>
        public string? BaseTypeId { get; }

        /// <summary>推荐默认输入标识。</summary>
        public string DefaultId { get; }

        /// <summary>时间轴自然完成且未全局还原时，是否仍自动复位本输入下属采样轨道。</summary>
        public bool ResetOnComplete { get; }

        /// <summary>输入集合对外暴露的全部成员描述符。</summary>
        public IReadOnlyDictionary<string, TimelineMemberDescriptor> Members => _members;

        internal OrderedDictionary<string, TimelineMemberDescriptor> MembersOrdered => _members;

        /// <summary>按键名查找成员描述符。</summary>
        public bool TryGetMember(string key, [NotNullWhen(true)] out TimelineMemberDescriptor? member)
        {
            if (string.IsNullOrEmpty(key))
            {
                member = null;
                return false;
            }
            return _members.TryGetValue(key, out member);
        }
    }

    /// <summary>基于特性扫描与强类型委托绑定的时间轴输入集合静态注册表。</summary>
    public static class TimelineInputRegistry
    {
        private const BindingFlags MemberScanFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        private static readonly MethodInfo CreatePropMethod = typeof(TimelineInputRegistry).GetMethod(nameof(CreatePropertyDescriptor), BindingFlags.NonPublic | BindingFlags.Static)!;
        private static readonly MethodInfo CreateNullablePropMethod =
            typeof(TimelineInputRegistry).GetMethod(nameof(CreateNullablePropertyDescriptor), BindingFlags.NonPublic | BindingFlags.Static)!;
        private static readonly MethodInfo CreateExtractorMethod =
            typeof(TimelineInputRegistry).GetMethod(nameof(CreateExtractorMethodDescriptor), BindingFlags.NonPublic | BindingFlags.Static)!;

        private static readonly HashSet<Assembly> RegisteredAssemblies = new();
        private static readonly OrderedDictionary<string, TimelineInputDescriptor> Descriptors = new(StringComparer.Ordinal);

        /// <summary>幂等扫描程序集中全部带 <see cref="TimelineInputAttribute"/> 的具体子类并按基类优先注册。</summary>
        public static void RegisterAssembly(Assembly assembly)
        {
            ArgumentNullException.ThrowIfNull(assembly);
            if (RegisteredAssemblies.Contains(assembly))
                return;

            Type?[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types;
            }

            List<Type> candidates = new();
            for (int i = 0; i < types.Length; i++)
            {
                Type? type = types[i];
                if (type is null || type.IsAbstract || type.IsGenericTypeDefinition || type.ContainsGenericParameters)
                    continue;
                if (!typeof(TimelineInput).IsAssignableFrom(type))
                    continue;
                if (type.IsDefined(typeof(TimelineInputAttribute), inherit: false))
                    candidates.Add(type);
            }

            // 按继承深度升序注册，确保注册顺序与基类依赖稳定。
            candidates.Sort(CompareByInheritanceDepth);
            for (int i = 0; i < candidates.Count; i++)
                Register(candidates[i]);

            RegisteredAssemblies.Add(assembly);
        }

        /// <summary>幂等注册单个带 <see cref="TimelineInputAttribute"/> 的具体 <see cref="TimelineInput"/> 子类。</summary>
        public static void Register(Type inputType)
        {
            ArgumentNullException.ThrowIfNull(inputType);
            if (!typeof(TimelineInput).IsAssignableFrom(inputType) || inputType == typeof(TimelineInput))
                throw new InvalidOperationException($"Type '{inputType.FullName}' must inherit from '{nameof(TimelineInput)}'.");
            if (inputType.IsAbstract || inputType.IsGenericTypeDefinition || inputType.ContainsGenericParameters)
                throw new InvalidOperationException($"TimelineInput type '{inputType.FullName}' must be a concrete non-generic class.");

            TimelineInputAttribute attr = inputType.GetCustomAttribute<TimelineInputAttribute>(inherit: false)
                ?? throw new InvalidOperationException($"TimelineInput type '{inputType.FullName}' is missing [{nameof(TimelineInputAttribute)}].");
            if (string.IsNullOrWhiteSpace(attr.DefaultId))
                throw new InvalidOperationException($"TimelineInput type '{inputType.FullName}' has an empty DefaultId.");

            string typeId = ResolveTypeId(inputType, attr);
            if (Descriptors.TryGetValue(typeId, out TimelineInputDescriptor? existing))
            {
                if (existing.RootType == inputType)
                    return;
                throw new InvalidOperationException(
                    $"TimelineInput typeId '{typeId}' is already registered for '{existing.RootType.FullName}', cannot re-register for '{inputType.FullName}'.");
            }

            // 沿基类链跳过抽象/开放泛型类查找最近具体 [TimelineInput] 基类，直接复用基类已建好的成员描述符避免重复反射。
            List<Type> hierarchy = new(4);
            for (Type? cur = inputType; cur is not null && cur != typeof(TimelineInput); cur = cur.BaseType)
                hierarchy.Add(cur);

            string? baseTypeId = null;
            int scanFromIndex = hierarchy.Count - 1;
            OrderedDictionary<string, TimelineMemberDescriptor> members = new(StringComparer.Ordinal);

            for (int i = 1; i < hierarchy.Count; i++)
            {
                Type candidateBase = hierarchy[i];
                if (candidateBase.IsAbstract || candidateBase.IsGenericTypeDefinition || candidateBase.ContainsGenericParameters)
                    continue;
                if (candidateBase.GetCustomAttribute<TimelineInputAttribute>(inherit: false) is not { } baseAttr)
                    continue;

                Register(candidateBase);
                baseTypeId = ResolveTypeId(candidateBase, baseAttr);

                // 基类注册后复查同 TypeId 冲突，避免父子类声明同一 TypeId 时抛底层 ArgumentException。
                if (Descriptors.TryGetValue(typeId, out TimelineInputDescriptor? conflict))
                {
                    throw new InvalidOperationException(
                        $"TimelineInput typeId '{typeId}' is already registered for '{conflict.RootType.FullName}', cannot re-register for '{inputType.FullName}'.");
                }

                OrderedDictionary<string, TimelineMemberDescriptor> baseMembers = Descriptors[baseTypeId].MembersOrdered;
                foreach (KeyValuePair<string, TimelineMemberDescriptor> pair in baseMembers)
                    members.Add(pair.Key, pair.Value);

                scanFromIndex = i - 1;
                break;
            }

            for (int i = scanFromIndex; i >= 0; i--)
                ScanDeclaredTargets(hierarchy[i], members);

            Descriptors.Add(typeId, new TimelineInputDescriptor(typeId, inputType, baseTypeId, attr.DefaultId, attr.ResetOnComplete, members));
        }

        /// <summary>按类型标识查询已注册的输入描述符。</summary>
        public static bool TryGet(string typeId, [NotNullWhen(true)] out TimelineInputDescriptor? descriptor)
        {
            if (string.IsNullOrEmpty(typeId))
            {
                descriptor = null;
                return false;
            }
            return Descriptors.TryGetValue(typeId, out descriptor);
        }

        /// <summary>按注册顺序返回全部已注册的输入描述符。</summary>
        public static IReadOnlyList<TimelineInputDescriptor> GetAll() => Descriptors.Values;

        private static string ResolveTypeId(Type inputType, TimelineInputAttribute attr)
            => string.IsNullOrWhiteSpace(attr.TypeId) ? inputType.Name : attr.TypeId!;

        private static int CompareByInheritanceDepth(Type a, Type b)
        {
            int depthDiff = GetInheritanceDepth(a).CompareTo(GetInheritanceDepth(b));
            return depthDiff != 0 ? depthDiff : StringComparer.Ordinal.Compare(a.FullName, b.FullName);
        }

        private static int GetInheritanceDepth(Type type)
        {
            int depth = 0;
            for (Type? cur = type.BaseType; cur is not null; cur = cur.BaseType)
                depth++;
            return depth;
        }

        private static void ScanDeclaredTargets(Type declaringType, OrderedDictionary<string, TimelineMemberDescriptor> members)
        {
            HashSet<string> declaredKeys = new(StringComparer.Ordinal);

            PropertyInfo[] properties = declaringType.GetProperties(MemberScanFlags);
            for (int i = 0; i < properties.Length; i++)
            {
                PropertyInfo prop = properties[i];
                if (prop.GetCustomAttribute<TimelineTargetAttribute>(inherit: false) is not { } targetAttr)
                    continue;

                string key = ValidateTargetKey(declaringType, prop.Name, targetAttr.Key, declaredKeys);
                members[key] = BuildPropertyDescriptor(declaringType, prop, key);
            }

            MethodInfo[] methods = declaringType.GetMethods(MemberScanFlags);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];
                if (method.GetCustomAttribute<TimelineTargetAttribute>(inherit: false) is not { } targetAttr)
                    continue;

                string key = ValidateTargetKey(declaringType, method.Name, targetAttr.Key, declaredKeys);
                members[key] = BuildMethodDescriptor(declaringType, method, key);
            }
        }

        private static string ValidateTargetKey(Type declaringType, string memberName, string? key, HashSet<string> declaredKeys)
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new InvalidOperationException($"[{nameof(TimelineTargetAttribute)}] on '{declaringType.FullName}.{memberName}' has an empty key.");
            if (!declaredKeys.Add(key))
                throw new InvalidOperationException($"Duplicate [{nameof(TimelineTargetAttribute)}] key '{key}' declared on '{declaringType.FullName}'.");
            return key;
        }

        private static TimelineMemberDescriptor BuildPropertyDescriptor(Type declaringType, PropertyInfo prop, string key)
        {
            MethodInfo? getter = prop.GetGetMethod(nonPublic: true);
            if (getter is null || !getter.IsPublic)
                throw new InvalidOperationException($"[{nameof(TimelineTargetAttribute)}] property '{declaringType.FullName}.{prop.Name}' must have a public getter.");
            if (getter.IsStatic)
                throw new InvalidOperationException($"[{nameof(TimelineTargetAttribute)}] property '{declaringType.FullName}.{prop.Name}' cannot be static.");
            if (prop.GetIndexParameters().Length != 0)
                throw new InvalidOperationException($"[{nameof(TimelineTargetAttribute)}] property '{declaringType.FullName}.{prop.Name}' cannot be an indexer.");

            Type propType = prop.PropertyType;
            if (propType.IsByRef || propType.IsByRefLike || propType.IsPointer)
                throw new InvalidOperationException($"[{nameof(TimelineTargetAttribute)}] property '{declaringType.FullName}.{prop.Name}' has unsupported type '{propType.FullName}'.");

            if (Nullable.GetUnderlyingType(propType) is Type underlying)
                return (TimelineMemberDescriptor)CreateNullablePropMethod.MakeGenericMethod(declaringType, underlying).Invoke(null, [key, getter])!;

            return (TimelineMemberDescriptor)CreatePropMethod.MakeGenericMethod(declaringType, propType).Invoke(null, [key, getter])!;
        }

        private static TimelineMemberDescriptor BuildMethodDescriptor(Type declaringType, MethodInfo method, string key)
        {
            if (!method.IsPublic || method.IsStatic || method.IsSpecialName || method.IsGenericMethod || method.IsGenericMethodDefinition)
                throw new InvalidOperationException($"[{nameof(TimelineTargetAttribute)}] method '{declaringType.FullName}.{method.Name}' must be a public non-static non-generic instance method.");

            ParameterInfo[] parameters = method.GetParameters();
            if (method.ReturnType != typeof(bool) || parameters.Length != 1 || !parameters[0].IsOut || !parameters[0].ParameterType.IsByRef)
                throw new InvalidOperationException($"[{nameof(TimelineTargetAttribute)}] method '{declaringType.FullName}.{method.Name}' must have signature 'bool Method(out TLeaf target)'.");

            Type leafType = parameters[0].ParameterType.GetElementType()!;
            if (leafType.IsByRefLike || leafType.IsPointer)
                throw new InvalidOperationException($"[{nameof(TimelineTargetAttribute)}] method '{declaringType.FullName}.{method.Name}' has unsupported leaf type '{leafType.FullName}'.");

            return (TimelineMemberDescriptor)CreateExtractorMethod.MakeGenericMethod(declaringType, leafType).Invoke(null, [key, method])!;
        }

        private static TimelineMemberDescriptor CreatePropertyDescriptor<TRoot, TLeaf>(string key, MethodInfo getterMethod)
            where TRoot : TimelineInput
        {
            Func<TRoot, TLeaf> getter = (Func<TRoot, TLeaf>)Delegate.CreateDelegate(typeof(Func<TRoot, TLeaf>), getterMethod);
            TimelineMemberExtractor<TRoot, TLeaf> extractor;
            if (typeof(TLeaf).IsValueType)
            {
                extractor = (TRoot root, out TLeaf target) =>
                {
                    target = getter(root);
                    return true;
                };
            }
            else
            {
                extractor = (TRoot root, out TLeaf target) =>
                {
                    TLeaf value = getter(root);
                    if (value is null)
                    {
                        target = default!;
                        return false;
                    }
                    target = value;
                    return true;
                };
            }
            return new TimelineMemberDescriptor<TRoot, TLeaf>(key, extractor);
        }

        private static TimelineMemberDescriptor CreateNullablePropertyDescriptor<TRoot, TLeaf>(string key, MethodInfo getterMethod)
            where TRoot : TimelineInput where TLeaf : struct
        {
            Func<TRoot, TLeaf?> getter = (Func<TRoot, TLeaf?>)Delegate.CreateDelegate(typeof(Func<TRoot, TLeaf?>), getterMethod);
            TimelineMemberExtractor<TRoot, TLeaf> extractor = (TRoot root, out TLeaf target) =>
            {
                TLeaf? value = getter(root);
                if (!value.HasValue)
                {
                    target = default;
                    return false;
                }
                target = value.Value;
                return true;
            };
            return new TimelineMemberDescriptor<TRoot, TLeaf>(key, extractor);
        }

        private static TimelineMemberDescriptor CreateExtractorMethodDescriptor<TRoot, TLeaf>(string key, MethodInfo method)
            where TRoot : TimelineInput
        {
            TimelineMemberExtractor<TRoot, TLeaf> extractor = (TimelineMemberExtractor<TRoot, TLeaf>)Delegate.CreateDelegate(typeof(TimelineMemberExtractor<TRoot, TLeaf>), method);
            return new TimelineMemberDescriptor<TRoot, TLeaf>(key, extractor);
        }
    }
}
