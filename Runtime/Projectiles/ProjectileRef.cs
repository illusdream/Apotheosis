#nullable enable

using System;
using System.Text.Json;
using Apotheosis.Runtime.Foundation.Serialization;
using Terraria.ID;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Projectiles
{
    /// <summary>强类型弹幕引用，统一表示原版弹幕（<c>Terraria/Name</c>）与 Mod 弹幕全名（<c>ModName/ProjName</c>）。</summary>
    public readonly struct ProjectileRef : IJsonWritable, IJsonReadable<ProjectileRef>, IEquatable<ProjectileRef>
    {
        private const string VanillaPrefix = "Terraria/";

        private readonly string? _value;

        private ProjectileRef(string value) => _value = value;

        /// <summary>空弹幕引用。</summary>
        public static ProjectileRef Empty => default;

        /// <summary>规范化后的引用字符串，空引用返回空串。</summary>
        public string Value => _value ?? string.Empty;

        /// <summary>是否为空引用。</summary>
        public bool IsEmpty => string.IsNullOrEmpty(_value);

        /// <summary>是否为原版弹幕引用（以 <c>Terraria/</c> 开头）。</summary>
        public bool IsVanilla => _value is not null && _value.StartsWith(VanillaPrefix, StringComparison.OrdinalIgnoreCase);

        /// <summary>是否为 Mod 弹幕引用。</summary>
        public bool IsMod => !IsEmpty && !IsVanilla;

        /// <summary>从原始字符串解析并规范化为弹幕引用。</summary>
        public static ProjectileRef Parse(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return Empty;

            return new ProjectileRef(raw.Trim().Replace('\\', '/'));
        }

        /// <summary>从原版弹幕名称构造原版弹幕引用。</summary>
        public static ProjectileRef FromVanilla(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return Empty;

            string normalized = name.Trim().Replace('\\', '/');
            if (normalized.StartsWith(VanillaPrefix, StringComparison.OrdinalIgnoreCase))
                normalized = normalized.Substring(VanillaPrefix.Length);

            if (string.IsNullOrWhiteSpace(normalized))
                return Empty;

            return new ProjectileRef(VanillaPrefix + normalized);
        }

        /// <summary>从原版弹幕 ID 构造原版弹幕引用，无效或越界 ID 返回 <see cref="Empty"/>。</summary>
        public static ProjectileRef FromVanilla(int vanillaType)
        {
            if (vanillaType <= ProjectileID.None || vanillaType >= ProjectileID.Count)
                return Empty;

            if (ProjectileID.Search.TryGetName(vanillaType, out string? name) && !string.IsNullOrEmpty(name))
                return new ProjectileRef(VanillaPrefix + name);

            return Empty;
        }

        /// <summary>从 Mod 弹幕全名（<c>ModName/ProjName</c>）构造弹幕引用。</summary>
        public static ProjectileRef FromMod(string fullName) => Parse(fullName);

        /// <summary>从 Mod 名称与弹幕类名构造 Mod 弹幕引用。</summary>
        public static ProjectileRef FromMod(string modName, string name)
        {
            if (string.IsNullOrWhiteSpace(modName) || string.IsNullOrWhiteSpace(name))
                return Empty;

            string cleanMod = modName.Trim().Replace('\\', '/').Trim('/');
            string cleanName = name.Trim().Replace('\\', '/').Trim('/');
            if (cleanMod.Length == 0 || cleanName.Length == 0)
                return Empty;

            return new ProjectileRef(cleanMod + "/" + cleanName);
        }

        /// <summary>尝试将当前引用解析为运行时弹幕类型 ID。</summary>
        public bool TryResolve(out int projectileType)
        {
            if (IsEmpty)
            {
                projectileType = ProjectileID.None;
                return false;
            }

            if (IsVanilla)
            {
                string name = _value!.Substring(VanillaPrefix.Length);
                if (string.IsNullOrEmpty(name))
                {
                    projectileType = ProjectileID.None;
                    return false;
                }

                if (ProjectileID.Search.TryGetId(name, out int id) && id > ProjectileID.None && id < ProjectileID.Count)
                {
                    projectileType = id;
                    return true;
                }

                projectileType = ProjectileID.None;
                return false;
            }

            // 离线未加载 Mod 时安全返回 false，避免访问未初始化的 ModLoader 注册表。
            if (ModLoader.Mods is not { Length: > 0 })
            {
                projectileType = ProjectileID.None;
                return false;
            }

            if (ModContent.TryFind<ModProjectile>(_value!, out ModProjectile? modProj)
                && modProj.Type > ProjectileID.None
                && modProj.Type < ProjectileLoader.ProjectileCount)
            {
                projectileType = modProj.Type;
                return true;
            }

            projectileType = ProjectileID.None;
            return false;
        }

        /// <summary>将当前弹幕引用写出为单个 JSON 字符串。</summary>
        public void WriteJson(Utf8JsonWriter writer) => writer.WriteStringValue(Value);

        /// <summary>从当前 JSON 字符串标记读取弹幕引用。</summary>
        public static ProjectileRef ReadJson(ref Utf8JsonReader reader)
        {
            JsonPrimitives.EnsureStartToken(ref reader);
            if (reader.TokenType != JsonTokenType.String)
                throw new JsonException($"Expected JSON string token for {nameof(ProjectileRef)}, got {reader.TokenType}.");
            return Parse(reader.GetString());
        }

        /// <inheritdoc/>
        public bool Equals(ProjectileRef other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

        /// <inheritdoc/>
        public override bool Equals(object? obj) => obj is ProjectileRef other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

        /// <inheritdoc/>
        public override string ToString() => Value;

        /// <summary>判断两个弹幕引用是否相等。</summary>
        public static bool operator ==(ProjectileRef left, ProjectileRef right) => left.Equals(right);

        /// <summary>判断两个弹幕引用是否不相等。</summary>
        public static bool operator !=(ProjectileRef left, ProjectileRef right) => !left.Equals(right);
    }
}
