#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using Apotheosis.Runtime.Foundation.Collections;
using Apotheosis.Runtime.Rendering.Atlas;
using Apotheosis.Runtime.Rendering.Shaders;
using Apotheosis.Runtime.Rendering.Targets;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria.GameContent;

namespace Apotheosis.Runtime.Rendering.Materials
{
    /// <summary>受管材质实例，封装着色器、GPU 管线状态及槽位化参数表。</summary>
    public sealed class ManagedMaterial
    {
        private static int _nextLockOrder;

        private struct ParamEntry
        {
            public int Slot;
            public ShaderParamKind Kind;
            public int IntValue;
            public Vector4 Numeric;   // 存 Float / Vector2 / Vector3 / Vector4（零装箱）
            public Matrix MatrixValue;
            public object? RefValue;  // 存 Texture / PersistentRenderTarget / PooledFrameRenderTarget / float[] / Vector2[] / Vector3[] / Vector4[] / Matrix[]
        }

        private readonly int _lockOrder = Interlocked.Increment(ref _nextLockOrder);
        private readonly object _paramLock = new();
        private ValueBuffer<ParamEntry> _params = new(initialCapacity: 0, defaultGrowCapacity: 4);

        public MaterialHandle Handle { get; internal set; }
        public ShaderHandle Shader { get; set; }
        public int TechniqueIndex { get; set; }
        public int PassIndex { get; set; }

        public BlendState BlendState { get; set; } = BlendState.AlphaBlend;
        public DepthStencilState DepthStencilState { get; set; } = DepthStencilState.None;
        public RasterizerState RasterizerState { get; set; } = RasterizerState.CullNone;
        public SamplerState Sampler0 { get; set; } = SamplerState.LinearClamp;
        public SamplerState? Sampler1 { get; set; }
        public SamplerState? Sampler2 { get; set; }
        public SamplerState? Sampler3 { get; set; }

        /// <summary>主贴图未绑定时是否自动回退到白色像素 <see cref="TextureAssets.MagicPixel"/>。</summary>
        public bool FallbackToMagicPixel { get; set; }

        /// <summary>回退白色像素写入的槽位索引（默认 0）。</summary>
        public int PrimaryTextureSlot { get; set; }

        internal ManagedMaterial() { }

        internal void Reset(MaterialHandle handle, ShaderHandle shader, int techniqueIndex, int passIndex,
            BlendState? blendState, DepthStencilState? depthStencilState, RasterizerState? rasterizerState, SamplerState? sampler0, bool fallbackToMagicPixel)
        {
            lock (_paramLock)
            {
                Handle = handle;
                Shader = shader;
                TechniqueIndex = techniqueIndex;
                PassIndex = passIndex;
                BlendState = blendState ?? BlendState.AlphaBlend;
                DepthStencilState = depthStencilState ?? DepthStencilState.None;
                RasterizerState = rasterizerState ?? RasterizerState.CullNone;
                Sampler0 = sampler0 ?? SamplerState.LinearClamp;
                Sampler1 = null;
                Sampler2 = null;
                Sampler3 = null;
                FallbackToMagicPixel = fallbackToMagicPixel;
                PrimaryTextureSlot = 0;
                _params.Clear(clearReferences: true);
            }
        }

        internal void ClearForPool()
        {
            lock (_paramLock)
            {
                Handle = MaterialHandle.Invalid;
                Shader = default;
                TechniqueIndex = 0;
                PassIndex = 0;
                BlendState = BlendState.AlphaBlend;
                DepthStencilState = DepthStencilState.None;
                RasterizerState = RasterizerState.CullNone;
                Sampler0 = SamplerState.LinearClamp;
                Sampler1 = null;
                Sampler2 = null;
                Sampler3 = null;
                FallbackToMagicPixel = false;
                PrimaryTextureSlot = 0;
                _params.Clear(clearReferences: true);
            }
        }

        /// <summary>从源材质复制管线状态与参数表（数组与贴图引用参数采用零堆分配浅拷贝语义）。</summary>
        internal void CopyFrom(ManagedMaterial source, MaterialHandle newHandle)
        {
            if (ReferenceEquals(source, this))
            {
                Handle = newHandle;
                return;
            }

            // 按单调实例序号固定加锁顺序，实现零堆分配直拷且彻底杜绝双锁死锁
            object firstLock = source._lockOrder < _lockOrder ? source._paramLock : _paramLock;
            object secondLock = source._lockOrder < _lockOrder ? _paramLock : source._paramLock;

            lock (firstLock)
            lock (secondLock)
            {
                Handle = newHandle;
                Shader = source.Shader;
                TechniqueIndex = source.TechniqueIndex;
                PassIndex = source.PassIndex;
                BlendState = source.BlendState;
                DepthStencilState = source.DepthStencilState;
                RasterizerState = source.RasterizerState;
                Sampler0 = source.Sampler0;
                Sampler1 = source.Sampler1;
                Sampler2 = source.Sampler2;
                Sampler3 = source.Sampler3;
                FallbackToMagicPixel = source.FallbackToMagicPixel;
                PrimaryTextureSlot = source.PrimaryTextureSlot;

                _params.CopyFrom(source._params.AsReadOnlySpan());
            }
        }

