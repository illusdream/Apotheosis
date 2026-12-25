using System;
using System.Globalization;
using System.Text;
using Apotheosis.Generator.AssetPathGenerator;

namespace Apotheosis.Generator.TimelineSchemaGenerator;

/// <summary>时间轴 Schema 节点所属多态分类。</summary>
internal enum TimelineNodeKind
{
    /// <summary>瞬时事件节点（继承自 <c>TimelineEvent</c>）。</summary>
    Event = 0,

    /// <summary>持续窗口节点（继承自 <c>TimelineWindow</c>）。</summary>
    Window = 1,
}

/// <summary>时间轴 Schema 默认值 JSON 节点类型。</summary>
internal enum TimelineJsonValueKind
{
    /// <summary>JSON <c>null</c>。</summary>
    Null = 0,

    /// <summary>JSON 布尔值。</summary>
    Bool = 1,

    /// <summary>64 位有符号整数。</summary>
    Int64 = 2,

    /// <summary>单精度浮点数。</summary>
    Single = 3,

    /// <summary>双精度浮点数。</summary>
    Double = 4,

    /// <summary>JSON 字符串。</summary>
    String = 5,

    /// <summary>由单精度数值构成的数组（用于向量与颜色）。</summary>
    NumberArray = 6,
}

/// <summary>面向增量缓存的值相等不可变 JSON 默认值表示。</summary>
internal readonly struct TimelineJsonValue : IEquatable<TimelineJsonValue>
{
    public static readonly TimelineJsonValue Null = new(TimelineJsonValueKind.Null, false, 0L, 0f, 0d, null, EquatableArray<double>.Empty);

    public TimelineJsonValueKind Kind { get; }
    public bool BoolValue { get; }
    public long Int64Value { get; }
    public float SingleValue { get; }
    public double DoubleValue { get; }
    public string? StringValue { get; }
    public EquatableArray<double> Numbers { get; }

    private TimelineJsonValue(TimelineJsonValueKind kind, bool boolValue, long int64Value, float singleValue, double doubleValue, string? stringValue, EquatableArray<double> numbers)
    {
        Kind = kind;
        BoolValue = boolValue;
        Int64Value = int64Value;
        SingleValue = singleValue;
        DoubleValue = doubleValue;
        StringValue = stringValue;
        Numbers = numbers;
    }

    public static TimelineJsonValue FromBool(bool value)
        => new(TimelineJsonValueKind.Bool, value, 0L, 0f, 0d, null, EquatableArray<double>.Empty);

    public static TimelineJsonValue FromInt64(long value)
        => new(TimelineJsonValueKind.Int64, false, value, 0f, 0d, null, EquatableArray<double>.Empty);

    public static TimelineJsonValue FromSingle(float value)
        => new(TimelineJsonValueKind.Single, false, 0L, IsFiniteSingle(value) ? value : 0f, 0d, null, EquatableArray<double>.Empty);

    public static TimelineJsonValue FromDouble(double value)
        => new(TimelineJsonValueKind.Double, false, 0L, 0f, IsFiniteDouble(value) ? value : 0d, null, EquatableArray<double>.Empty);

    public static TimelineJsonValue FromString(string value)
        => new(TimelineJsonValueKind.String, false, 0L, 0f, 0d, value, EquatableArray<double>.Empty);

    public static TimelineJsonValue FromNumbers(EquatableArray<double> numbers)
        => new(TimelineJsonValueKind.NumberArray, false, 0L, 0f, 0d, null, numbers);

    public bool Equals(TimelineJsonValue other)
    {
        if (Kind != other.Kind)
            return false;

        return Kind switch
        {
            TimelineJsonValueKind.Null => true,
            TimelineJsonValueKind.Bool => BoolValue == other.BoolValue,
            TimelineJsonValueKind.Int64 => Int64Value == other.Int64Value,
            TimelineJsonValueKind.Single => BitConverter.ToInt32(BitConverter.GetBytes(SingleValue), 0) == BitConverter.ToInt32(BitConverter.GetBytes(other.SingleValue), 0),
            TimelineJsonValueKind.Double => BitConverter.DoubleToInt64Bits(DoubleValue) == BitConverter.DoubleToInt64Bits(other.DoubleValue),
            TimelineJsonValueKind.String => string.Equals(StringValue, other.StringValue, StringComparison.Ordinal),
            TimelineJsonValueKind.NumberArray => Numbers.Equals(other.Numbers),
            _ => false,
        };
    }

    public override bool Equals(object? obj) => obj is TimelineJsonValue other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            hash = (hash * 31) + (int)Kind;
            switch (Kind)
            {
                case TimelineJsonValueKind.Bool:
                    hash = (hash * 31) + (BoolValue ? 1 : 0);
                    break;
                case TimelineJsonValueKind.Int64:
                    hash = (hash * 31) + Int64Value.GetHashCode();
                    break;
                case TimelineJsonValueKind.Single:
                    hash = (hash * 31) + BitConverter.ToInt32(BitConverter.GetBytes(SingleValue), 0);
                    break;
                case TimelineJsonValueKind.Double:
                    hash = (hash * 31) + BitConverter.DoubleToInt64Bits(DoubleValue).GetHashCode();
                    break;
                case TimelineJsonValueKind.String:
                    hash = (hash * 31) + (StringValue is null ? 0 : StringComparer.Ordinal.GetHashCode(StringValue));
                    break;
                case TimelineJsonValueKind.NumberArray:
                    hash = (hash * 31) + Numbers.GetHashCode();
                    break;
            }
            return hash;
        }
    }

    internal static bool IsFiniteSingle(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    internal static bool IsFiniteDouble(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}

internal record struct TimelineSchemaEnvironment(bool HasTModLoader, bool HasVanillaPlayerRig);

internal record struct TimelineTargetSchemaModel(string Key, string TypeName, string FullTypeName, EquatableArray<string> AssignableFullTypeNames,
    TimelinePropertyTypeModel? InheritedProperties);

internal record struct TimelineFieldSchemaModel(string Name, string ValueType, bool Nullable, bool HasEnumValues, EquatableArray<string> EnumValues,
    bool HasDefault, TimelineJsonValue DefaultValue, string? Summary);

internal record struct TimelineNodeSchemaModel(TimelineNodeKind Kind, string TypeId, string TypeName, string? TargetFullTypeName,
    EquatableArray<string> AllTargetFullTypeNames, EquatableArray<string> CompatibleTargets, string? Summary, EquatableArray<TimelineFieldSchemaModel> Fields);

internal record struct TimelinePropertyMemberModel(string Name, string ValueType, bool CanRead, bool CanWrite);

internal record struct TimelinePropertyTypeModel(string TypeName, string FullTypeName, EquatableArray<TimelinePropertyMemberModel> Properties);

internal record struct TimelineEditorSchemaModel(EquatableArray<TimelineTargetSchemaModel> Targets, EquatableArray<TimelineNodeSchemaModel> Events,
    EquatableArray<TimelineNodeSchemaModel> Windows, EquatableArray<TimelinePropertyTypeModel> Properties);

/// <summary>零外部依赖的时间轴 Schema 缩进 JSON 序列化器与行注释源码发射器。</summary>
internal static class TimelineSchemaEmitter
{
    public const string BeginMarker = "APOTHEOSIS_TIMELINE_SCHEMA_BEGIN";
    public const string EndMarker = "APOTHEOSIS_TIMELINE_SCHEMA_END";

    /// <summary>将编译期 Schema 序列化为纯行注释包裹的 <c>.g.cs</c> 文本。</summary>
    public static string EmitSource(TimelineEditorSchemaModel model)
    {
        string json = SerializeJson(model);
        StringBuilder output = new(json.Length + 256);
        output.Append("// <auto-generated/>\n");
        output.Append("// ").Append(BeginMarker).Append('\n');

        int start = 0;
        while (start <= json.Length)
        {
            int nextNewline = json.IndexOf('\n', start);
            if (nextNewline < 0)
            {
                if (start < json.Length)
                    output.Append("// ").Append(json, start, json.Length - start).Append('\n');
                break;
            }

            int length = nextNewline - start;
            if (length > 0 && json[start + length - 1] == '\r')
                length--;

            output.Append("// ").Append(json, start, length).Append('\n');
            start = nextNewline + 1;
        }

        output.Append("// ").Append(EndMarker).Append('\n');
        return output.ToString();
    }

    /// <summary>将 Schema 模型序列化为整齐缩进的 JSON 文本。</summary>
    public static string SerializeJson(TimelineEditorSchemaModel model)
    {
        JsonWriter w = new();
        w.BeginObject();
        w.WriteProperty("version", 1L);

        w.WritePropertyName("targets");
        w.BeginArray();
        for (int i = 0; i < model.Targets.Length; i++)
        {
            TimelineTargetSchemaModel target = model.Targets[i];
            w.BeginObject();
            w.WriteProperty("key", target.Key);
            w.WriteProperty("typeName", target.TypeName);
            w.WriteProperty("fullTypeName", target.FullTypeName);
            w.EndObject();
        }
        w.EndArray();

        w.WritePropertyName("events");
        WriteNodeArray(w, model.Events);

        w.WritePropertyName("windows");
        WriteNodeArray(w, model.Windows);

        w.WritePropertyName("properties");
        w.BeginArray();
        for (int i = 0; i < model.Properties.Length; i++)
        {
            TimelinePropertyTypeModel host = model.Properties[i];
            w.BeginObject();
            w.WriteProperty("typeName", host.TypeName);
            w.WriteProperty("fullTypeName", host.FullTypeName);
            w.WritePropertyName("properties");
            w.BeginArray();
            for (int j = 0; j < host.Properties.Length; j++)
            {
                TimelinePropertyMemberModel prop = host.Properties[j];
                w.BeginObject();
                w.WriteProperty("name", prop.Name);
                w.WriteProperty("valueType", prop.ValueType);
                w.WriteProperty("canRead", prop.CanRead);
                w.WriteProperty("canWrite", prop.CanWrite);
                w.EndObject();
            }
            w.EndArray();
            w.EndObject();
        }
        w.EndArray();

        w.EndObject();
        return w.ToString();
    }

    private static void WriteNodeArray(JsonWriter w, EquatableArray<TimelineNodeSchemaModel> nodes)
    {
        w.BeginArray();
        for (int i = 0; i < nodes.Length; i++)
        {
            TimelineNodeSchemaModel node = nodes[i];
            w.BeginObject();
            w.WriteProperty("typeId", node.TypeId);
            w.WriteProperty("typeName", node.TypeName);
            w.WriteProperty("targetFullTypeName", node.TargetFullTypeName);

            w.WritePropertyName("compatibleTargets");
            w.WriteStringArrayInline(node.CompatibleTargets);

            w.WriteProperty("summary", node.Summary);

            w.WritePropertyName("fields");
            w.BeginArray();
            for (int j = 0; j < node.Fields.Length; j++)
            {
                TimelineFieldSchemaModel field = node.Fields[j];
                w.BeginObject();
                w.WriteProperty("name", field.Name);
                w.WriteProperty("valueType", field.ValueType);
                w.WriteProperty("nullable", field.Nullable);

                w.WritePropertyName("enumValues");
                if (field.HasEnumValues)
                    w.WriteStringArrayInline(field.EnumValues);
                else
                    w.WriteNullValue();

                w.WriteProperty("hasDefault", field.HasDefault);
                if (field.HasDefault)
                {
                    w.WritePropertyName("defaultValue");
                    w.WriteJsonValue(field.DefaultValue);
                }

                w.WriteProperty("summary", field.Summary);
                w.EndObject();
            }
            w.EndArray();
            w.EndObject();
        }
        w.EndArray();
    }

    private sealed class JsonWriter
    {
        private readonly StringBuilder _sb = new(4096);
        private readonly bool[] _needsCommaStack = new bool[32];
        private readonly bool[] _inArrayStack = new bool[32];
        private int _depth;
        private bool _expectingPropertyValue;

        public void BeginObject()
        {
            PrepareValuePrefix();
            _sb.Append('{');
            PushContainer(isArray: false);
        }

        public void EndObject()
        {
            bool hadContent = PopContainer();
            if (hadContent)
            {
                _sb.Append('\n');
                AppendIndent();
            }
            _sb.Append('}');
        }

        public void BeginArray()
        {
            PrepareValuePrefix();
            _sb.Append('[');
            PushContainer(isArray: true);
        }

        public void EndArray()
        {
            bool hadContent = PopContainer();
            if (hadContent)
            {
                _sb.Append('\n');
                AppendIndent();
            }
            _sb.Append(']');
        }

        public void WritePropertyName(string name)
        {
            if (_depth > 0 && _needsCommaStack[_depth - 1])
                _sb.Append(',');
            if (_depth > 0)
            {
                _needsCommaStack[_depth - 1] = true;
                _sb.Append('\n');
                AppendIndent();
            }
            AppendEscapedString(name);
            _sb.Append(": ");
            _expectingPropertyValue = true;
        }

        public void WriteProperty(string name, string? value)
        {
            WritePropertyName(name);
            if (value is null)
                WriteNullValue();
            else
                WriteStringValue(value);
        }

        public void WriteProperty(string name, bool value)
        {
            WritePropertyName(name);
            WriteBoolValue(value);
        }

        public void WriteProperty(string name, long value)
        {
            WritePropertyName(name);
            WriteInt64Value(value);
        }

        public void WriteNullValue()
        {
            PrepareValuePrefix();
            _sb.Append("null");
        }

        public void WriteBoolValue(bool value)
        {
            PrepareValuePrefix();
            _sb.Append(value ? "true" : "false");
        }

        public void WriteInt64Value(long value)
        {
            PrepareValuePrefix();
            _sb.Append(value.ToString(CultureInfo.InvariantCulture));
        }

        public void WriteStringValue(string value)
        {
            PrepareValuePrefix();
            AppendEscapedString(value);
        }

        public void WriteStringArrayInline(EquatableArray<string> values)
        {
            PrepareValuePrefix();
            _sb.Append('[');
            for (int i = 0; i < values.Length; i++)
            {
                if (i > 0)
                    _sb.Append(", ");
                AppendEscapedString(values[i]);
            }
            _sb.Append(']');
        }

        public void WriteJsonValue(TimelineJsonValue value)
        {
            switch (value.Kind)
            {
                case TimelineJsonValueKind.Null:
                    WriteNullValue();
                    break;
                case TimelineJsonValueKind.Bool:
                    WriteBoolValue(value.BoolValue);
                    break;
                case TimelineJsonValueKind.Int64:
                    WriteInt64Value(value.Int64Value);
                    break;
                case TimelineJsonValueKind.Single:
                    PrepareValuePrefix();
                    AppendSingle(value.SingleValue);
                    break;
                case TimelineJsonValueKind.Double:
                    PrepareValuePrefix();
                    AppendDouble(value.DoubleValue);
                    break;
                case TimelineJsonValueKind.String:
                    if (value.StringValue is null)
                        WriteNullValue();
                    else
                        WriteStringValue(value.StringValue);
                    break;
                case TimelineJsonValueKind.NumberArray:
                    PrepareValuePrefix();
                    _sb.Append('[');
                    for (int i = 0; i < value.Numbers.Length; i++)
                    {
                        if (i > 0)
                            _sb.Append(", ");
                        AppendDouble(value.Numbers[i]);
                    }
                    _sb.Append(']');
                    break;
                default:
                    WriteNullValue();
                    break;
            }
        }

        public override string ToString() => _sb.ToString();

        private void PushContainer(bool isArray)
        {
            _needsCommaStack[_depth] = false;
            _inArrayStack[_depth] = isArray;
            _depth++;
        }

        private bool PopContainer()
        {
            _depth--;
            return _needsCommaStack[_depth];
        }

        private void PrepareValuePrefix()
        {
            if (_expectingPropertyValue)
            {
                _expectingPropertyValue = false;
                return;
            }

            if (_depth > 0 && _inArrayStack[_depth - 1])
            {
                if (_needsCommaStack[_depth - 1])
                    _sb.Append(',');
                _needsCommaStack[_depth - 1] = true;
                _sb.Append('\n');
                AppendIndent();
            }
        }

        private void AppendIndent()
        {
            for (int i = 0; i < _depth; i++)
                _sb.Append("  ");
        }

        private void AppendSingle(float value)
        {
            if (!TimelineJsonValue.IsFiniteSingle(value))
            {
                _sb.Append('0');
                return;
            }

            // 归零 -0f 避免在 JSON 中产生无意义的 "-0"。
            float normalized = value == 0f ? 0f : value;
            _sb.Append(normalized.ToString("R", CultureInfo.InvariantCulture));
        }

        private void AppendDouble(double value)
        {
            if (!TimelineJsonValue.IsFiniteDouble(value))
            {
                _sb.Append('0');
                return;
            }

            double normalized = value == 0d ? 0d : value;
            _sb.Append(normalized.ToString("R", CultureInfo.InvariantCulture));
        }

        private void AppendEscapedString(string value)
        {
            _sb.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '"':
                        _sb.Append("\\\"");
                        break;
                    case '\\':
                        _sb.Append("\\\\");
                        break;
                    case '\b':
                        _sb.Append("\\b");
                        break;
                    case '\f':
                        _sb.Append("\\f");
                        break;
                    case '\n':
                        _sb.Append("\\n");
                        break;
                    case '\r':
                        _sb.Append("\\r");
                        break;
                    case '\t':
                        _sb.Append("\\t");
                        break;
                    default:
                        if (c < 0x20 || c == '\u0085' || c == '\u2028' || c == '\u2029')
                            _sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            _sb.Append(c);
                        break;
                }
            }
            _sb.Append('"');
        }
    }
}
