using System;
using Num = System.Numerics;

namespace Microsoft.Xna.Framework
{
    /// <summary>零 FNA 依赖下供链接 Runtime 源码使用的二维向量值类型垫片。</summary>
    public struct Vector2(float x, float y) : IEquatable<Vector2>
    {
        public static readonly Vector2 Zero = new(0f, 0f), One = new(1f, 1f), UnitX = new(1f, 0f), UnitY = new(0f, 1f);
        public float X = x, Y = y;

        public readonly float Length() => MathF.Sqrt(X * X + Y * Y);
        public readonly float LengthSquared() => X * X + Y * Y;
        public static float Dot(Vector2 a, Vector2 b) => a.X * b.X + a.Y * b.Y;
        public static Vector2 Lerp(Vector2 a, Vector2 b, float t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        public static Vector2 operator +(Vector2 a, Vector2 b) => new(a.X + b.X, a.Y + b.Y);
        public static Vector2 operator -(Vector2 a, Vector2 b) => new(a.X - b.X, a.Y - b.Y);
        public static Vector2 operator -(Vector2 v) => new(-v.X, -v.Y);
        public static Vector2 operator *(Vector2 a, Vector2 b) => new(a.X * b.X, a.Y * b.Y);
        public static Vector2 operator *(Vector2 v, float s) => new(v.X * s, v.Y * s);
        public static Vector2 operator *(float s, Vector2 v) => new(v.X * s, v.Y * s);
        public static Vector2 operator /(Vector2 v, float s) => new(v.X / s, v.Y / s);
        public static bool operator ==(Vector2 a, Vector2 b) => a.Equals(b);
        public static bool operator !=(Vector2 a, Vector2 b) => !a.Equals(b);
        public readonly bool Equals(Vector2 other) => X.Equals(other.X) && Y.Equals(other.Y);
        public readonly override bool Equals(object? obj) => obj is Vector2 o && Equals(o);
        public readonly override int GetHashCode() => HashCode.Combine(X, Y);
        public readonly override string ToString() => $"({X}, {Y})";
    }

    /// <summary>零 FNA 依赖下供链接 Runtime 源码使用的三维向量值类型垫片。</summary>
    public struct Vector3(float x, float y, float z) : IEquatable<Vector3>
    {
        public static readonly Vector3 Zero = new(0f, 0f, 0f), One = new(1f, 1f, 1f), UnitX = new(1f, 0f, 0f), UnitY = new(0f, 1f, 0f), UnitZ = new(0f, 0f, 1f);
        public float X = x, Y = y, Z = z;