        // ==================== 槽位化强类型参数写入（对应生成代码中的 Slot_xxx 常量，线程安全） ====================

        public ManagedMaterial SetBool(int slot, bool value)
        {
            lock (_paramLock)
            {
                ref ParamEntry entry = ref GetOrAddSlotLocked(slot);
                entry.Kind = ShaderParamKind.Bool;
                entry.IntValue = value ? 1 : 0;
                entry.RefValue = null;
            }
            return this;
        }

        public ManagedMaterial SetInt(int slot, int value)
        {
            lock (_paramLock)
            {
                ref ParamEntry entry = ref GetOrAddSlotLocked(slot);
                entry.Kind = ShaderParamKind.Int;
                entry.IntValue = value;
                entry.RefValue = null;
            }
            return this;
        }

        public ManagedMaterial SetFloat(int slot, float value)
        {
            lock (_paramLock)
            {
                ref ParamEntry entry = ref GetOrAddSlotLocked(slot);
                entry.Kind = ShaderParamKind.Float;
                entry.Numeric = new Vector4(value, 0f, 0f, 0f);
                entry.RefValue = null;
            }
            return this;
        }

        public ManagedMaterial SetFloatArray(int slot, float[] values)
        {
            lock (_paramLock)
            {
                ref ParamEntry entry = ref GetOrAddSlotLocked(slot);
                entry.Kind = ShaderParamKind.FloatArray;
                entry.RefValue = values;
            }
            return this;
        }

        public ManagedMaterial SetVector2(int slot, Vector2 value)
        {
            lock (_paramLock)
            {
                ref ParamEntry entry = ref GetOrAddSlotLocked(slot);
                entry.Kind = ShaderParamKind.Vector2;
                entry.Numeric = new Vector4(value.X, value.Y, 0f, 0f);
                entry.RefValue = null;
            }
            return this;
        }

        public ManagedMaterial SetVector2Array(int slot, Vector2[] values)
        {
            lock (_paramLock)
            {
                ref ParamEntry entry = ref GetOrAddSlotLocked(slot);
                entry.Kind = ShaderParamKind.Vector2Array;
                entry.RefValue = values;
            }
            return this;
        }

        public ManagedMaterial SetVector3(int slot, Vector3 value)
        {
            lock (_paramLock)
            {
                ref ParamEntry entry = ref GetOrAddSlotLocked(slot);
                entry.Kind = ShaderParamKind.Vector3;
                entry.Numeric = new Vector4(value.X, value.Y, value.Z, 0f);
                entry.RefValue = null;
            }
            return this;
        }

        public ManagedMaterial SetVector3Array(int slot, Vector3[] values)
        {
            lock (_paramLock)
            {
                ref ParamEntry entry = ref GetOrAddSlotLocked(slot);
                entry.Kind = ShaderParamKind.Vector3Array;
                entry.RefValue = values;
            }
            return this;
        }

        public ManagedMaterial SetVector4(int slot, Vector4 value)
        {
            lock (_paramLock)
            {
                ref ParamEntry entry = ref GetOrAddSlotLocked(slot);
                entry.Kind = ShaderParamKind.Vector4;
                entry.Numeric = value;
                entry.RefValue = null;
            }
            return this;
        }

        public ManagedMaterial SetVector4Array(int slot, Vector4[] values)
        {
            lock (_paramLock)
            {
                ref ParamEntry entry = ref GetOrAddSlotLocked(slot);
                entry.Kind = ShaderParamKind.Vector4Array;
                entry.RefValue = values;
            }
            return this;
        }

        public ManagedMaterial SetColor(int slot, Color value)
            => SetVector4(slot, value.ToVector4());

        public ManagedMaterial SetMatrix(int slot, in Matrix value)
        {
            lock (_paramLock)
            {
                ref ParamEntry entry = ref GetOrAddSlotLocked(slot);
                entry.Kind = ShaderParamKind.Matrix;
                entry.MatrixValue = value;
                entry.RefValue = null;
            }
            return this;
        }

