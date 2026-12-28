#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Apotheosis.DebugTool.Theme;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Particles.Emitters;
using Hexa.NET.ImGui;
using Terraria.ModLoader;
using SysVec2 = System.Numerics.Vector2;
using SysVec3 = System.Numerics.Vector3;
using SysVec4 = System.Numerics.Vector4;
using XnaColor = Microsoft.Xna.Framework.Color;
using XnaVec2 = Microsoft.Xna.Framework.Vector2;
using XnaVec3 = Microsoft.Xna.Framework.Vector3;
using XnaVec4 = Microsoft.Xna.Framework.Vector4;

namespace Apotheosis.DebugTool.Inspector
{
    /// <summary>基于一次缓存反射的轻量 ImGui 属性检视器。</summary>
    [NoJIT]
    public static partial class ImGuiInspector
    {
        private const string DefaultFloatFormat = "%.3f";
        private const int MaxStringLength = 256;

        private static readonly Dictionary<Type, MemberEntry[]> MemberCache = new();
        private static readonly Dictionary<Type, EnumMetadata> EnumCache = new();

        // 跟踪当前是否处于 BeginPropertyTable 打开的双列表内，使 DrawValue 可安全复用或独立调用。
        private static int _tableDepth;

        /// <summary>开启左标签右控件的双列属性表。</summary>
        public static bool BeginPropertyTable(string id, float labelColumnWidth = 140f)
        {
            if (!ImGui.BeginTable(id, 2, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable))
                return false;
            ImGui.TableSetupColumn("Property", ImGuiTableColumnFlags.WidthFixed, labelColumnWidth);
            ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch);
            _tableDepth++;
            return true;
        }

        /// <summary>结束由 <see cref="BeginPropertyTable"/> 开启的属性表。</summary>
        public static void EndPropertyTable()
        {
            if (_tableDepth > 0)
                _tableDepth--;
            ImGui.EndTable();
        }

        /// <summary>绘制对象全部可读写公开字段与非索引属性，有修改时写回并返回 true。</summary>
        public static bool DrawObject(object target, Func<string, bool>? filter = null, string? idPrefix = null)
        {
            MemberEntry[] members = GetMembers(target.GetType());
            bool hasPrefix = !string.IsNullOrEmpty(idPrefix);
            if (hasPrefix)
                ImGui.PushID(idPrefix);

            bool anyChanged = false;
            for (int i = 0; i < members.Length; i++)
            {
                MemberEntry m = members[i];
                if (filter != null && !filter(m.Name))
                    continue;
                object? value = m.GetValue(target);
                if (DrawValueCore(m.Label, m.ValueType, ref value, m.Attr, in m.Bounds, m.Name))
                {
                    m.SetValue(target, value);
                    anyChanged = true;
                }
            }

            if (hasPrefix)
                ImGui.PopID();
            return anyChanged;
        }

        /// <summary>绘制结构体成员并在产生修改时拆箱写回引用目标。</summary>
        public static bool DrawStruct<T>(ref T target, Func<string, bool>? filter = null, string? idPrefix = null) where T : struct
        {
            object boxed = target;
            bool changed = DrawObject(boxed, filter, idPrefix);
            if (changed)
                target = (T)boxed;
            return changed;
        }

        /// <summary>按类型分派绘制单个属性控件；若当前处于属性表内则自动输出为双列行。</summary>
        public static bool DrawValue(string label, Type valueType, ref object? value, DebugFieldAttribute? attr = null, string? idSuffix = null)
            => DrawValueCore(label, valueType, ref value, attr, default, idSuffix);

        /// <summary>按关联成员的特性元数据绘制单个属性控件，复用数值边界合并逻辑。</summary>
        public static bool DrawValue(string label, Type valueType, ref object? value, MemberInfo? metadataMember, string? idSuffix = null)
        {
            if (metadataMember is null)
                return DrawValueCore(label, valueType, ref value, null, default, idSuffix);
            DebugFieldAttribute? attr = metadataMember.GetCustomAttribute<DebugFieldAttribute>(inherit: true);
            NumericBounds bounds = BuildBounds(metadataMember);
            return DrawValueCore(label, valueType, ref value, attr, in bounds, idSuffix);
        }

        internal static bool DrawValue(string label, Type valueType, ref object? value, DebugFieldAttribute? attr, in NumericBounds bounds, string? idSuffix = null)
            => DrawValueCore(label, valueType, ref value, attr, in bounds, idSuffix);

