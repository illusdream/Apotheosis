#nullable enable

using Apotheosis.Runtime.Rendering.Geometry;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.States;
using Apotheosis.Shaders;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;

namespace Apotheosis.Runtime.Rendering.Targets
{
    /// <summary>法阵共享 HDR 复合渲染通道模块，统一编排底图、擦除遮罩、前景合成与主屏/Bloom 回填。</summary>
    public sealed class SigilChannelModule
    {
        private const string BaseTargetName = "Sigil.Base";
        private const string MaskTargetName = "Sigil.Mask";
        private const string ForegroundTargetName = "Sigil.Foreground";
        private const string HdrChannelName = "Sigil.Hdr";
        private const float DefaultBloomThreshold = 0.8f;
        private const float DefaultBloomIntensity = 1.0f;

        // 轻量逻辑阶段目标：IsMainScreen=true 确保 ExecuteBatches 零 SetRenderTarget 切换与零 OnBound，直接绘制至外层已绑定的共享 HDR RT
        private sealed class StageTarget : IRenderTarget
        {
            public string Name { get; }
            public RenderTiming Timing => RenderTiming.Manual;
            public bool IsMainScreen => true;

            public StageTarget(string name) => Name = name;

            public RenderTarget2D? Resolve(GraphicsDevice graphicsDevice) => null;

            public void OnBound(GraphicsDevice graphicsDevice) { }

            public void Dispose() { }
        }

        private bool _initialized;
        private bool _hdrChannelRegistered;
        private RenderTargetHandle _hdrChannelHandle;
        private PooledFrameRenderTarget? _hdrChannel;
        private int _materialEpoch = -1;
        private MaterialHandle _mainBlitMaterial;
        private MaterialHandle _bloomBlitMaterial;

        /// <summary>底图阶段逻辑目标（环与连线）。</summary>
        public RenderTargetHandle Base { get; private set; }

        /// <summary>擦除遮罩阶段逻辑目标。</summary>
        public RenderTargetHandle Mask { get; private set; }

        /// <summary>前景阶段逻辑目标（节点本体）。</summary>
        public RenderTargetHandle Foreground { get; private set; }

        /// <summary>写入选择性 Bloom 通道前的 HDR 亮度阈值。</summary>
        public float BloomThreshold { get; set; } = DefaultBloomThreshold;

        /// <summary>写入选择性 Bloom 通道的溢出光晕强度倍率。</summary>
        public float BloomIntensity { get; set; } = DefaultBloomIntensity;

        internal void Initialize()
        {
            if (Main.dedServ || _initialized)
                return;

            Base = RenderManager.Targets.Register(new StageTarget(BaseTargetName));
            Mask = RenderManager.Targets.Register(new StageTarget(MaskTargetName));
            Foreground = RenderManager.Targets.Register(new StageTarget(ForegroundTargetName));
            _initialized = true;
        }

        internal void ExecuteOffscreen(GraphicsDevice gd)
        {
            if (Main.dedServ || !_initialized || RenderManager.IsUnloading || gd.IsDisposed)
                return;

            // O(1) 判空短路；HasPendingManualCommands 会在主线程按需触发 Manual 合批器提交
            bool hasBase = RenderManager.Commands.HasPendingManualCommands(Base);
            bool hasForeground = RenderManager.Commands.HasPendingManualCommands(Foreground);
            if (!hasBase && !hasForeground)
                return;

            bool hasMask = hasBase && RenderManager.Commands.HasPendingManualCommands(Mask);

            if (!EnsureResourcesReady(gd))
                return;

            PooledFrameRenderTarget? hdrChannel = _hdrChannel;
            RenderTarget2D? rt = hdrChannel?.Resolve(gd);
            if (hdrChannel is null || rt is null || rt.IsDisposed)
                return;

            // 绑定 RTV 前主动清空前 4 个纹理采样槽，杜绝 D3D12/SDL_GPU 下同资源 RTV/SRV 冲突
            for (int i = 0; i < 4; i++)
                gd.Textures[i] = null;

            // RenderStateScope 位于外层，确保先由 Targets.Push 恢复原 RT 再恢复 Viewport/ScissorRectangle；
            // Targets.Push 内部设置与 Main.screenTarget 等尺寸的 RT 视口并失效视图上下文，保证与 PostProcess.BloomMask 100% 逐像素重合
            using (RenderStateScope.Capture(gd))
            using (RenderManager.Targets.Push(gd, rt))
            {
                if (RenderManager.IsUnloading)
                    return;

                hdrChannel.OnBound(gd);
                if (hasBase)
                    RenderManager.FlushTargetSafe(Base);
                if (hasMask)
                    RenderManager.FlushTargetSafe(Mask);
                if (hasForeground)
                    RenderManager.FlushTargetSafe(Foreground);
            }

            MeshHandle unitQuad = RenderManager.Meshes.UnitQuad2D;
            if (!unitQuad.IsValid)
                return;

            if (_mainBlitMaterial.IsValid)
                RenderManager.Commands.Submit(BuiltInRenderTarget.AfterProjectiles, _mainBlitMaterial, unitQuad, subLayer: 0, sortOrder: 0);

            if (RenderManager.PostProcess.Bloom.IsEffective && BloomIntensity > 0f
                && _bloomBlitMaterial.IsValid && RenderManager.Materials.TryGet(_bloomBlitMaterial, out ManagedMaterial? bloomMat))
            {
                bloomMat.SetFloat(PostProcess_CompositeBloomBlitShader.Slot_uBloomThreshold, BloomThreshold);
                bloomMat.SetFloat(PostProcess_CompositeBloomBlitShader.Slot_uBloomIntensity, BloomIntensity);
                RenderManager.Commands.Submit(RenderManager.PostProcess.BloomMask, _bloomBlitMaterial, unitQuad, subLayer: 0, sortOrder: 0);
            }
        }

