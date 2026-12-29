#nullable enable

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using Apotheosis.Runtime.Foundation.Serialization;
using Terraria.Audio;
using Terraria.ID;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Audio
{
    /// <summary>强类型音效引用，统一表示原版音效（<c>Terraria/Name</c>）与 Mod 音频资源路径。</summary>
    public readonly struct SoundRef : IJsonWritable, IJsonReadable<SoundRef>, IEquatable<SoundRef>
    {
        private const string VanillaPrefix = "Terraria/";

        private static Dictionary<string, SoundStyle>? _fallbackVanillaSounds;
        private static readonly Dictionary<string, SoundStyle> ModSounds = new(StringComparer.Ordinal);

        private readonly string? _value;

        private SoundRef(string value) => _value = value;

        /// <summary>空音效引用。</summary>
        public static SoundRef Empty => default;

        /// <summary>规范化后的引用字符串，空引用返回空串。</summary>
        public string Value => _value ?? string.Empty;

        /// <summary>是否为空引用。</summary>
        public bool IsEmpty => string.IsNullOrEmpty(_value);

        /// <summary>是否为原版音效引用（以 <c>Terraria/</c> 开头）。</summary>
        public bool IsVanilla => _value is not null && _value.StartsWith(VanillaPrefix, StringComparison.OrdinalIgnoreCase);

        /// <summary>是否为 Mod 音频资源引用。</summary>
        public bool IsMod => !IsEmpty && !IsVanilla;

        /// <summary>从原始字符串解析并规范化为音效引用。</summary>
        public static SoundRef Parse(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return Empty;

            return new SoundRef(raw.Trim().Replace('\\', '/'));
        }

        /// <summary>从原版音效名称构造原版音效引用。</summary>
        public static SoundRef FromVanilla(string soundName)
        {
            if (string.IsNullOrWhiteSpace(soundName))
                return Empty;

            string normalized = soundName.Trim().Replace('\\', '/');
            if (normalized.StartsWith(VanillaPrefix, StringComparison.OrdinalIgnoreCase))
                normalized = normalized.Substring(VanillaPrefix.Length);

            if (string.IsNullOrWhiteSpace(normalized))
                return Empty;

            return new SoundRef(VanillaPrefix + normalized);
        }

        /// <summary>从 Mod 音频资源路径构造音效引用。</summary>
        public static SoundRef FromMod(string assetPath) => Parse(assetPath);

        /// <summary>尝试将当前引用解析为 <see cref="SoundStyle"/>。</summary>
        public bool TryResolve(out SoundStyle style)
        {
            if (IsEmpty)
            {
                style = default;
                return false;
            }

            if (IsVanilla)
            {
                string name = _value!.Substring(VanillaPrefix.Length);
                if (string.IsNullOrEmpty(name))
                {
                    style = default;
                    return false;
                }

                if (SoundID.SoundByName is { Count: > 0 } byName)
                    return byName.TryGetValue(name, out style);

                return GetFallbackVanillaSounds().TryGetValue(name, out style);
            }

            string value = _value!;
            int slash = value.IndexOf('/');
            if (slash <= 0 || slash == value.Length - 1)
            {
                style = default;
                return false;
            }

            if (ModSounds.TryGetValue(value, out style))
                return true;

            // 游戏运行时先检查资源存在性，防止缺失音频触发 MissingResourceException 且避免缓存脏键。
            if (ModLoader.Mods is { Length: > 0 } && !ModContent.HasAsset(value))
            {
                style = default;
                return false;
            }

            style = new SoundStyle(value);
            ModSounds[value] = style;
            return true;
        }

        /// <summary>在基础 <see cref="SoundStyle"/> 上应用音量、音高与并发限制等参数覆写。</summary>
        public static SoundStyle ApplyOptions(in SoundStyle baseStyle, float volume, float pitch, float pitchVariance, int maxInstances, SoundLimitBehavior? limitBehavior, bool isLooped = false)
        {
            SoundStyle style = baseStyle;
            style.Volume = MathF.Max(0f, baseStyle.Volume * volume);
            style.Pitch = baseStyle.Pitch + pitch;
            if (pitchVariance > 0f)
                style.PitchVariance = pitchVariance;
            if (maxInstances > 0)
                style.MaxInstances = maxInstances;
            if (limitBehavior.HasValue)
                style.SoundLimitBehavior = limitBehavior.Value;
            if (isLooped)
                style.IsLooped = true;
            return style;
        }

        /// <summary>将当前音效引用写出为单个 JSON 字符串。</summary>
        public void WriteJson(Utf8JsonWriter writer) => writer.WriteStringValue(Value);

        /// <summary>从当前 JSON 字符串标记读取音效引用。</summary>
        public static SoundRef ReadJson(ref Utf8JsonReader reader)
        {
            JsonPrimitives.EnsureStartToken(ref reader);
            if (reader.TokenType != JsonTokenType.String)
                throw new JsonException($"Expected JSON string token for {nameof(SoundRef)}, got {reader.TokenType}.");
            return Parse(reader.GetString());
        }

        /// <inheritdoc/>
        public bool Equals(SoundRef other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

        /// <inheritdoc/>
        public override bool Equals(object? obj) => obj is SoundRef other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

        /// <inheritdoc/>
        public override string ToString() => Value;

        /// <summary>判断两个音效引用是否相等。</summary>
        public static bool operator ==(SoundRef left, SoundRef right) => left.Equals(right);

        /// <summary>判断两个音效引用是否不相等。</summary>
        public static bool operator !=(SoundRef left, SoundRef right) => !left.Equals(right);

        private static Dictionary<string, SoundStyle> GetFallbackVanillaSounds()
        {
            if (_fallbackVanillaSounds is not null)
                return _fallbackVanillaSounds;

            // 离线环境下 SoundID.SoundByName 未填充时，按公开静态 SoundStyle 字段懒初始化一次回退映射。
            FieldInfo[] fields = typeof(SoundID).GetFields(BindingFlags.Public | BindingFlags.Static);
            Dictionary<string, SoundStyle> map = new(StringComparer.Ordinal);
            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo field = fields[i];
                if (field.FieldType == typeof(SoundStyle) && field.GetValue(null) is SoundStyle sound)
                    map[field.Name] = sound;
            }

            _fallbackVanillaSounds = map;
            return map;
        }
    }
}
