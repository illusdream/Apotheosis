#nullable enable

using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Animation.Rendering;
using Apotheosis.Runtime.Animation.Skeleton;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Instances;
using Apotheosis.Runtime.Rendering.Players;
using Apotheosis.Runtime.Rendering.Targets;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
#if DEBUG
using Terraria.ModLoader;
#endif

namespace Apotheosis.Runtime.Actors.Items
{
    /// <summary>基于单骨骨架与持久化精灵实例的极简手持物品 Actor 基类。</summary>
    public abstract class SingleSpriteItemActor : TimelineDrivenActor
    {
        // 零分配单令牌精灵挂点覆写：旧窗口晚退出不会冲掉已生效的新精灵挂点。
        private int _spriteSocketOverrideToken;
        private int _nextSpriteSocketToken;
        private RenderInstanceBindingTarget<SpriteRenderInstance>? _spriteBindingTarget;
        private AnimationBinder<RenderInstanceBindingTarget<SpriteRenderInstance>>? _spriteBinder;

        protected SingleSpriteItemActor(Player player, Item item) : base(player, item) { }

        /// <summary>物品自身的骨架姿态实例。</summary>
        public SkeletonPose? ItemPose { get; private set; }

        /// <summary>托管精灵渲染实例的代际句柄。</summary>
        public RenderInstanceHandle SpriteHandle { get; private set; }

        /// <summary>解析物品骨架资产，默认使用内置单骨单挂点骨架。</summary>
        protected virtual SkeletonAsset ResolveSkeletonAsset() => Assets.Animation.Items.SingleSpriteItem.Value;

        /// <summary>精灵默认绑定的物品骨架挂点名称。</summary>
        protected virtual string SpriteSocketName => "Sprite";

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

        /// <inheritdoc/>
        protected override ItemTimelineInput CreateTimelineInput() => new SingleSpriteItemTimelineInput(this);

        /// <inheritdoc/>
        public override TransformNode? ResolveSocketOrRootTransform(string? socketName)
        {
            if (!string.IsNullOrWhiteSpace(socketName) && ItemPose is not null
                && ItemPose.GetOrCreateSocketTransform(socketName).TryGetNode(out TransformNode? socketNode))
                return socketNode;
            return base.ResolveSocketOrRootTransform(socketName);
        }

        /// <summary>临时覆写精灵绑定的物品骨架挂点名，返回用于精准撤销的非零令牌；目标挂点无效时返回 <c>0</c> 且不修改原覆写状态。</summary>
        public int SetSpriteSocketOverride(string socketName)
        {
            if (string.IsNullOrEmpty(socketName) || ItemPose is null || !SpriteHandle.IsValid || !RenderManager.Instances.TryGet(SpriteHandle, out SpriteRenderInstance? sprite))
                return 0;

            TransformHandle socketHandle = ItemPose.GetOrCreateSocketTransform(socketName);
            if (!socketHandle.TryGetNode(out _))
            {
#if DEBUG
                ModContent.GetInstance<global::Apotheosis.Apotheosis>()?.Logger.Warn($"[SingleSpriteItemActor] 物品骨架挂点 \"{socketName}\" 不存在（物品 {GetType().Name}）。");
#endif
                return 0;
            }

            int token = unchecked(++_nextSpriteSocketToken);
            if (token == 0)
                token = ++_nextSpriteSocketToken;

            _spriteSocketOverrideToken = token;
            sprite.TransformNodeHandle = socketHandle;
            return token;
        }

        /// <summary>撤销匹配令牌的精灵挂点覆写并还原默认物品挂点；令牌为 <c>0</c> 或已被新覆写取代时忽略。</summary>
        public void ClearSpriteSocketOverride(int token)
        {
            if (token == 0 || _spriteSocketOverrideToken != token)
                return;

            _spriteSocketOverrideToken = 0;
            RestoreDefaultSpriteSocket();
        }

        protected internal override void Build()
        {
            base.Build();

            ItemPose = new SkeletonPose(ResolveSkeletonAsset());
            ItemAnimation.AddTarget(ItemPose).BindSkeleton();

            if (!Main.dedServ && !RenderManager.IsUnloading)
            {
                TransformHandle socketHandle = ItemPose.GetOrCreateSocketTransform(SpriteSocketName);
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
                        _spriteBindingTarget = new RenderInstanceBindingTarget<SpriteRenderInstance>(SpriteHandle);
                        _spriteBinder = ItemAnimation.AddTarget(_spriteBindingTarget);
                        _spriteBinder.BindAllRenderInstanceProperties();
                    }
                }
            }
        }

        protected internal override void OnEnable()
        {
            base.OnEnable();

            if (ItemPose is not null)
            {
                Matrix rootMatrix = Transform?.Node?.WorldMatrix ?? Matrix.Identity;
                ItemPose.UpdateWorldTransforms(in rootMatrix);
            }

            if (!Main.dedServ && !RenderManager.IsUnloading && SpriteHandle.IsValid && RenderManager.Instances.TryGet(SpriteHandle, out SpriteRenderInstance? sprite))
            {
                sprite.Target = RenderManager.PlayerLayers.GetTarget(Player, RenderSlot);
                // 按业务基态设置显隐并重捕绑定基值，防止构造阶段的 Visible = false 污染动画还原基准。
                sprite.Visible = IsSpriteVisible;
                _spriteBinder?.CaptureBaseValues();
            }
        }

        protected internal override void OnDisable()
        {
            // 先停止时间轴并还原属性初值，清理残留精灵挂点覆写后再强制隐藏，杜绝收枪后残留显示或错挂。
            base.OnDisable();

            if (_spriteSocketOverrideToken != 0)
            {
                _spriteSocketOverrideToken = 0;
                RestoreDefaultSpriteSocket();
            }

            if (SpriteHandle.IsValid && RenderManager.Instances.TryGet(SpriteHandle, out SpriteRenderInstance? sprite))
                sprite.Visible = false;
        }

        protected internal override void OnDestroy()
        {
            // 先停止时间轴并还原属性初值，再失效代理句柄并释放精灵与挂点节点，杜绝写回已归池对象。
            base.OnDestroy();

            _spriteSocketOverrideToken = 0;
            if (_spriteBindingTarget is not null)
            {
                _spriteBindingTarget.Handle = RenderInstanceHandle.Invalid;
                _spriteBindingTarget = null;
            }
            _spriteBinder = null;

            if (SpriteHandle.IsValid)
            {
                RenderManager.Instances.Release(SpriteHandle);
                SpriteHandle = RenderInstanceHandle.Invalid;
            }

            ItemPose?.ReleaseSocketTransforms(ActorSystem.IsClearingWorld ? TransformCleanupReason.WorldUnload : TransformCleanupReason.Manual);
            ItemPose = null;
        }

        protected internal override void OnHeldPostPlayerAnimation(float deltaTime)
        {
            base.OnHeldPostPlayerAnimation(deltaTime);

            if (ItemPose is not null)
            {
                Matrix rootMatrix = Transform?.Node?.WorldMatrix ?? Matrix.Identity;
                ItemPose.UpdateWorldTransforms(in rootMatrix);
            }
        }

        private void RestoreDefaultSpriteSocket()
        {
            if (ItemPose is null || !SpriteHandle.IsValid || !RenderManager.Instances.TryGet(SpriteHandle, out SpriteRenderInstance? sprite))
                return;

            TransformHandle socketHandle = ItemPose.GetOrCreateSocketTransform(SpriteSocketName);
            if (socketHandle.TryGetNode(out _))
                sprite.TransformNodeHandle = socketHandle;
        }
    }
}
