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
        protected SingleSpriteItemActor(Player player, Item item) : base(player, item) { }

        /// <summary>物品自身的骨架姿态实例。</summary>
        public SkeletonPose? ItemPose { get; private set; }

        /// <summary>物品骨架挂点对应的持久化变换节点集合。</summary>
        public SkeletonSocketTransforms? SocketTransforms { get; private set; }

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
                SocketTransforms = new SkeletonSocketTransforms(ItemPose);
                TransformHandle socketHandle = SocketTransforms.GetOrCreate(SpriteSocketIndex);
                // 挂点无效时跳过创建，避免 Invalid 句柄退化为无父节点并在世界原点渲染。
                if (socketHandle.IsValid)
                {
                    RenderTargetHandle target = RenderManager.PlayerLayers.GetTarget(Player, RenderSlot);
                    SpriteHandle = SpriteRenderInstance.Create(target, ResolveSpriteTexture(), transformNodeHandle: socketHandle, size: SpriteSize, useWorldLight: UseWorldLight);
                    if (SpriteHandle.IsValid && RenderManager.Instances.TryGet(SpriteHandle, out SpriteRenderInstance? sprite))
                    {
                        sprite.Pivot = SpritePivot;
                        // 构造阶段尚未进入持有启用态，先隐藏直至 OnEnable 同步挂点后按需显示。
                        sprite.Visible = false;
                    }
                }
            }
        }

        protected override void BindTimelineSlots(TimelineRuntime runtime)
        {
            base.BindTimelineSlots(runtime);

            // 服务端未创建精灵实例时 SpriteHandle 无效，自动跳过绑定。
            if (SpriteHandle.IsValid && RenderManager.Instances.TryGet(SpriteHandle, out SpriteRenderInstance? sprite))
                runtime.TryBindItemSprite(sprite);
        }

        protected internal override void OnEnable()
        {
            base.OnEnable();

            // 提前触发玩家骨架懒初始化并同步挂点，防止切枪首帧在 PostUpdatePlayers 前闪原点或旧位置。
            SyncSkeletonAndSockets();

            if (!Main.dedServ && !RenderManager.IsUnloading && SpriteHandle.IsValid && RenderManager.Instances.TryGet(SpriteHandle, out SpriteRenderInstance? sprite))
            {
                sprite.Target = RenderManager.PlayerLayers.GetTarget(Player, RenderSlot);
                // 按业务基态设置显隐，确保首帧立即 PlayTimeline 时 PropertyTrack 捕获正确初值。
                sprite.Visible = IsSpriteVisible;
            }
        }

        protected internal override void OnDisable()
        {
            // 先停止时间轴并还原属性初值，再强制隐藏，杜绝收枪后残留显示。
            base.OnDisable();

            if (SpriteHandle.IsValid && RenderManager.Instances.TryGet(SpriteHandle, out SpriteRenderInstance? sprite))
                sprite.Visible = false;
        }

        protected internal override void OnDestroy()
        {
            // 先停止时间轴并还原属性初值，再释放精灵与挂点节点，杜绝 RestoreInitial 写回已归池对象。
            base.OnDestroy();

            if (SpriteHandle.IsValid)
            {
                RenderManager.Instances.Release(SpriteHandle);
                SpriteHandle = RenderInstanceHandle.Invalid;
            }

            SocketTransforms?.ReleaseAll(ActorSystem.IsClearingWorld ? TransformCleanupReason.WorldUnload : TransformCleanupReason.Manual);
            SocketTransforms = null;
            ItemPose = null;
        }

        protected internal override void OnHeldPostPlayerAnimation(float deltaTime)
        {
            base.OnHeldPostPlayerAnimation(deltaTime);
            SyncSkeletonAndSockets();
        }

        private void SyncSkeletonAndSockets()
        {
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
            SocketTransforms?.SyncAll();
        }
    }
}