        public ManagedMaterial SetMatrixArray(int slot, Matrix[] values)
        {
            lock (_paramLock)
            {
                ref ParamEntry entry = ref GetOrAddSlotLocked(slot);
                entry.Kind = ShaderParamKind.MatrixArray;
                entry.RefValue = values;
            }
            return this;
        }

        [OverloadResolutionPriority(1)]
        public ManagedMaterial SetTexture(int slot, Texture? texture)
        {
            lock (_paramLock)
            {
                ref ParamEntry entry = ref GetOrAddSlotLocked(slot);
                entry.Kind = ShaderParamKind.Texture;
                entry.RefValue = texture;
            }
            return this;
        }

        /// <summary>绑定跨帧持久渲染目标到指定槽位，绘制时自动解析最新底层纹理。</summary>
        public ManagedMaterial SetTexture(int slot, PersistentRenderTarget? target)
        {
            lock (_paramLock)
            {
                ref ParamEntry entry = ref GetOrAddSlotLocked(slot);
                entry.Kind = ShaderParamKind.Texture;
                entry.RefValue = target;
            }
            return this;
        }

        /// <summary>绑定命名帧通道到指定槽位，绘制时自动解析当帧租借的底层纹理。</summary>
        public ManagedMaterial SetTexture(int slot, PooledFrameRenderTarget? channel)
        {
            lock (_paramLock)
            {
                // Texture / PersistentRenderTarget / PooledFrameRenderTarget 共用 RefValue 单槽，覆写天然互斥清空旧引用
                ref ParamEntry entry = ref GetOrAddSlotLocked(slot);
                entry.Kind = ShaderParamKind.Texture;
                entry.RefValue = channel;
            }
            return this;
        }

        /// <summary>绑定动态纹理图集到指定槽位，绘制时自动跟随图集底层持久 RT 重建。</summary>
        public ManagedMaterial SetTexture(int slot, DynamicTextureAtlas? atlas)
            => SetTexture(slot, atlas?.Target);

        // ==================== 槽位化零装箱参数读取与管理（与 Set* 严格对称，线程安全） ====================

