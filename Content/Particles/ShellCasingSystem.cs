#nullable enable

using System;
using Apotheosis.Runtime.Particles;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Emitters.Modules;
using Apotheosis.Runtime.Particles.Params;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Atlas;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;
using Terraria.GameContent;
using Terraria.ModLoader;

namespace Apotheosis.Content.Particles
{
    /// <summary>弹壳粒子系统：托管共享动态物品图集、受光实例化材质、静态发射器蓝图与无实体耦合的零 GC 抛壳入口。</summary>
    public sealed class ShellCasingSystem : ModSystem
    {
        private const string AtlasKey = "ShellCasingAtlas";
        private const int AtlasSize = 512;
        private const int AtlasPadding = 1;

        /// <summary>动态参数键：受光实例化材质句柄。</summary>
        public static readonly ParticleParamKey<MaterialHandle> ParamMaterial = ParticleParamKey<MaterialHandle>.Define("ShellCasing.Material");

        /// <summary>动态参数键：弹壳面片基准像素宽高。</summary>
        public static readonly ParticleParamKey<Vector2> ParamBaseSize = ParticleParamKey<Vector2>.Define("ShellCasing.BaseSize");

        /// <summary>动态参数键：弹壳在动态图集中的归一化 UV 矩形。</summary>
        public static readonly ParticleParamKey<Vector4> ParamUvRect = ParticleParamKey<Vector4>.Define("ShellCasing.UvRect");

        /// <summary>动态参数键：弹壳初速度偏移（像素/秒）。</summary>
        public static readonly ParticleParamKey<Vector3> ParamVelocity = ParticleParamKey<Vector3>.Define("ShellCasing.Velocity");

        /// <summary>静态烘焙的通用弹壳粒子发射器蓝图（碰撞反弹停稳 + 尾段预乘淡出）。</summary>
        public static readonly ParticleEmitter ShellEmitter = ParticleEmitter.Create("ShellCasing")
            .AddModule(new InitLifeModule(4.5f, 6.0f))
            .AddModule(new SpawnShapeModule(EmitterShape.Point(), speed: new FloatRange(18f, 45f), constantVelocityOffset: ParamVelocity))
            .AddModule(new InitPose2DModule(randomRotation: true, angularVelocity: new FloatRange(-18f, 18f)))
            .AddModule(new InitGravityModule(680f))
            .AddModule(new InitTileCollisionModule(ParticleTileCollisionMode.BounceThenStick, restitution: 0.45f, friction: 0.35f, radius: 2.5f, maxBounces: 4))
            .AddModule(new InitQuadRenderModule(BuiltInRenderTarget.AfterProjectiles, material: ParamMaterial, baseSize: ParamBaseSize, startColor: Vector4.One, uvRect: ParamUvRect))
            .AddModule(new InitColorOverLifeModule(endColor: Vector4.Zero, ease: EaseType.InQuad, startProgress: 0.78f))
            .Bake();

        private static DynamicTextureAtlas? _atlas;
        private static MaterialHandle _material;
        private static AtlasRegion[]? _regions;
        private static bool[]? _failedItems;

        public override void Unload()
        {
            _atlas?.Dispose();
            _atlas = null;
            _material = MaterialHandle.Invalid;
            _regions = null;
            _failedItems = null;
        }

        /// <summary>按弹药物品 ID 查询或懒打包其在共享动态图集中的归一化区域。</summary>
        public static bool TryGetOrPackAmmoRegion(int ammoItemId, out AtlasRegion region)
        {
            if (Main.dedServ || !EnsureResources(out DynamicTextureAtlas atlas, out _))
            {
                region = default;
                return false;
            }

            return TryGetOrPackAmmoRegion(atlas, ammoItemId, out region);
        }