        public Vector3(Vector2 xy, float z) : this(xy.X, xy.Y, z) { }
        public readonly float Length() => MathF.Sqrt(X * X + Y * Y + Z * Z);
        public readonly float LengthSquared() => X * X + Y * Y + Z * Z;
        public static float Distance(Vector3 a, Vector3 b) => (a - b).Length();
        public static float DistanceSquared(Vector3 a, Vector3 b) => (a - b).LengthSquared();
        public static float Dot(Vector3 a, Vector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        public static Vector3 Cross(Vector3 a, Vector3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        public static Vector3 Normalize(Vector3 v) => v / v.Length();
        public static Vector3 Lerp(Vector3 a, Vector3 b, float t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
        public static Vector3 Transform(Vector3 v, Quaternion q) => FromNum(Num.Vector3.Transform(v.ToNum(), q.ToNum()));
        public static Vector3 Transform(Vector3 v, Matrix m) => FromNum(Num.Vector3.Transform(v.ToNum(), m.ToNum()));
        public static Vector3 TransformNormal(Vector3 v, Matrix m) => FromNum(Num.Vector3.TransformNormal(v.ToNum(), m.ToNum()));
        internal readonly Num.Vector3 ToNum() => new(X, Y, Z);
        internal static Vector3 FromNum(Num.Vector3 v) => new(v.X, v.Y, v.Z);
        public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vector3 operator -(Vector3 v) => new(-v.X, -v.Y, -v.Z);
        public static Vector3 operator *(Vector3 a, Vector3 b) => new(a.X * b.X, a.Y * b.Y, a.Z * b.Z);
        public static Vector3 operator *(Vector3 v, float s) => new(v.X * s, v.Y * s, v.Z * s);
        public static Vector3 operator *(float s, Vector3 v) => new(v.X * s, v.Y * s, v.Z * s);
        public static Vector3 operator /(Vector3 a, Vector3 b) => new(a.X / b.X, a.Y / b.Y, a.Z / b.Z);
        public static Vector3 operator /(Vector3 v, float s) => new(v.X / s, v.Y / s, v.Z / s);
        public static bool operator ==(Vector3 a, Vector3 b) => a.Equals(b);
        public static bool operator !=(Vector3 a, Vector3 b) => !a.Equals(b);
        public readonly bool Equals(Vector3 other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
        public readonly override bool Equals(object? obj) => obj is Vector3 o && Equals(o);
        public readonly override int GetHashCode() => HashCode.Combine(X, Y, Z);
        public readonly override string ToString() => $"({X}, {Y}, {Z})";
    }

    /// <summary>零 FNA 依赖下供链接 Runtime 源码使用的四维向量值类型垫片。</summary>
    public struct Vector4(float x, float y, float z, float w) : IEquatable<Vector4>
    {
        public static readonly Vector4 Zero = new(0f, 0f, 0f, 0f);
        public float X = x, Y = y, Z = z, W = w;

        public readonly float LengthSquared() => X * X + Y * Y + Z * Z + W * W;
        public static Vector4 operator +(Vector4 a, Vector4 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z, a.W + b.W);
        public static Vector4 operator -(Vector4 a, Vector4 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z, a.W - b.W);
        public static Vector4 operator *(Vector4 v, float s) => new(v.X * s, v.Y * s, v.Z * s, v.W * s);
        public static Vector4 operator /(Vector4 v, float s) => new(v.X / s, v.Y / s, v.Z / s, v.W / s);
        public readonly bool Equals(Vector4 other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z) && W.Equals(other.W);
        public readonly override bool Equals(object? obj) => obj is Vector4 o && Equals(o);
        public readonly override int GetHashCode() => HashCode.Combine(X, Y, Z, W);
    }

    /// <summary>零 FNA 依赖下供链接 Runtime 源码使用的四元数值类型垫片。</summary>
    public struct Quaternion(float x, float y, float z, float w) : IEquatable<Quaternion>
    {
        public static readonly Quaternion Identity = new(0f, 0f, 0f, 1f);
        public float X = x, Y = y, Z = z, W = w;

        public Quaternion(Vector3 v, float w) : this(v.X, v.Y, v.Z, w) { }
        public readonly float LengthSquared() => X * X + Y * Y + Z * Z + W * W;
        public static float Dot(Quaternion a, Quaternion b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;
        public static Quaternion Normalize(Quaternion q) => FromNum(Num.Quaternion.Normalize(q.ToNum()));
        public static Quaternion Conjugate(Quaternion q) => new(-q.X, -q.Y, -q.Z, q.W);
        public static Quaternion Inverse(Quaternion q) => FromNum(Num.Quaternion.Inverse(q.ToNum()));
        public static Quaternion Slerp(Quaternion a, Quaternion b, float t) => FromNum(Num.Quaternion.Slerp(a.ToNum(), b.ToNum(), t));
        public static Quaternion CreateFromAxisAngle(Vector3 axis, float angle) => FromNum(Num.Quaternion.CreateFromAxisAngle(axis.ToNum(), angle));
        public static Quaternion CreateFromRotationMatrix(Matrix m) => FromNum(Num.Quaternion.CreateFromRotationMatrix(m.ToNum()));
        internal readonly Num.Quaternion ToNum() => new(X, Y, Z, W);
        internal static Quaternion FromNum(Num.Quaternion q) => new(q.X, q.Y, q.Z, q.W);
        public static Quaternion operator +(Quaternion a, Quaternion b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z, a.W + b.W);
        public static Quaternion operator -(Quaternion a, Quaternion b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z, a.W - b.W);
        public static Quaternion operator -(Quaternion q) => new(-q.X, -q.Y, -q.Z, -q.W);
        public static Quaternion operator *(Quaternion a, Quaternion b) => FromNum(a.ToNum() * b.ToNum());
        public static Quaternion operator *(Quaternion q, float s) => new(q.X * s, q.Y * s, q.Z * s, q.W * s);
        public static bool operator ==(Quaternion a, Quaternion b) => a.Equals(b);
        public static bool operator !=(Quaternion a, Quaternion b) => !a.Equals(b);
        public readonly bool Equals(Quaternion other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z) && W.Equals(other.W);
        public readonly override bool Equals(object? obj) => obj is Quaternion o && Equals(o);
        public readonly override int GetHashCode() => HashCode.Combine(X, Y, Z, W);
        public readonly override string ToString() => $"({X}, {Y}, {Z}, {W})";
    }

    /// <summary>零 FNA 依赖下供链接 Runtime 源码使用的 4x4 矩阵值类型垫片。</summary>
    public struct Matrix(float m11, float m12, float m13, float m14, float m21, float m22, float m23, float m24,
        float m31, float m32, float m33, float m34, float m41, float m42, float m43, float m44) : IEquatable<Matrix>
    {
        public static readonly Matrix Identity = FromNum(Num.Matrix4x4.Identity);
        public float M11 = m11, M12 = m12, M13 = m13, M14 = m14, M21 = m21, M22 = m22, M23 = m23, M24 = m24;
        public float M31 = m31, M32 = m32, M33 = m33, M34 = m34, M41 = m41, M42 = m42, M43 = m43, M44 = m44;

        public Vector3 Translation { readonly get => new(M41, M42, M43); set { M41 = value.X; M42 = value.Y; M43 = value.Z; } }
        public readonly float Determinant() => ToNum().GetDeterminant();
        public static Matrix CreateScale(Vector3 s) => FromNum(Num.Matrix4x4.CreateScale(s.ToNum()));
        public static Matrix CreateFromQuaternion(Quaternion q) => FromNum(Num.Matrix4x4.CreateFromQuaternion(q.ToNum()));
        public static Matrix CreateTranslation(Vector3 t) => FromNum(Num.Matrix4x4.CreateTranslation(t.ToNum()));
        public static Matrix Invert(Matrix m) => Num.Matrix4x4.Invert(m.ToNum(), out Num.Matrix4x4 inv) ? FromNum(inv) : new Matrix(float.NaN, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        internal readonly Num.Matrix4x4 ToNum() => new(M11, M12, M13, M14, M21, M22, M23, M24, M31, M32, M33, M34, M41, M42, M43, M44);
        internal static Matrix FromNum(Num.Matrix4x4 m) => new(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);
        public static Matrix operator *(Matrix a, Matrix b) => FromNum(a.ToNum() * b.ToNum());
        public readonly bool Equals(Matrix other) => ToNum().Equals(other.ToNum());
        public readonly override bool Equals(object? obj) => obj is Matrix o && Equals(o);
        public readonly override int GetHashCode() => ToNum().GetHashCode();
    }

    /// <summary>零 FNA 依赖下供链接 Runtime 源码使用的 RGBA 颜色值类型垫片。</summary>
    public struct Color(byte r, byte g, byte b, byte a) : IEquatable<Color>
    {
        public static readonly Color White = new(255, 255, 255, 255), Transparent = new(0, 0, 0, 0);
        public byte R = r, G = g, B = b, A = a;

        public Color(int r, int g, int b, int a) : this((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255), (byte)Math.Clamp(a, 0, 255)) { }
        public static bool operator ==(Color a, Color b) => a.Equals(b);
        public static bool operator !=(Color a, Color b) => !a.Equals(b);
        public readonly bool Equals(Color other) => R == other.R && G == other.G && B == other.B && A == other.A;
        public readonly override bool Equals(object? obj) => obj is Color o && Equals(o);
        public readonly override int GetHashCode() => HashCode.Combine(R, G, B, A);
    }
}

namespace Microsoft.Xna.Framework.Graphics
{
    /// <summary>零 FNA 依赖下供链接 Runtime 源码使用的精灵镜像翻转枚举垫片。</summary>
    [Flags]
    public enum SpriteEffects
    {
        /// <summary>无翻转。</summary>
        None = 0,
        /// <summary>水平翻转。</summary>
        FlipHorizontally = 1,
        /// <summary>垂直翻转。</summary>
        FlipVertically = 2,
    }
}