        internal void Unload()
        {
            if (_mainBlitMaterial.IsValid)
                RenderManager.Materials.ReleaseProtected(_mainBlitMaterial);
            if (_bloomBlitMaterial.IsValid)
                RenderManager.Materials.ReleaseProtected(_bloomBlitMaterial);

            _mainBlitMaterial = MaterialHandle.Invalid;
            _bloomBlitMaterial = MaterialHandle.Invalid;
            _materialEpoch = -1;

            // 底层帧通道与逻辑阶段目标槽位由 RenderManager.Unload 紧随其后的 Targets.Unload 统一回收释放
            _hdrChannel = null;
            _hdrChannelHandle = default;
            _hdrChannelRegistered = false;

            Base = default;
            Mask = default;
            Foreground = default;
            BloomThreshold = DefaultBloomThreshold;
            BloomIntensity = DefaultBloomIntensity;
            _initialized = false;
        }

        private bool EnsureResourcesReady(GraphicsDevice gd)
        {
            bool channelValid = _hdrChannelRegistered && _hdrChannel is not null
                && RenderManager.Targets.TryGetChannel(_hdrChannelHandle, out PooledFrameRenderTarget? currentChannel)
                && ReferenceEquals(currentChannel, _hdrChannel);

            if (!channelValid)
            {
                SurfaceFormat hdrFormat = RenderManager.PostProcess.GetEffectiveHdrFormat(gd);
                RenderTargetDescriptor desc = RenderTargetDescriptor.ScreenRelative(scale: 1f, format: hdrFormat);
                _hdrChannelHandle = RenderManager.Targets.RegisterPooledChannel(HdrChannelName, RenderTiming.Manual, in desc, autoClearColor: Color.Transparent);
                if (!RenderManager.Targets.TryGetChannel(_hdrChannelHandle, out _hdrChannel))
                {
                    _hdrChannelRegistered = false;
                    return false;
                }

                _hdrChannelRegistered = true;
                ReleaseBlitMaterialsIfCurrentEpoch();
            }

            int currentEpoch = RenderManager.Materials.Epoch;
            bool materialsValid = _materialEpoch == currentEpoch
                && _mainBlitMaterial.IsValid && RenderManager.Materials.TryGet(_mainBlitMaterial, out _)
                && _bloomBlitMaterial.IsValid && RenderManager.Materials.TryGet(_bloomBlitMaterial, out _);

            if (!materialsValid)
            {
                ReleaseBlitMaterialsIfCurrentEpoch();

                _mainBlitMaterial = RenderManager.Materials.CreateProtected(
                    Assets.Shaders.PostProcess.CompositeMainBlit,
                    PostProcess_CompositeMainBlitShader.Technique_MainBlitTech,
                    PostProcess_CompositeMainBlitShader.Pass_MainBlitTech_DefaultPass,
                    BlendState.AlphaBlend, DepthStencilState.None, RasterizerState.CullNone, SamplerState.PointClamp);

                if (_mainBlitMaterial.IsValid && RenderManager.Materials.TryGet(_mainBlitMaterial, out ManagedMaterial? mainMat))
                    mainMat.SetTexture(PostProcess_CompositeMainBlitShader.Slot_uSourceTexture, _hdrChannel);

                _bloomBlitMaterial = RenderManager.Materials.CreateProtected(
                    Assets.Shaders.PostProcess.CompositeBloomBlit,
                    PostProcess_CompositeBloomBlitShader.Technique_BloomBlitTech,
                    PostProcess_CompositeBloomBlitShader.Pass_BloomBlitTech_DefaultPass,
                    BlendState.Additive, DepthStencilState.None, RasterizerState.CullNone, SamplerState.PointClamp);

                if (_bloomBlitMaterial.IsValid && RenderManager.Materials.TryGet(_bloomBlitMaterial, out ManagedMaterial? bloomMat))
                    bloomMat.SetTexture(PostProcess_CompositeBloomBlitShader.Slot_uSourceTexture, _hdrChannel);

                _materialEpoch = currentEpoch;
            }

            return _hdrChannel is not null;
        }

        private void ReleaseBlitMaterialsIfCurrentEpoch()
        {
            if (_materialEpoch == RenderManager.Materials.Epoch)
            {
                if (_mainBlitMaterial.IsValid)
                    RenderManager.Materials.ReleaseProtected(_mainBlitMaterial);
                if (_bloomBlitMaterial.IsValid)
                    RenderManager.Materials.ReleaseProtected(_bloomBlitMaterial);
            }

            _mainBlitMaterial = MaterialHandle.Invalid;
            _bloomBlitMaterial = MaterialHandle.Invalid;
            _materialEpoch = -1;
        }
    }
}