        /// <summary>尝试读取指定槽位的布尔参数。</summary>
        public bool TryGetBool(int slot, out bool value)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index >= 0 && _params[index].Kind == ShaderParamKind.Bool)
                {
                    value = _params[index].IntValue != 0;
                    return true;
                }
            }

            value = false;
            return false;
        }

        /// <summary>尝试读取指定槽位的整数参数。</summary>
        public bool TryGetInt(int slot, out int value)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index >= 0 && _params[index].Kind == ShaderParamKind.Int)
                {
                    value = _params[index].IntValue;
                    return true;
                }
            }

            value = 0;
            return false;
        }

        /// <summary>尝试读取指定槽位的单精度浮点参数。</summary>
        public bool TryGetFloat(int slot, out float value)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index >= 0 && _params[index].Kind == ShaderParamKind.Float)
                {
                    value = _params[index].Numeric.X;
                    return true;
                }
            }

            value = 0f;
            return false;
        }

        /// <summary>尝试读取指定槽位的单精度浮点数组参数。</summary>
        public bool TryGetFloatArray(int slot, [NotNullWhen(true)] out float[]? values)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index >= 0 && _params[index].Kind == ShaderParamKind.FloatArray && _params[index].RefValue is float[] arr)
                {
                    values = arr;
                    return true;
                }
            }

            values = null;
            return false;
        }

        /// <summary>尝试读取指定槽位的二维向量参数。</summary>
        public bool TryGetVector2(int slot, out Vector2 value)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index >= 0 && _params[index].Kind == ShaderParamKind.Vector2)
                {
                    Vector4 numeric = _params[index].Numeric;
                    value = new Vector2(numeric.X, numeric.Y);
                    return true;
                }
            }

            value = default;
            return false;
        }

        /// <summary>尝试读取指定槽位的二维向量数组参数。</summary>
        public bool TryGetVector2Array(int slot, [NotNullWhen(true)] out Vector2[]? values)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index >= 0 && _params[index].Kind == ShaderParamKind.Vector2Array && _params[index].RefValue is Vector2[] arr)
                {
                    values = arr;
                    return true;
                }
            }

            values = null;
            return false;
        }

        /// <summary>尝试读取指定槽位的三维向量参数。</summary>
        public bool TryGetVector3(int slot, out Vector3 value)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index >= 0 && _params[index].Kind == ShaderParamKind.Vector3)
                {
                    Vector4 numeric = _params[index].Numeric;
                    value = new Vector3(numeric.X, numeric.Y, numeric.Z);
                    return true;
                }
            }

            value = default;
            return false;
        }

        /// <summary>尝试读取指定槽位的三维向量数组参数。</summary>
        public bool TryGetVector3Array(int slot, [NotNullWhen(true)] out Vector3[]? values)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index >= 0 && _params[index].Kind == ShaderParamKind.Vector3Array && _params[index].RefValue is Vector3[] arr)
                {
                    values = arr;
                    return true;
                }
            }

            values = null;
            return false;
        }

        /// <summary>尝试读取指定槽位的四维向量参数。</summary>
        public bool TryGetVector4(int slot, out Vector4 value)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index >= 0 && _params[index].Kind == ShaderParamKind.Vector4)
                {
                    value = _params[index].Numeric;
                    return true;
                }
            }

            value = default;
            return false;
        }

        /// <summary>尝试读取指定槽位的四维向量数组参数。</summary>
        public bool TryGetVector4Array(int slot, [NotNullWhen(true)] out Vector4[]? values)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index >= 0 && _params[index].Kind == ShaderParamKind.Vector4Array && _params[index].RefValue is Vector4[] arr)
                {
                    values = arr;
                    return true;
                }
            }

            values = null;
            return false;
        }

        /// <summary>尝试以颜色形式读取指定槽位的四维向量参数。</summary>
        public bool TryGetColor(int slot, out Color value)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index >= 0 && _params[index].Kind == ShaderParamKind.Vector4)
                {
                    value = new Color(_params[index].Numeric);
                    return true;
                }
            }

            value = default;
            return false;
        }

        /// <summary>尝试读取指定槽位的 4x4 矩阵参数。</summary>
        public bool TryGetMatrix(int slot, out Matrix value)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index >= 0 && _params[index].Kind == ShaderParamKind.Matrix)
                {
                    value = _params[index].MatrixValue;
                    return true;
                }
            }

            value = default;
            return false;
        }

        /// <summary>尝试读取指定槽位的 4x4 矩阵数组参数。</summary>
        public bool TryGetMatrixArray(int slot, [NotNullWhen(true)] out Matrix[]? values)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index >= 0 && _params[index].Kind == ShaderParamKind.MatrixArray && _params[index].RefValue is Matrix[] arr)
                {
                    values = arr;
                    return true;
                }
            }

            values = null;
            return false;
        }

        /// <summary>尝试读取指定槽位的贴图参数。</summary>
        public bool TryGetTexture(int slot, out Texture? texture)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index >= 0 && _params[index].Kind == ShaderParamKind.Texture)
                {
                    texture = ResolveTextureRef(_params[index].RefValue);
                    return true;
                }
            }

            texture = null;
            return false;
        }

        /// <summary>查询指定槽位当前存储的参数类型。</summary>
        public bool TryGetParamKind(int slot, out ShaderParamKind kind)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index >= 0)
                {
                    kind = _params[index].Kind;
                    return true;
                }
            }

            kind = ShaderParamKind.None;
            return false;
        }

        /// <summary>移除指定参数槽位；找到并移除时返回 <c>true</c>。</summary>
        /// <remarks>仅移除材质参数记录以停止后续写入，不会重置共享 <see cref="Effect"/> 上一次已写入的值；若需清空贴图，须显式调用 <c>SetTexture(slot, null)</c>。</remarks>
        public bool RemoveParam(int slot)
        {
            lock (_paramLock)
            {
                int index = FindSlotLocked(slot);
                if (index < 0)
                    return false;

                int last = _params.Count - 1;
                if (index != last)
                    _params[index] = _params[last];

                // 收缩长度并清理尾部托管引用，防止 RefValue 滞留
                _params.SetCount(last, clearReferences: true);
                return true;
            }
        }

#if DEBUG
        internal Texture? TryGetDebugPrimaryTexture()
            => TryGetTexture(PrimaryTextureSlot, out Texture? texture) ? texture : null;