        private static bool DrawValueCore(string label, Type valueType, ref object? value, DebugFieldAttribute? attr, in NumericBounds bounds, string? idSuffix)
        {
            if (_tableDepth > 0)
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(label);
                ImGui.TableSetColumnIndex(1);
                ImGui.PushID(string.IsNullOrEmpty(idSuffix) ? label : idSuffix);
                ImGui.SetNextItemWidth(-1f);
                bool changed = DrawEditorControl("##v", valueType, ref value, attr, in bounds);
                ImGui.PopID();
                return changed;
            }
            return DrawEditorControl(string.IsNullOrEmpty(idSuffix) ? label : $"{label}##{idSuffix}", valueType, ref value, attr, in bounds);
        }

        private static bool DrawEditorControl(string id, Type type, ref object? value, DebugFieldAttribute? attr, in NumericBounds bounds)
        {
            if (Nullable.GetUnderlyingType(type) is { } underlying)
            {
                bool hasValue = value != null;
                // 表外独立绘制且为空时直接在 Checkbox 上显示字段名，避免出现无标签裸复选框。
                bool changed = ImGui.Checkbox(hasValue || _tableDepth > 0 ? $"##null_{id}" : id, ref hasValue);
                if (changed)
                    value = hasValue ? ClampValue(Activator.CreateInstance(underlying), attr, in bounds) : null;
                if (hasValue)
                {
                    ImGui.SameLine();
                    ImGui.SetNextItemWidth(-1f);
                    object? inner = value;
                    if (DrawEditorControl(id, underlying, ref inner, attr, in bounds)) { value = inner; changed = true; }
                }
                return changed;
            }

            if (type == typeof(bool))
            {
                bool cur = value is bool b && b;
                if (!ImGui.Checkbox(id, ref cur)) return false;
                value = cur;
                return true;
            }

            string fmt = string.IsNullOrEmpty(attr?.Format) ? DefaultFloatFormat : attr.Format;
            float lo = bounds.UseSlider ? (float)bounds.Min!.Value : 0f, hi = bounds.UseSlider ? (float)bounds.Max!.Value : 0f;
            if (type == typeof(float))
            {
                float cur = value is float f ? f : 0f;
                bool ok = bounds.UseSlider ? ImGui.SliderFloat(id, ref cur, lo, hi, fmt, ImGuiSliderFlags.ClampOnInput) : ImGui.InputFloat(id, ref cur, 0f, 0f, fmt);
                if (!ok) return false;
                value = ClampFloat(cur, in bounds);
                return true;
            }

            if (type == typeof(int)) return DrawInt(id, type, ref value, attr, in bounds, int.MinValue, int.MaxValue);
            if (type == typeof(short)) return DrawInt(id, type, ref value, attr, in bounds, short.MinValue, short.MaxValue);
            if (type == typeof(ushort)) return DrawInt(id, type, ref value, attr, in bounds, ushort.MinValue, ushort.MaxValue);
            if (type == typeof(byte)) return DrawInt(id, type, ref value, attr, in bounds, byte.MinValue, byte.MaxValue);
            if (type == typeof(sbyte)) return DrawInt(id, type, ref value, attr, in bounds, sbyte.MinValue, sbyte.MaxValue);

            if (type == typeof(XnaVec2))
            {
                SysVec2 vec = value is XnaVec2 v ? new(v.X, v.Y) : SysVec2.Zero;
                bool ok = bounds.UseSlider ? ImGui.SliderFloat2(id, ref vec, lo, hi, fmt, ImGuiSliderFlags.ClampOnInput) : ImGui.InputFloat2(id, ref vec, fmt);
                if (!ok) return false;
                value = new XnaVec2(ClampFloat(vec.X, in bounds), ClampFloat(vec.Y, in bounds));
                return true;
            }

            if (type == typeof(XnaVec3))
            {
                SysVec3 vec = value is XnaVec3 v ? new(v.X, v.Y, v.Z) : SysVec3.Zero;
                bool ok = bounds.UseSlider ? ImGui.SliderFloat3(id, ref vec, lo, hi, fmt, ImGuiSliderFlags.ClampOnInput) : ImGui.InputFloat3(id, ref vec, fmt);
                if (!ok) return false;
                value = new XnaVec3(ClampFloat(vec.X, in bounds), ClampFloat(vec.Y, in bounds), ClampFloat(vec.Z, in bounds));
                return true;
            }

            if (type == typeof(XnaVec4))
            {
                SysVec4 vec = value is XnaVec4 v ? new(v.X, v.Y, v.Z, v.W) : SysVec4.Zero;
                if (attr is { IsHdrColor: true })
                {
                    if (!ImGui.ColorEdit4(id, ref vec, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.Hdr)) return false;
                    value = new XnaVec4(vec.X, vec.Y, vec.Z, vec.W);
                    return true;
                }
                bool ok = bounds.UseSlider ? ImGui.SliderFloat4(id, ref vec, lo, hi, fmt, ImGuiSliderFlags.ClampOnInput) : ImGui.InputFloat4(id, ref vec, fmt);
                if (!ok) return false;
                value = new XnaVec4(ClampFloat(vec.X, in bounds), ClampFloat(vec.Y, in bounds), ClampFloat(vec.Z, in bounds), ClampFloat(vec.W, in bounds));
                return true;
            }

            if (type == typeof(XnaColor)) return DrawColor(id, ref value, attr);
            if (type.IsEnum) return DrawEnum(id, type, ref value);
            if (TryDrawEngineType(id, type, ref value, attr, in bounds, out bool engineChanged)) return engineChanged;

            if (type == typeof(string))
            {
                string text = value as string ?? string.Empty;
                if (!ImGui.InputText(id, ref text, MaxStringLength)) return false;
                value = text;
                return true;
            }

            ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
            ImGui.TextUnformatted(value?.ToString() ?? "null");
            ImGui.PopStyleColor();
            return false;
        }

        private static bool DrawInt(string id, Type targetType, ref object? value, DebugFieldAttribute? attr, in NumericBounds bounds, int typeMin, int typeMax)
        {
            int cur = value switch { int iv => iv, short sv => sv, ushort usv => usv, byte bv => bv, sbyte sbv => sbv, _ => 0 };
            (int min, int max, bool useSlider) = ResolveIntBounds(in bounds, typeMin, typeMax);
            string fmt = string.IsNullOrEmpty(attr?.Format) ? "%d" : attr.Format;
            bool ok = useSlider ? ImGui.SliderInt(id, ref cur, min, max, fmt, ImGuiSliderFlags.ClampOnInput) : ImGui.InputInt(id, ref cur, 0, 0);
            if (!ok) return false;

            int clamped = Math.Clamp(cur, min, max);
            if (targetType == typeof(byte)) value = (byte)clamped;
            else if (targetType == typeof(sbyte)) value = (sbyte)clamped;
            else if (targetType == typeof(ushort)) value = (ushort)clamped;
            else if (targetType == typeof(short)) value = (short)clamped;
            else value = clamped;
            return true;
        }

        private static bool DrawColor(string id, ref object? value, DebugFieldAttribute? attr)
        {
            XnaColor src = value is XnaColor c ? c : XnaColor.White;
            if (attr is { UseRgbColor: true })
            {
                SysVec3 rgb = new(src.R / 255f, src.G / 255f, src.B / 255f);
                if (!ImGui.ColorEdit3(id, ref rgb)) return false;
                value = new XnaColor(ToByte(rgb.X), ToByte(rgb.Y), ToByte(rgb.Z), (byte)255);
                return true;
            }
            SysVec4 rgba = new(src.R / 255f, src.G / 255f, src.B / 255f, src.A / 255f);
            if (!ImGui.ColorEdit4(id, ref rgba)) return false;
            value = new XnaColor(ToByte(rgba.X), ToByte(rgba.Y), ToByte(rgba.Z), ToByte(rgba.W));
            return true;
        }

        private static bool DrawEnum(string id, Type enumType, ref object? value)
        {
            if (!EnumCache.TryGetValue(enumType, out EnumMetadata meta))
                EnumCache[enumType] = meta = new EnumMetadata(enumType);
            if (meta.IsFlags)
                return DrawFlagsEnum(id, enumType, in meta, ref value);

            int index = value != null ? Array.IndexOf(meta.Values, value) : -1;
            if (!ImGui.Combo(id, ref index, meta.Names, meta.Names.Length) || index < 0 || index >= meta.Values.Length) return false;
            value = meta.Values.GetValue(index);
            return true;
        }

        private static bool DrawFlagsEnum(string id, Type enumType, in EnumMetadata meta, ref object? value)
        {
            ulong cur = value != null ? EnumToUInt64(enumType, value) : 0UL;
            ulong next = cur;
            bool changed = false;

            ImGui.PushID(id);
            if (ImGui.SmallButton("None")) { next = 0UL; changed = true; }
            ImGui.SameLine();
            if (ImGui.SmallButton("All")) { next = meta.AllValue; changed = true; }

            // 若当前值含单比特项之外的位（且并非全选），显示提示以免静默丢失信息。
            ulong extra = cur & ~meta.AllSingleMask;
            if (extra != 0 && cur != meta.AllValue)
            {
                ImGui.SameLine();
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                ImGui.TextUnformatted($"(+0x{extra:X})");
                ImGui.PopStyleColor();
            }

            // 以当前列右边界流式换行排列复选框，避免撑破双列属性表。
            float wrapX = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            ImGuiStylePtr style = ImGui.GetStyle();
            float spacing = style.ItemSpacing.X;
            float boxWidth = ImGui.GetFrameHeight() + style.ItemInnerSpacing.X;
            for (int i = 0; i < meta.FlagBits.Length; i++)
            {
                ulong bit = meta.FlagBits[i];
                bool isSet = (cur & bit) != 0;
                if (i > 0)
                {
                    float itemWidth = boxWidth + ImGui.CalcTextSize(meta.FlagNames[i]).X;
                    if (ImGui.GetItemRectMax().X + spacing + itemWidth < wrapX)
                        ImGui.SameLine();
                }
                if (ImGui.Checkbox(meta.FlagNames[i], ref isSet))
                {
                    next = isSet ? (next | bit) : (next & ~bit);
                    changed = true;
                }
            }

            if (meta.FlagBits.Length == 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                ImGui.TextUnformatted(value?.ToString() ?? "0");
                ImGui.PopStyleColor();
            }

            ImGui.PopID();
            if (!changed || next == cur) return false;
            value = UInt64ToEnum(enumType, next);
            return true;
        }

        private static ulong EnumToUInt64(Type enumType, object value) => Type.GetTypeCode(Enum.GetUnderlyingType(enumType)) switch
        {
            // 装箱枚举不匹配原始整型模式，先按有符号/无符号底层类型分流并按位宽掩码，避免负值或高位标志触发 OverflowException。
            TypeCode.SByte => unchecked((ulong)Convert.ToInt64(value)) & 0xFFUL,
            TypeCode.Int16 => unchecked((ulong)Convert.ToInt64(value)) & 0xFFFFUL,
            TypeCode.Int32 => unchecked((ulong)Convert.ToInt64(value)) & 0xFFFFFFFFUL,
            TypeCode.Int64 => unchecked((ulong)Convert.ToInt64(value)),
            TypeCode.Byte or TypeCode.UInt16 or TypeCode.UInt32 or TypeCode.UInt64 => Convert.ToUInt64(value),
            _ => throw new NotSupportedException($"Unsupported enum underlying type: {Enum.GetUnderlyingType(enumType)}"),
        };

        private static object UInt64ToEnum(Type enumType, ulong bits) => Type.GetTypeCode(Enum.GetUnderlyingType(enumType)) switch
        {
            TypeCode.SByte => Enum.ToObject(enumType, unchecked((sbyte)bits)),
            TypeCode.Int16 => Enum.ToObject(enumType, unchecked((short)bits)),
            TypeCode.Int32 => Enum.ToObject(enumType, unchecked((int)bits)),
            TypeCode.Int64 => Enum.ToObject(enumType, unchecked((long)bits)),
            TypeCode.Byte => Enum.ToObject(enumType, unchecked((byte)bits)),
            TypeCode.UInt16 => Enum.ToObject(enumType, unchecked((ushort)bits)),
            TypeCode.UInt32 => Enum.ToObject(enumType, unchecked((uint)bits)),
            TypeCode.UInt64 => Enum.ToObject(enumType, bits),
            _ => throw new NotSupportedException($"Unsupported enum underlying type: {Enum.GetUnderlyingType(enumType)}"),
        };

        private static object? ClampValue(object? value, DebugFieldAttribute? attr, in NumericBounds bounds) => value switch
        {
            float f => ClampFloat(f, in bounds),
            FloatRange fr => new FloatRange(ClampFloat(fr.Min, in bounds), ClampFloat(fr.Max, in bounds)),
            int iv => ClampInt(iv, in bounds, int.MinValue, int.MaxValue),
            short sv => (short)ClampInt(sv, in bounds, short.MinValue, short.MaxValue),
            ushort usv => (ushort)ClampInt(usv, in bounds, ushort.MinValue, ushort.MaxValue),
            byte bv => (byte)ClampInt(bv, in bounds, byte.MinValue, byte.MaxValue),
            sbyte sbv => (sbyte)ClampInt(sbv, in bounds, sbyte.MinValue, sbyte.MaxValue),
            XnaVec2 v2 => new XnaVec2(ClampFloat(v2.X, in bounds), ClampFloat(v2.Y, in bounds)),
            XnaVec3 v3 => new XnaVec3(ClampFloat(v3.X, in bounds), ClampFloat(v3.Y, in bounds), ClampFloat(v3.Z, in bounds)),
            XnaVec4 v4 when attr is not { IsHdrColor: true } => new XnaVec4(ClampFloat(v4.X, in bounds), ClampFloat(v4.Y, in bounds), ClampFloat(v4.Z, in bounds), ClampFloat(v4.W, in bounds)),
            _ => value,
        };

        private static float ClampFloat(float v, in NumericBounds bounds)
        {
            if (bounds.Min.HasValue && bounds.Max.HasValue && bounds.Min.Value > bounds.Max.Value) return v;
            if (bounds.Min.HasValue) v = Math.Max(v, (float)bounds.Min.Value);
            if (bounds.Max.HasValue) v = Math.Min(v, (float)bounds.Max.Value);
            return v;
        }

        private static int ClampInt(int v, in NumericBounds bounds, int typeMin, int typeMax)
        {
            (int min, int max, _) = ResolveIntBounds(in bounds, typeMin, typeMax);
            return Math.Clamp(v, min, max);
        }

        private static (int Min, int Max, bool UseSlider) ResolveIntBounds(in NumericBounds bounds, int typeMin, int typeMax)
        {
            int min = typeMin, max = typeMax;
            bool inverted = bounds.Min.HasValue && bounds.Max.HasValue && bounds.Min.Value > bounds.Max.Value;
            if (!inverted)
            {
                // 先在 double 域钳位再强转 int，避免极大边界值溢出。
                if (bounds.Min.HasValue) min = (int)Math.Clamp(Math.Ceiling(bounds.Min.Value), typeMin, typeMax);
                if (bounds.Max.HasValue) max = (int)Math.Clamp(Math.Floor(bounds.Max.Value), typeMin, typeMax);
            }
            if (min > max) return (typeMin, typeMax, false);
            return (min, max, !inverted && bounds.UseSlider && max > min);
        }

        internal static NumericBounds BuildBounds(MemberInfo member)
        {
            DebugRangeAttribute? range = member.GetCustomAttribute<DebugRangeAttribute>(inherit: true);
            DebugMinAttribute? minAttr = member.GetCustomAttribute<DebugMinAttribute>(inherit: true);
            DebugMaxAttribute? maxAttr = member.GetCustomAttribute<DebugMaxAttribute>(inherit: true);
            bool hasValidRange = range is { IsValid: true };
            double? min = hasValidRange ? range!.Min : null;
            double? max = hasValidRange ? range!.Max : null;
            if (minAttr != null && !double.IsNaN(minAttr.Min)) min = min.HasValue ? Math.Max(min.Value, minAttr.Min) : minAttr.Min;
            if (maxAttr != null && !double.IsNaN(maxAttr.Max)) max = max.HasValue ? Math.Min(max.Value, maxAttr.Max) : maxAttr.Max;
            return new NumericBounds(min, max, hasValidRange && min.HasValue && max.HasValue && max.Value > min.Value);
        }

        private static MemberEntry[] GetMembers(Type type)
        {
            if (MemberCache.TryGetValue(type, out MemberEntry[]? cached)) return cached;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            List<MemberEntry> list = new();

            foreach (FieldInfo f in type.GetFields(flags))
                if (!f.IsInitOnly && !f.IsLiteral) TryAddMember(list, f, f.FieldType);
            foreach (PropertyInfo p in type.GetProperties(flags))
                if (p.CanRead && p.CanWrite && p.GetMethod is { IsPublic: true } && p.SetMethod is { IsPublic: true } set && !IsInitOnly(set) && p.GetIndexParameters().Length == 0)
                    TryAddMember(list, p, p.PropertyType);

            list.Sort(static (a, b) => a.DeclaringDepth != b.DeclaringDepth ? a.DeclaringDepth.CompareTo(b.DeclaringDepth) : a.MetadataToken.CompareTo(b.MetadataToken));
            return MemberCache[type] = list.ToArray();
        }

        private static void TryAddMember(List<MemberEntry> list, MemberInfo member, Type valueType)
        {
            DebugFieldAttribute? attr = member.GetCustomAttribute<DebugFieldAttribute>(inherit: true);
            if (attr is { Hidden: true }) return;
            list.Add(new MemberEntry(member, valueType, attr, BuildBounds(member), GetInheritanceDepth(member.DeclaringType)));
        }

        private static bool IsInitOnly(MethodInfo setMethod) => Array.IndexOf(setMethod.ReturnParameter.GetRequiredCustomModifiers(), typeof(IsExternalInit)) >= 0;

        private static int GetInheritanceDepth(Type? type)
        {
            int depth = 0;
            while (type?.BaseType != null) { depth++; type = type.BaseType; }
            return depth;
        }

        private static byte ToByte(float channel) => (byte)Math.Clamp((int)MathF.Round(channel * 255f), 0, 255);

        internal readonly record struct NumericBounds(double? Min, double? Max, bool UseSlider);

        private readonly struct EnumMetadata
        {
            public readonly string[] Names;
            public readonly Array Values;
            public readonly bool IsFlags;
            public readonly string[] FlagNames;
            public readonly ulong[] FlagBits;
            public readonly ulong AllSingleMask;
            public readonly ulong AllValue;

            public EnumMetadata(Type enumType)
            {
                Names = Enum.GetNames(enumType);
                Values = Enum.GetValues(enumType);
                IsFlags = enumType.IsDefined(typeof(FlagsAttribute), false);
                if (!IsFlags) { FlagNames = Array.Empty<string>(); FlagBits = Array.Empty<ulong>(); AllSingleMask = 0; AllValue = 0; return; }

                ulong fullMask = Type.GetTypeCode(Enum.GetUnderlyingType(enumType)) switch
                {
                    TypeCode.Byte or TypeCode.SByte => byte.MaxValue,
                    TypeCode.Int16 or TypeCode.UInt16 => ushort.MaxValue,
                    TypeCode.Int32 or TypeCode.UInt32 => uint.MaxValue,
                    _ => ulong.MaxValue,
                };
                List<string> flagNames = new();
                List<ulong> flagBits = new();
                ulong singleMask = 0;
                bool hasFullMask = false;
                for (int i = 0; i < Values.Length; i++)
                {
                    ulong bit = EnumToUInt64(enumType, Values.GetValue(i)!);
                    if (bit == fullMask) hasFullMask = true;
                    // 仅抽取非 0 单比特独立标志，避免 None / All / 复合别名干扰逐位勾选。
                    if (bit != 0 && (bit & (bit - 1)) == 0)
                    {
                        flagNames.Add(Names[i]);
                        flagBits.Add(bit);
                        singleMask |= bit;
                    }
                }
                FlagNames = flagNames.ToArray();
                FlagBits = flagBits.ToArray();
                AllSingleMask = singleMask;
                AllValue = hasFullMask ? fullMask : singleMask;
            }
        }

        private readonly struct MemberEntry
        {
            private readonly MemberInfo _member;
            public readonly string Name, Label;
            public readonly Type ValueType;
            public readonly DebugFieldAttribute? Attr;
            public readonly NumericBounds Bounds;
            public readonly int DeclaringDepth, MetadataToken;

            public MemberEntry(MemberInfo member, Type valueType, DebugFieldAttribute? attr, in NumericBounds bounds, int depth)
            {
                _member = member; Name = member.Name; Label = string.IsNullOrEmpty(attr?.Label) ? Name : attr.Label;
                ValueType = valueType; Attr = attr; Bounds = bounds; DeclaringDepth = depth; MetadataToken = member.MetadataToken;
            }

            public object? GetValue(object target) => _member is FieldInfo f ? f.GetValue(target) : ((PropertyInfo)_member).GetValue(target);
            public void SetValue(object target, object? value) { if (_member is FieldInfo f) f.SetValue(target, value); else ((PropertyInfo)_member).SetValue(target, value); }
        }
    }
}
#endif
