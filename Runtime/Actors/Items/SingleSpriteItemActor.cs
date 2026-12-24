#nullable enable

using Apotheosis.Runtime.Animation.Hosting;
using Apotheosis.Runtime.Animation.Skeleton;
using Apotheosis.Runtime.Animation.Skeleton.Adapters;
using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Instances;
using Apotheosis.Runtime.Rendering.Players;
using Apotheosis.Runtime.Rendering.Targets;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;

namespace Apotheosis.Runtime.Actors.Items
{
    /// <summary>基于单骨骨架与持久化精灵实例的极简手持物品 Actor 基类。</summary>
    public abstract class SingleSpriteItemActor : TimelineDrivenActor
    {
        protected SingleSpriteItemActor(Player player, Item item, TimelineAsset? defaultUseTimeline = null, bool defaultScaleWithAttackSpeed = true, bool defaultRestoreOnComplete = false)
            : base(player, item, defaultUseTimeline, defaultScaleWithAttackSpeed, defaultRestoreOnComplete)
        {
        }

        /// <summary>物品自身的骨架姿态实例。</summary>
        public SkeletonPose? ItemPose { get; private set; }

        /// <summary>托管精灵渲染实例的代际句柄。</summary>
        public RenderInstanceHandle SpriteHandle { get; private set; }

        /// <summary>解析物品骨架资产，默认使用内置单骨单挂点骨架。</summary>
        protected virtual SkeletonAsset ResolveSkeletonAsset() => Assets.Animation.Items.SingleSpriteItem.Value;

        /// <summary>精灵挂载在物品骨架上的挂点索引。</summary>
        protected virtual int SpriteSocketIndex => 0;

        /// <summary>自动挂接的玩家骨架挂点索引；返回负值时跳过玩家骨骼挂接。</summary>
        protected virtual int AttachPlayerSocketIndex => VanillaPlayerRig.FrontHandSocketIndex;

        /// <summary>精灵提交到的玩家夹层渲染槽位。</summary>
        protected virtual PlayerRenderSlot RenderSlot => PlayerRenderSlot.BehindFrontArm;

        /// <summary>解析客户端绘制使用的精灵贴图，默认返回物品自身原版贴图。</summary>
        protected virtual Texture2D? ResolveSpriteTexture()
        {
            Main.instance.LoadItem(Item.type);
            return TextureAssets.Item[Item.type].Value;
        }

        /// <summary>精灵归一化锚点。</summary>
        protected virtual Vector2 SpritePivot => new(0.5f, 0.5f);

        /// <summary>可选精灵绘制像素尺寸，为 <c>null</c> 时沿用贴图原始尺寸。</summary>
        protected virtual Vector2? SpriteSize => null;

        /// <summary>精灵是否受世界光照着色影响。</summary>
        protected virtual bool UseWorldLight => true;

        /// <summary>当前帧精灵是否可见。</summary>
        protected virtual bool IsSpriteVisible => true;

        /// <summary>解析物品骨架的世界根矩阵。</summary>
        protected virtual Matrix ResolveSkeletonRootMatrix(VanillaPlayerRig? rig)
        {
            int attachSocket = AttachPlayerSocketIndex;
            if (attachSocket >= 0 && rig is not null && (uint)attachSocket < (uint)rig.Pose.Asset.SocketCount)
                return rig.Pose.GetSocketWorldMatrix(attachSocket);

            return Transform?.Node?.WorldMatrix ?? Matrix.CreateTranslation(Player.MountedCenter.X, Player.MountedCenter.Y + Player.gfxOffY, 0f);
        }

        protected internal override void Build()
        {
            base.Build();

            ItemPose = new SkeletonPose(ResolveSkeletonAsset());
            ItemAnimation.AddTarget(ItemPose).BindSkeleton();

            if (!Main.dedServ && !RenderManager.IsUnloading)
            {
                RenderTargetHandle target = RenderManager.PlayerLayers.GetTarget(Player, RenderSlot);
                SpriteHandle = SpriteRenderInstance.Create(target, ResolveSpriteTexture(), size: SpriteSize, useWorldLight: UseWorldLight);
                if (SpriteHandle.IsValid && RenderManager.Instances.TryGet<SpriteRenderInstance>(SpriteHandle, out SpriteRenderInstance? sprite))
                {
                    sprite.Pivot = SpritePivot;
                    // 首帧先隐藏，避免在 OnHeldPostPlayerAnimation 写入真实世界矩阵前于世界原点闪烁。
                    sprite.Visible = false;
                }
            }
        }

        protected internal override void OnEnable()
        {
            base.OnEnable();

            // 提前触发玩家骨架懒初始化，确保切出装备首帧 PostUpdate 即推进玩家骨骼而不错位。
            if (AttachPlayerSocketIndex >= 0)
                Player.GetAnimationPlayer().GetOrCreateRig();

            if (!Main.dedServ && !RenderManager.IsUnloading && SpriteHandle.IsValid && RenderManager.Instances.TryGet<SpriteRenderInstance>(SpriteHandle, out SpriteRenderInstance? sprite))
            {
                sprite.Target = RenderManager.PlayerLayers.GetTarget(Player, RenderSlot);
                sprite.Visible = false;
            }
        }

        protected internal override void OnDisable()
        {
            base.OnDisable();

            if (SpriteHandle.IsValid && RenderManager.Instances.TryGet<SpriteRenderInstance>(SpriteHandle, out SpriteRenderInstance? sprite))
                sprite.Visible = false;
        }

        protected internal override void OnDestroy()
        {
            if (SpriteHandle.IsValid)
            {
                RenderManager.Instances.Release(SpriteHandle);
                SpriteHandle = RenderInstanceHandle.Invalid;
            }

            ItemPose = null;
            base.OnDestroy();
        }

        protected internal override void OnHeldPostPlayerAnimation(float deltaTime)
        {
            base.OnHeldPostPlayerAnimation(deltaTime);
            if (ItemPose is null)
                return;

            PlayerAnimationModPlayer animPlayer = Player.GetAnimationPlayer();
            VanillaPlayerRig? rig;
            if (AttachPlayerSocketIndex >= 0)
                rig = animPlayer.GetOrCreateRig();
            else
                animPlayer.TryGetRig(out rig);

            Matrix rootMatrix = ResolveSkeletonRootMatrix(rig);
            ItemPose.UpdateWorldTransforms(in rootMatrix);

            if (SpriteHandle.IsValid && RenderManager.Instances.TryGet<SpriteRenderInstance>(SpriteHandle, out SpriteRenderInstance? sprite))
            {
                int socketIndex = SpriteSocketIndex;
                if (IsSpriteVisible && (uint)socketIndex < (uint)ItemPose.Asset.SocketCount)
                {
                    // 直接向无父节点的 SpriteRenderInstance 写入挂点分解后的世界变换，保持 FlipX/FlipY 为 false 以免双重镜像。
                    Matrix socketWorld = ItemPose.GetSocketWorldMatrix(socketIndex);
                    sprite.LocalTransform = Transform3D.DecomposeMatrix(in socketWorld);
                    sprite.Visible = true;
                }
                else
                {
                    sprite.Visible = false;
                }
            }
        }
    }
}