#endif

        /// <summary>将材质管线状态与参数应用到 GPU 并激活对应 Pass。</summary>
        internal bool ApplyToGpu(GraphicsDevice gd, in RenderFrameContext context, bool applyPipelineStates, bool applyUniforms, bool hasWorldMatrix, in Matrix worldMatrix)
        {
            if (!RenderManager.Shaders.TryGet(Shader, out ManagedShader? shader) || !shader.EnsureLoaded())
                return false;

            if (applyPipelineStates)
            {
                gd.BlendState = BlendState;
                gd.DepthStencilState = DepthStencilState;
                gd.RasterizerState = RasterizerState;
                gd.SamplerStates[0] = Sampler0;
                // 显式归位 Sampler1..3，防止上一材质的多槽采样器状态串台
                gd.SamplerStates[1] = Sampler1 ?? SamplerState.LinearClamp;
                gd.SamplerStates[2] = Sampler2 ?? SamplerState.LinearClamp;
                gd.SamplerStates[3] = Sampler3 ?? SamplerState.LinearClamp;
            }

            if (applyUniforms)
            {
                bool primaryTextureBound = false;
                lock (_paramLock)
                {
                    ReadOnlySpan<ParamEntry> entries = _params.AsReadOnlySpan();

                    for (int i = 0; i < entries.Length; i++)
                    {
                        ref readonly ParamEntry e = ref entries[i];
                        switch (e.Kind)
                        {
                            case ShaderParamKind.Bool:
                                shader.SetBool(e.Slot, e.IntValue != 0);
                                break;
                            case ShaderParamKind.Int:
                                shader.SetInt(e.Slot, e.IntValue);
                                break;
                            case ShaderParamKind.Float:
                                shader.SetFloat(e.Slot, e.Numeric.X);
                                break;
                            case ShaderParamKind.FloatArray:
                                if (e.RefValue is float[] fa) shader.SetFloatArray(e.Slot, fa);
                                break;
                            case ShaderParamKind.Vector2:
                                shader.SetVector2(e.Slot, new Vector2(e.Numeric.X, e.Numeric.Y));
                                break;
                            case ShaderParamKind.Vector2Array:
                                if (e.RefValue is Vector2[] v2a) shader.SetVector2Array(e.Slot, v2a);
                                break;
                            case ShaderParamKind.Vector3:
                                shader.SetVector3(e.Slot, new Vector3(e.Numeric.X, e.Numeric.Y, e.Numeric.Z));
                                break;
                            case ShaderParamKind.Vector3Array:
                                if (e.RefValue is Vector3[] v3a) shader.SetVector3Array(e.Slot, v3a);
                                break;
                            case ShaderParamKind.Vector4:
                                shader.SetVector4(e.Slot, e.Numeric);
                                break;
                            case ShaderParamKind.Vector4Array:
                                if (e.RefValue is Vector4[] v4a) shader.SetVector4Array(e.Slot, v4a);
                                break;
                            case ShaderParamKind.Matrix:
                                shader.SetMatrix(e.Slot, in e.MatrixValue);
                                break;
                            case ShaderParamKind.MatrixArray:
                                if (e.RefValue is Matrix[] ma) shader.SetMatrixArray(e.Slot, ma);
                                break;
                            case ShaderParamKind.Texture:
                            {
                                Texture? tex = ResolveTextureRef(e.RefValue);
                                if (e.Slot == PrimaryTextureSlot && tex is not null)
                                    primaryTextureBound = true;
                                shader.SetTexture(e.Slot, tex);
                                break;
                            }
                        }
                    }
                }

                if (FallbackToMagicPixel && !primaryTextureBound && shader.ParameterSlotCount > PrimaryTextureSlot)
                {
                    Texture2D? magicPixel = TextureAssets.MagicPixel?.Value;
                    if (magicPixel is not null && !magicPixel.IsDisposed)
                        shader.SetTexture(PrimaryTextureSlot, magicPixel);
                }
            }

            if (hasWorldMatrix)
            {
                Matrix wvp = worldMatrix * context.WorldTransformMatrix;
                shader.SetTransformMatrix(in wvp);
            }

            return shader.TryApply(in context, TechniqueIndex, PassIndex);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Texture? ResolveTextureRef(object? refValue)
        {
            if (refValue is PersistentRenderTarget persistent)
                return !persistent.IsDisposed ? persistent.CurrentTexture : null;
            if (refValue is PooledFrameRenderTarget channel)
                return channel.CurrentTexture;
            return refValue as Texture;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int FindSlotLocked(int slot)
        {
            ReadOnlySpan<ParamEntry> entries = _params.AsReadOnlySpan();
            for (int i = 0; i < entries.Length; i++)
            {
                if (entries[i].Slot == slot)
                    return i;
            }
            return -1;
        }

        private ref ParamEntry GetOrAddSlotLocked(int slot)
        {
            int index = FindSlotLocked(slot);
            if (index >= 0)
                return ref _params[index];

            ref ParamEntry added = ref _params.AddRef();
            added.Slot = slot;
            return ref added;
        }
    }
}