        /// <summary>在指定世界坐标以给定初速度（像素/秒）发射一枚弹壳粒子。</summary>
        public static bool TryEmit(Vector2 position, int ammoItemId, Vector2 velocity, float scale = 0.65f)
        {
            if (Main.dedServ || !ParticleManager.IsAvailable)
                return false;
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(velocity.X) || !float.IsFinite(velocity.Y) || !float.IsFinite(scale) || !(scale > 0f))
                return false;
            if (!EnsureResources(out DynamicTextureAtlas atlas, out MaterialHandle material))
                return false;
            if (!TryGetOrPackAmmoRegion(atlas, ammoItemId, out AtlasRegion region))
                return false;

            Vector2 baseSize = region.Size * scale;
            Vector4 uvRect = region.UvRect;
            var initialVelocity = new Vector3(velocity.X, velocity.Y, 0f);

            // 4 个动态参数总计 54 字节，完全落入 256B 栈上内联缓冲区，零 GC
            ParticleParamSet paramSet = default;
            paramSet.Set(ParamMaterial, in material);
            paramSet.Set(ParamBaseSize, in baseSize);
            paramSet.Set(ParamUvRect, in uvRect);
            paramSet.Set(ParamVelocity, in initialVelocity);

            ParticleManager.EmitGlobal(ShellEmitter, 1, position, in paramSet);
            return true;
        }

        private static bool EnsureResources(out DynamicTextureAtlas atlas, out MaterialHandle material)
        {
            if (_atlas is null || _atlas.IsDisposed)
            {
                if (RenderManager.IsUnloading)
                {
                    atlas = null!;
                    material = MaterialHandle.Invalid;
                    return false;
                }

                _atlas = new DynamicTextureAtlas(AtlasKey, AtlasSize, AtlasSize, padding: AtlasPadding);
                _material = RenderManager.Materials.GetOrCreateLitInstancedMaterial(_atlas, BlendState.AlphaBlend, SamplerState.PointClamp);
            }
            else if (!_material.IsValid)
            {
                _material = RenderManager.Materials.GetOrCreateLitInstancedMaterial(_atlas, BlendState.AlphaBlend, SamplerState.PointClamp);
            }

            atlas = _atlas;
            material = _material;
            return material.IsValid;
        }

        private static bool TryGetOrPackAmmoRegion(DynamicTextureAtlas atlas, int ammoItemId, out AtlasRegion region)
        {
            if (ammoItemId <= 0 || ammoItemId >= TextureAssets.Item.Length)
            {
                region = default;
                return false;
            }

            if (_regions is not null && ammoItemId < _regions.Length && _regions[ammoItemId].IsValid)
            {
                region = _regions[ammoItemId];
                return true;
            }

            if (_failedItems is not null && ammoItemId < _failedItems.Length && _failedItems[ammoItemId])
            {
                region = default;
                return false;
            }

            Main.instance?.LoadItem(ammoItemId);
            Asset<Texture2D>? asset = TextureAssets.Item[ammoItemId];
            // 异步资源尚未加载完成时直接早退但不记失败哨兵，留待下次发射重试
            if (asset is not { IsLoaded: true, Value: { IsDisposed: false } tex })
            {
                region = default;
                return false;
            }

            Rectangle frame = Main.itemAnimations is not null && ammoItemId < Main.itemAnimations.Length && Main.itemAnimations[ammoItemId] is { } anim
                ? anim.GetFrame(tex)
                : tex.Bounds;
            if (frame.Width <= 0 || frame.Height <= 0)
                frame = tex.Bounds;

            EnsureCacheCapacity(ammoItemId);
            if (atlas.TryAdd(tex, frame, out region))
            {
                _regions![ammoItemId] = region;
                return true;
            }

            _failedItems![ammoItemId] = true;
            region = default;
            return false;
        }

        private static void EnsureCacheCapacity(int ammoItemId)
        {
            int required = ammoItemId + 1;
            int targetLen = Math.Max(TextureAssets.Item.Length, required);

            if (_regions is null)
                _regions = new AtlasRegion[targetLen];
            else if (_regions.Length < required)
                Array.Resize(ref _regions, targetLen);

            if (_failedItems is null)
                _failedItems = new bool[targetLen];
            else if (_failedItems.Length < required)
                Array.Resize(ref _failedItems, targetLen);
        }
    }
}
