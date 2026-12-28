#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;

namespace Apotheosis.Runtime.Animation.Skeleton.Adapters
{
    /// <summary>原版人物表现桥接可接管的部位掩码。</summary>
    [Flags]
    public enum VanillaPlayerParts : ushort
    {
        /// <summary>不接管任何部位。</summary>
        None = 0,
        /// <summary>整身旋转（<c>fullRotation</c>/<c>fullRotationOrigin</c>）。</summary>
        Root = 1 << 0,
        /// <summary>整身二维挤压拉伸（在全部绘制层结束后、整身旋转前修改 <c>DrawDataCache</c>）。</summary>
        RootScale = 1 << 1,
        /// <summary>躯干偏移与旋转（<c>bodyPosition</c>/<c>bodyRotation</c>）。</summary>
        Body = 1 << 2,
        /// <summary>头部偏移与旋转（<c>headPosition</c>/<c>headRotation</c>）。</summary>
        Head = 1 << 3,
        /// <summary>前臂复合姿态（<c>SetCompositeArmFront</c>）。</summary>
        FrontArm = 1 << 4,
        /// <summary>后臂复合姿态（<c>SetCompositeArmBack</c>）。</summary>
        BackArm = 1 << 5,
        /// <summary>腿部偏移与旋转（<c>legPosition</c>/<c>legRotation</c>）。</summary>
        Legs = 1 << 6,
        /// <summary>腿部帧索引（<c>legFrame</c>）。</summary>
        LegFrame = 1 << 7,
        /// <summary>躯干帧索引（<c>bodyFrame</c>）。</summary>
        BodyFrame = 1 << 8,
        /// <summary>角色水平朝向（<c>direction</c>）。</summary>
        Direction = 1 << 9,
        /// <summary>前后双臂组合。</summary>
        Arms = FrontArm | BackArm,
        /// <summary>上半身与朝向组合。</summary>
        UpperBody = Head | Arms | Direction,
        /// <summary>全部可接管部位。</summary>
        All = Root | RootScale | Body | Head | FrontArm | BackArm | Legs | LegFrame | BodyFrame | Direction,
    }

    /// <summary>将标准 6 骨原版人物骨架姿态映射并写回原版 <see cref="Player"/>。</summary>
    public sealed class VanillaPlayerRig
    {
        private const float VisualEpsilon = 1e-4f;
        private const float MathEpsilon = 1e-6f;
        private const float InvertedGravityBaseOffsetY = 6f;
        private const int MaxVanillaFrameIndex = 19;
        private const int DefaultFrameHeight = 56;
        private const int CompositeFrameWidth = 40;
        private const int CompositeFrameHeight = 56;
        private const int CompositeFrontArmColumn = 7;
        private const int CompositeBackArmColumn = 8;

        /// <summary>根骨骼名称。</summary>
        public const string BoneRoot = "Root";
        /// <summary>躯干骨骼名称。</summary>
        public const string BoneBody = "Body";
        /// <summary>头部骨骼名称。</summary>
        public const string BoneHead = "Head";
        /// <summary>前臂骨骼名称。</summary>
        public const string BoneFrontArm = "FrontArm";
        /// <summary>后臂骨骼名称。</summary>
        public const string BoneBackArm = "BackArm";
        /// <summary>腿部骨骼名称。</summary>
        public const string BoneLegs = "Legs";

        /// <summary>根骨骼索引。</summary>
        public const int RootIndex = 0;
        /// <summary>躯干骨骼索引。</summary>
        public const int BodyIndex = 1;
        /// <summary>头部骨骼索引。</summary>
        public const int HeadIndex = 2;
        /// <summary>前臂骨骼索引。</summary>
        public const int FrontArmIndex = 3;
        /// <summary>后臂骨骼索引。</summary>
        public const int BackArmIndex = 4;
        /// <summary>腿部骨骼索引。</summary>
        public const int LegsIndex = 5;

        /// <summary>前手挂点名称。</summary>
        public const string SocketFrontHand = "FrontHand";
        /// <summary>后手挂点名称。</summary>
        public const string SocketBackHand = "BackHand";
        /// <summary>头顶挂点名称。</summary>
        public const string SocketHeadTop = "HeadTop";
        /// <summary>背部挂点名称。</summary>
        public const string SocketBack = "Back";

        /// <summary>前手挂点索引。</summary>
        public const int FrontHandSocketIndex = 0;
        /// <summary>后手挂点索引。</summary>
        public const int BackHandSocketIndex = 1;
        /// <summary>头顶挂点索引。</summary>
        public const int HeadTopSocketIndex = 2;
        /// <summary>背部挂点索引。</summary>
        public const int BackSocketIndex = 3;

        /// <summary>前臂伸展档位离散通道名。</summary>
        public const string PropFrontArmStretch = "FrontArmStretch";
        /// <summary>后臂伸展档位离散通道名。</summary>
        public const string PropBackArmStretch = "BackArmStretch";
        /// <summary>腿部帧索引离散通道名。</summary>
        public const string PropLegFrame = "LegFrame";
        /// <summary>躯干帧索引离散通道名。</summary>
        public const string PropBodyFrame = "BodyFrame";
        /// <summary>角色朝向离散通道名。</summary>
        public const string PropDirection = "Direction";

        /// <summary>共享不可变的原版人物 6 骨骨架蓝图。</summary>
        public static SkeletonAsset Asset { get; } = BuildAsset();

        /// <summary>死亡或幽灵态使用的空遮罩（屏蔽全部属性槽）。</summary>
        public static AnimationMask EmptyMask { get; } = new(AnimationMaskMode.Include);

        /// <summary>坐骑、坐姿或睡眠态使用的上半身放行遮罩（无前缀共享实例）。</summary>
        public static AnimationMask MountOrSeatedMask { get; } = CreateMountOrSeatedMask(string.Empty);

        private static readonly Vector3 BodyRestPosition = Asset.GetBone(BodyIndex).RestLocal.Position;
        private static readonly Vector3 HeadRestPosition = Asset.GetBone(HeadIndex).RestLocal.Position;
        private static readonly Vector3 LegsRestPosition = Asset.GetBone(LegsIndex).RestLocal.Position;

        private static readonly ValueBinding<VanillaPlayerRig, Player.CompositeArmStretchAmount> FrontArmStretchBinding =
            ValueBinding.Create<VanillaPlayerRig, Player.CompositeArmStretchAmount>(PropFrontArmStretch, static r => r._frontArmStretch, static (r, v) => r._frontArmStretch = v);
        private static readonly ValueBinding<VanillaPlayerRig, Player.CompositeArmStretchAmount> BackArmStretchBinding =
            ValueBinding.Create<VanillaPlayerRig, Player.CompositeArmStretchAmount>(PropBackArmStretch, static r => r._backArmStretch, static (r, v) => r._backArmStretch = v);
        private static readonly ValueBinding<VanillaPlayerRig, int> LegFrameBinding =
            ValueBinding.Create<VanillaPlayerRig, int>(PropLegFrame, static r => r._legFrame, static (r, v) => r._legFrame = v);
        private static readonly ValueBinding<VanillaPlayerRig, int> BodyFrameBinding =
            ValueBinding.Create<VanillaPlayerRig, int>(PropBodyFrame, static r => r._bodyFrame, static (r, v) => r._bodyFrame = v);
        private static readonly ValueBinding<VanillaPlayerRig, int> DirectionBinding =
            ValueBinding.Create<VanillaPlayerRig, int>(PropDirection, static r => r._direction, static (r, v) => r._direction = v);
        private static readonly IPropertyBinding[] AllDiscreteBindings =
        [
            FrontArmStretchBinding,
            BackArmStretchBinding,
            LegFrameBinding,
            BodyFrameBinding,
            DirectionBinding,
        ];

        private Player.CompositeArmStretchAmount _frontArmStretch = Player.CompositeArmStretchAmount.Full;
        private Player.CompositeArmStretchAmount _backArmStretch = Player.CompositeArmStretchAmount.Full;
        private int _legFrame;
        private int _bodyFrame;
        private int _direction = 1;

        private AnimationMask _mountMask = MountOrSeatedMask;

        // 预缓存带前缀槽名，热路径查询与写回零字符串拼接、零堆分配。
        private string _slotRootRotation = "Root.Rotation";
        private string _slotRootScale = "Root.Scale";
        private string _slotBodyPosition = "Body.Position";
        private string _slotBodyRotation = "Body.Rotation";
        private string _slotHeadPosition = "Head.Position";
        private string _slotHeadRotation = "Head.Rotation";
        private string _slotFrontArmRotation = "FrontArm.Rotation";
        private string _slotFrontArmScale = "FrontArm.Scale";
        private string _slotBackArmRotation = "BackArm.Rotation";
        private string _slotBackArmScale = "BackArm.Scale";
        private string _slotLegsPosition = "Legs.Position";
        private string _slotLegsRotation = "Legs.Rotation";
        private string _slotFrontArmStretch = PropFrontArmStretch;
        private string _slotBackArmStretch = PropBackArmStretch;
        private string _slotLegFrame = PropLegFrame;
        private string _slotBodyFrame = PropBodyFrame;
        private string _slotDirection = PropDirection;

        // 缓存本帧已应用的原版值，在 ModifyDrawInfo 中防止 BoringSetup/PlayerFrame 覆盖。
        private float _appliedFullRotation;
        private Vector2 _appliedFullRotationOrigin;
        private Vector2 _appliedBodyPosition;
        private float _appliedBodyRotation;
        private Vector2 _appliedHeadPosition;
        private float _appliedHeadRotation;
        private Vector2 _appliedLegPosition;
        private float _appliedLegRotation;
        private float _appliedFrontArmRotation;
        private Player.CompositeArmStretchAmount _appliedFrontArmStretch = Player.CompositeArmStretchAmount.Full;
        private float _appliedBackArmRotation;
        private Player.CompositeArmStretchAmount _appliedBackArmStretch = Player.CompositeArmStretchAmount.Full;
        private int _appliedLegFrameIndex;
        private int _appliedBodyFrameIndex;
        private bool _hasSyncedFromPlayer;

        /// <summary>当前人物的骨架姿态实例。</summary>
        public SkeletonPose Pose { get; }

        /// <summary>绑定到动画运行时时使用的属性路径前缀。</summary>
        public string PropertyPrefix { get; private set; } = string.Empty;

        /// <summary>可选外部环境遮罩覆盖；非空时优先于内置坐骑/坐姿遮罩，死亡与幽灵态仍优先屏蔽。</summary>
        public AnimationMask? CustomEnvironmentMask { get; set; }

        /// <summary>整身挤压拉伸的归一化锚点，默认脚底中心 <c>(0.5, 1)</c>。</summary>
        public Vector2 ScalePivot { get; set; } = new(0.5f, 1f);

        /// <summary>本帧生效的整身二维缩放；无拉伸驱动时为 <see cref="Vector2.One"/>。</summary>
        public Vector2 ActiveRootScale { get; private set; } = Vector2.One;

        /// <summary>最近一帧实际接管的原版部位。</summary>
        public VanillaPlayerParts ActiveParts { get; private set; }

        /// <summary>创建原版人物骨架表现桥接实例。</summary>
        public VanillaPlayerRig()
        {
            Pose = new SkeletonPose(Asset);
        }

        /// <summary>确保原版人物骨架用到的值编解码器与离散通道绑定已注册。</summary>
        public static void EnsureCodecsRegistered()
        {
            ValueCodecRegistry.RegisterEnum<Player.CompositeArmStretchAmount>("CompositeArmStretchAmount");
            PropertyBindingRegistry.RegisterType(typeof(VanillaPlayerRig), AllDiscreteBindings);
        }

        /// <summary>将骨架通道与离散控制通道绑定到指定动画运行时。</summary>
        public void BindTo(AnimationRuntime runtime, string? propertyPrefix = null)
        {
            ArgumentNullException.ThrowIfNull(runtime);

            string normalized = AnimationBinder<SkeletonPose>.NormalizePropertyPrefix(propertyPrefix);
            PropertyPrefix = normalized;
            CacheSlotIds(normalized);

            runtime.AddTarget(Pose, normalized).BindSkeleton(BoneBindingChannels.All);

            AnimationBinder<VanillaPlayerRig> discreteBinder = runtime.AddTarget(this, normalized);
            discreteBinder.Bind(FrontArmStretchBinding);
            discreteBinder.Bind(BackArmStretchBinding);
            discreteBinder.Bind(LegFrameBinding);
            discreteBinder.Bind(BodyFrameBinding);
            discreteBinder.Bind(DirectionBinding);
        }

        /// <summary>根据玩家当前环境状态解析应施加的全局属性遮罩。</summary>
        public AnimationMask? ResolveEnvironmentMask(Player player)
        {
            ArgumentNullException.ThrowIfNull(player);

            if (player.dead || player.ghost)
                return EmptyMask;
            if (CustomEnvironmentMask is not null)
                return CustomEnvironmentMask;
            if ((player.mount is not null && player.mount.Active) || player.sitting.isSitting || player.sleeping.isSleeping)
                return _mountMask;
            return null;
        }

        /// <summary>将玩家根空间坐标、朝向与重力翻转同步到骨架根变换。</summary>
        public void SyncFromPlayer(Player player)
        {
            ArgumentNullException.ThrowIfNull(player);

            // 使用 MountedCenter 对齐原版骑乘高度偏移，确保所有玩家骨架挂点不因坐骑产生垂直错位。
            Vector2 center = player.MountedCenter;
            Pose.RootTransform = new Transform3D(
                new Vector3(center.X, center.Y + player.gfxOffY, 0f),
                Quaternion.Identity,
                new Vector3(player.direction < 0 ? -1f : 1f, player.gravDir < 0f ? -1f : 1f, 1f));
            _hasSyncedFromPlayer = true;
        }

        /// <summary>将玩家环境状态与根空间同步到混合器全局遮罩和骨架根变换。</summary>
        public void SyncFromPlayer(Player player, AnimationMixer mixer)
        {
            ArgumentNullException.ThrowIfNull(player);
            ArgumentNullException.ThrowIfNull(mixer);

            mixer.GlobalMask = ResolveEnvironmentMask(player);
            SyncFromPlayer(player);
        }

        /// <summary>仅在骨架尚未同步过玩家根空间时补做一次同步并刷新世界矩阵，防首帧原点闪现且不覆盖运行中的动画姿态。</summary>
        public void EnsureSyncedFromPlayer(Player player)
        {
            if (_hasSyncedFromPlayer)
                return;

            SyncFromPlayer(player);
            Pose.UpdateWorldTransforms();
            SyncHandSocketTransforms(player);
        }

        /// <summary>标记玩家根空间同步状态失效，迫使下次 <see cref="EnsureSyncedFromPlayer"/> 重新对齐玩家坐标。</summary>
        public void InvalidateSyncState() => _hasSyncedFromPlayer = false;

        /// <summary>按本帧驱动状态将骨架姿态与离散通道写回原版玩家字段，并清理退出部位的残留。</summary>
        public void ApplyToPlayer(Player player, AnimationMixer mixer)
        {
            ArgumentNullException.ThrowIfNull(player);
            ArgumentNullException.ThrowIfNull(mixer);

            VanillaPlayerParts nextActive = VanillaPlayerParts.None;

            // Step 1：朝向先行，翻面时当帧同步根翻转并重算世界矩阵以保证手臂方向一致。
            if (mixer.IsSlotDriven(_slotDirection))
            {
                int drivenDir = _direction < 0 ? -1 : 1;
                player.direction = drivenDir;
                nextActive |= VanillaPlayerParts.Direction;

                bool flippedX = drivenDir < 0;
                if (Pose.RootTransform.IsFlippedX != flippedX)
                {
                    Transform3D root = Pose.RootTransform;
                    root.SetFlipX(flippedX);
                    Pose.RootTransform = root;
                    Pose.UpdateWorldTransforms();
                }
            }

            float dir = player.direction < 0 ? -1f : 1f;
            float grav = player.gravDir < 0f ? -1f : 1f;
            float dirGrav = dir * grav;
            float baseOffsetY = GetGravityBaseOffsetY(player);

            // Step 2：仅写回实际受驱动的部位，避免干扰原版移动、持握与坐骑逻辑。
            bool frontStretchDriven = mixer.IsSlotDriven(_slotFrontArmStretch);
            if (mixer.IsSlotDriven(_slotFrontArmRotation) || mixer.IsSlotDriven(_slotFrontArmScale) || frontStretchDriven)
            {
                float rot = ComputeCompositeArmRotation(FrontArmIndex, dir);
                Player.CompositeArmStretchAmount stretch = frontStretchDriven ? _frontArmStretch : MapArmStretch(Pose.GetLocalRef(FrontArmIndex).Scale.X);
                player.SetCompositeArmFront(true, stretch, rot);
                _appliedFrontArmRotation = rot;
                _appliedFrontArmStretch = stretch;
                nextActive |= VanillaPlayerParts.FrontArm;
            }

            bool backStretchDriven = mixer.IsSlotDriven(_slotBackArmStretch);
            if (mixer.IsSlotDriven(_slotBackArmRotation) || mixer.IsSlotDriven(_slotBackArmScale) || backStretchDriven)
            {
                float rot = ComputeCompositeArmRotation(BackArmIndex, dir);
                Player.CompositeArmStretchAmount stretch = backStretchDriven ? _backArmStretch : MapArmStretch(Pose.GetLocalRef(BackArmIndex).Scale.X);
                player.SetCompositeArmBack(true, stretch, rot);
                _appliedBackArmRotation = rot;
                _appliedBackArmStretch = stretch;
                nextActive |= VanillaPlayerParts.BackArm;
            }

            if (mixer.IsSlotDriven(_slotRootRotation))
            {
                float rotZ = SanitizeFinite(Pose.GetLocalRef(RootIndex).RotationZ, 0f);
                float fullRot = rotZ * dirGrav;
                Vector2 origin = player.Size * 0.5f;
                player.fullRotation = fullRot;
                player.fullRotationOrigin = origin;
                _appliedFullRotation = fullRot;
                _appliedFullRotationOrigin = origin;
                nextActive |= VanillaPlayerParts.Root;
            }

            if (mixer.IsSlotDriven(_slotRootScale))
            {
                Vector3 scale = Pose.GetLocalRef(RootIndex).Scale;
                float sx = float.IsFinite(scale.X) ? MathF.Abs(scale.X) : 1f;
                float sy = float.IsFinite(scale.Y) ? MathF.Abs(scale.Y) : 1f;
                if (MathF.Abs(sx - 1f) > VisualEpsilon || MathF.Abs(sy - 1f) > VisualEpsilon)
                {
                    ActiveRootScale = new Vector2(sx, sy);
                    nextActive |= VanillaPlayerParts.RootScale;
                }
                else
                {
                    ActiveRootScale = Vector2.One;
                }
            }
            else
            {
                ActiveRootScale = Vector2.One;
            }

            bool bodyPosDriven = mixer.IsSlotDriven(_slotBodyPosition);
            bool bodyRotDriven = mixer.IsSlotDriven(_slotBodyRotation);
            if (bodyPosDriven || bodyRotDriven)
            {
                ref Transform3D local = ref Pose.GetLocalRef(BodyIndex);
                Vector2 pos = bodyPosDriven ? ToPlayerOffset(local.Position - BodyRestPosition, dir, grav) : Vector2.Zero;
                float rot = bodyRotDriven ? SanitizeFinite(local.RotationZ, 0f) * dirGrav : 0f;
                // 缓存纯动画位移，写回玩家时保留 BoringSetup_2 的倒重力 +6f 基准。
                player.bodyPosition = new Vector2(pos.X, pos.Y + baseOffsetY);
                player.bodyRotation = rot;
                _appliedBodyPosition = pos;
                _appliedBodyRotation = rot;
                nextActive |= VanillaPlayerParts.Body;
            }

            bool headPosDriven = mixer.IsSlotDriven(_slotHeadPosition);
            bool headRotDriven = mixer.IsSlotDriven(_slotHeadRotation);
            if (headPosDriven || headRotDriven)
            {
                ref Transform3D local = ref Pose.GetLocalRef(HeadIndex);
                Vector2 pos = headPosDriven ? ToPlayerOffset(local.Position - HeadRestPosition, dir, grav) : Vector2.Zero;
                float rot = headRotDriven ? SanitizeFinite(local.RotationZ, 0f) * dirGrav : 0f;
                player.headPosition = new Vector2(pos.X, pos.Y + baseOffsetY);
                player.headRotation = rot;
                _appliedHeadPosition = pos;
                _appliedHeadRotation = rot;
                nextActive |= VanillaPlayerParts.Head;
            }

            bool legsPosDriven = mixer.IsSlotDriven(_slotLegsPosition);
            bool legsRotDriven = mixer.IsSlotDriven(_slotLegsRotation);
            if (legsPosDriven || legsRotDriven)
            {
                ref Transform3D local = ref Pose.GetLocalRef(LegsIndex);
                Vector2 pos = legsPosDriven ? ToPlayerOffset(local.Position - LegsRestPosition, dir, grav) : Vector2.Zero;
                float rot = legsRotDriven ? SanitizeFinite(local.RotationZ, 0f) * dirGrav : 0f;
                player.legPosition = new Vector2(pos.X, pos.Y + baseOffsetY);
                player.legRotation = rot;
                _appliedLegPosition = pos;
                _appliedLegRotation = rot;
                nextActive |= VanillaPlayerParts.Legs;
            }

            if (mixer.IsSlotDriven(_slotLegFrame))
            {
                int frameIndex = Math.Clamp(_legFrame, 0, MaxVanillaFrameIndex);
                ApplyFrameIndex(ref player.legFrame, frameIndex);
                _appliedLegFrameIndex = frameIndex;
                nextActive |= VanillaPlayerParts.LegFrame;
            }

            if (mixer.IsSlotDriven(_slotBodyFrame))
            {
                int frameIndex = Math.Clamp(_bodyFrame, 0, MaxVanillaFrameIndex);
                ApplyFrameIndex(ref player.bodyFrame, frameIndex);
                _appliedBodyFrameIndex = frameIndex;
                nextActive |= VanillaPlayerParts.BodyFrame;
            }

            // Step 3：对退出接管的部位立即清零，杜绝旧帧姿态残留。
            VanillaPlayerParts released = ActiveParts & ~nextActive;
            if (released != VanillaPlayerParts.None)
                ClearPlayerParts(player, released);

            ActiveParts = nextActive;
        }

        /// <summary>在绘制准备阶段重申活跃部位覆盖，防止原版帧逻辑冲掉动画值。</summary>
        public void ApplyDrawOverrides(ref PlayerDrawSet drawInfo)
        {
            if (ActiveParts == VanillaPlayerParts.None || drawInfo.drawPlayer is null || drawInfo.headOnlyRender || drawInfo.shadow != 0f)
                return;

            Player player = drawInfo.drawPlayer;
            // 原版 BoringSetup_2 在 gravDir == -1 && !dead 时将三部位 Y 基准设为 +6f，此处保留该基准避免局部驱动错位。
            float baseOffsetY = GetGravityBaseOffsetY(player);
            if ((ActiveParts & VanillaPlayerParts.Root) != 0)
            {
                player.fullRotation = _appliedFullRotation;
                player.fullRotationOrigin = _appliedFullRotationOrigin;
                drawInfo.rotation = _appliedFullRotation;
                drawInfo.rotationOrigin = _appliedFullRotationOrigin;
            }

            if ((ActiveParts & VanillaPlayerParts.Body) != 0)
            {
                player.bodyPosition = new Vector2(_appliedBodyPosition.X, _appliedBodyPosition.Y + baseOffsetY);
                player.bodyRotation = _appliedBodyRotation;
            }

            if ((ActiveParts & VanillaPlayerParts.Head) != 0)
            {
                player.headPosition = new Vector2(_appliedHeadPosition.X, _appliedHeadPosition.Y + baseOffsetY);
                player.headRotation = _appliedHeadRotation;
            }

            if ((ActiveParts & VanillaPlayerParts.Legs) != 0)
            {
                player.legPosition = new Vector2(_appliedLegPosition.X, _appliedLegPosition.Y + baseOffsetY);
                player.legRotation = _appliedLegRotation;
            }

            if ((ActiveParts & VanillaPlayerParts.LegFrame) != 0)
                ApplyFrameIndex(ref player.legFrame, _appliedLegFrameIndex);

            if ((ActiveParts & VanillaPlayerParts.BodyFrame) != 0)
                ApplyFrameIndex(ref player.bodyFrame, _appliedBodyFrameIndex);

            if ((ActiveParts & VanillaPlayerParts.FrontArm) != 0)
            {
                player.SetCompositeArmFront(true, _appliedFrontArmStretch, _appliedFrontArmRotation);
                drawInfo.compositeFrontArmRotation = player.compositeFrontArm.rotation;
                if (drawInfo.usesCompositeTorso)
                    drawInfo.compFrontArmFrame = CreateCompositeArmFrame(CompositeFrontArmColumn, _appliedFrontArmStretch);
            }

            if ((ActiveParts & VanillaPlayerParts.BackArm) != 0)
            {
                player.SetCompositeArmBack(true, _appliedBackArmStretch, _appliedBackArmRotation);
                drawInfo.compositeBackArmRotation = player.compositeBackArm.rotation;
                if (drawInfo.usesCompositeTorso)
                    drawInfo.compBackArmFrame = CreateCompositeArmFrame(CompositeBackArmColumn, _appliedBackArmStretch);
            }
        }

        /// <summary>在全部绘制层结束后、整身旋转前对全部缓存图元执行整身二维挤压拉伸。</summary>
        public void ApplyDrawScale(ref PlayerDrawSet drawInfo)
        {
            if (drawInfo.drawPlayer is null || drawInfo.DrawDataCache is null || drawInfo.headOnlyRender || drawInfo.shadow != 0f)
                return;

            if (!TryGetActiveRootScale(out float sx, out float sy))
                return;

            // 与 PlayerDrawLayers.DrawPlayer_ScaleDrawData 保持一致：以 drawInfo.Position 为玩家包围盒视觉左上角。
            Vector2 normalizedPivot = ResolveNormalizedScalePivot(drawInfo.drawPlayer);
            Vector2 size = drawInfo.drawPlayer.Size;
            Vector2 screenPivot = drawInfo.Position + new Vector2(size.X * normalizedPivot.X, size.Y * normalizedPivot.Y) - Main.screenPosition;

            bool uniform = MathF.Abs(sx - sy) <= VisualEpsilon;
            float areaScale = sx * sy;

            List<DrawData> cache = drawInfo.DrawDataCache;
            int count = cache.Count;
            for (int i = 0; i < count; i++)
            {
                DrawData data = cache[i];
                Vector2 offset = data.position - screenPivot;
                data.position = screenPivot + new Vector2(offset.X * sx, offset.Y * sy);
                ApplyAxisScaleToRotationAndScale(ref data.rotation, ref data.scale, sx, sy, uniform, areaScale);
                cache[i] = data;
            }
        }

        /// <summary>清空本桥接曾修改的原版字段并恢复骨架静止姿态。</summary>
        public void ResetOverrides(Player? player)
        {
            if (player is not null && ActiveParts != VanillaPlayerParts.None)
                ClearPlayerParts(player, ActiveParts);

            ActiveParts = VanillaPlayerParts.None;
            ActiveRootScale = Vector2.One;
            _frontArmStretch = Player.CompositeArmStretchAmount.Full;
            _backArmStretch = Player.CompositeArmStretchAmount.Full;
            _legFrame = 0;
            _bodyFrame = 0;
            _direction = 1;
            _hasSyncedFromPlayer = false;
            Pose.ResetToRestPose();
            Pose.UpdateWorldTransforms();
        }

        /// <summary>获取前手挂点世界坐标；复合前臂未启用时按原版 <c>Full</c>/<c>0f</c> 自然垂手近似，已计入行走步频、倒转、整身缩放与整身旋转。</summary>
        public Vector2 GetFrontHandWorld(Player player)
        {
            ArgumentNullException.ThrowIfNull(player);
            return ResolveHandWorld(player, player.compositeFrontArm, isFront: true);
        }

        /// <summary>获取后手挂点世界坐标；复合后臂未启用时按原版 <c>Full</c>/<c>0f</c> 自然垂手近似，已计入行走步频、倒转、整身缩放与整身旋转。</summary>
        public Vector2 GetBackHandWorld(Player player)
        {
            ArgumentNullException.ThrowIfNull(player);
            return ResolveHandWorld(player, player.compositeBackArm, isFront: false);
        }

        /// <summary>将已懒创建的前/后手挂点变换节点同步为原版复合臂世界姿态；未启用复合臂时按原版 <c>Full</c>/<c>0f</c> 自然垂手近似。</summary>
        public void SyncHandSocketTransforms(Player player)
        {
            ArgumentNullException.ThrowIfNull(player);

            bool syncFront = Pose.HasSocketTransform(FrontHandSocketIndex);
            bool syncBack = Pose.HasSocketTransform(BackHandSocketIndex);
            if (!syncFront && !syncBack)
                return;

            float dir = player.direction < 0 ? -1f : 1f;
            float grav = player.gravDir < 0f ? -1f : 1f;
            // 原版复合臂 0 弧度沿垂直下垂（倒重力为向上），而骨架/物品 +X 为朝前基准；
            // S(dir, grav) * Rz(φ0) 在整身缩放与 fullRotation 前精确满足 φ0 = armRot + bodyRot + (dir * grav) * π/2。
            float baseRotationBeforeFull = SanitizeFinite(player.bodyRotation, 0f) + (dir * grav) * MathHelper.PiOver2;
            float fullRot = SanitizeFinite(player.fullRotation, 0f);
            bool hasRootScale = TryGetActiveRootScale(out float sx, out float sy);
            bool uniformScale = !hasRootScale || MathF.Abs(sx - sy) <= VisualEpsilon;
            float areaScale = sx * sy;
            Vector2 baseScale = new(dir, grav);

            if (syncFront)
                SyncSingleHandSocket(player, FrontHandSocketIndex, player.compositeFrontArm, isFront: true, baseRotationBeforeFull, fullRot, baseScale, hasRootScale, sx, sy, uniformScale, areaScale);

            if (syncBack)
                SyncSingleHandSocket(player, BackHandSocketIndex, player.compositeBackArm, isFront: false, baseRotationBeforeFull, fullRot, baseScale, hasRootScale, sx, sy, uniformScale, areaScale);
        }

        /// <summary>获取指定骨架挂点的二维世界坐标。</summary>
        public Vector2 GetSocketWorld2D(int socketIndex)
        {
            Vector3 pos = Pose.GetSocketWorldPosition(socketIndex);
            return new Vector2(pos.X, pos.Y);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void SyncSingleHandSocket(Player player, int socketIndex, Player.CompositeArmData arm, bool isFront,
            float baseRotationBeforeFull, float fullRot, Vector2 baseScale, bool hasRootScale, float sx, float sy, bool uniformScale, float areaScale)
        {
            Player.CompositeArmStretchAmount stretch = arm.enabled ? arm.stretch : Player.CompositeArmStretchAmount.Full;
            float compositeRotation = arm.enabled ? SanitizeFinite(arm.rotation, 0f) : 0f;
            Vector2 worldPosition = ResolveCompositeHandWorld(player, isFront, stretch, compositeRotation);
            float rotationBeforeFull = compositeRotation + baseRotationBeforeFull;
            Vector2 worldScale = baseScale;
            if (hasRootScale)
                ApplyAxisScaleToRotationAndScale(ref rotationBeforeFull, ref worldScale, sx, sy, uniformScale, areaScale);

            Pose.SetSocketWorldTransform(socketIndex, worldPosition, rotationBeforeFull + fullRot, worldScale);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private Vector2 ResolveHandWorld(Player player, Player.CompositeArmData arm, bool isFront)
        {
            Player.CompositeArmStretchAmount stretch = arm.enabled ? arm.stretch : Player.CompositeArmStretchAmount.Full;
            float compositeRotation = arm.enabled ? SanitizeFinite(arm.rotation, 0f) : 0f;
            return ResolveCompositeHandWorld(player, isFront, stretch, compositeRotation);
        }

        private Vector2 ResolveCompositeHandWorld(Player player, bool isFront, Player.CompositeArmStretchAmount stretch, float compositeRotation)
        {
            // 原版 GetFrontHandPosition/GetBackHandPosition 始终按正重力计算偏移，且未计入 bodyRotation、躯干动画位移、行走帧步频、gfxOffY、整身缩放与 fullRotation。
            float armRotation = compositeRotation + SanitizeFinite(player.bodyRotation, 0f);
            Vector2 world;
            if (player.gravDir < 0f)
            {
                Vector2 mountedCenter = player.MountedCenter;
                Vector2 raw = isFront ? player.GetFrontHandPosition(stretch, -armRotation) : player.GetBackHandPosition(stretch, -armRotation);
                world = new Vector2(raw.X, mountedCenter.Y - (raw.Y - mountedCenter.Y));
            }
            else
            {
                world = isFront ? player.GetFrontHandPosition(stretch, armRotation) : player.GetBackHandPosition(stretch, armRotation);
            }

            // 直接读取已缓存的纯动画躯干位移，避免更新期读到绘制期残留的 player.bodyPosition.Y 导致重力切换首帧 ±6px 跳变。
            Vector2 bodyOffset = (ActiveParts & VanillaPlayerParts.Body) != 0 ? _appliedBodyPosition : Vector2.Zero;
            Vector2 stepOffset = GetHeadgearStepOffset(player);
            world = new Vector2(world.X + bodyOffset.X + stepOffset.X, world.Y + bodyOffset.Y + stepOffset.Y + player.gfxOffY);

            // 与 ApplyDrawScale + DrawPlayer_TransformDrawData 一致：先绕 ScalePivot 应用整身缩放，再绕 fullRotationOrigin 应用整身旋转。
            if (TryGetActiveRootScale(out float sx, out float sy))
            {
                Vector2 normalizedPivot = ResolveNormalizedScalePivot(player);
                Vector2 size = player.Size;
                Vector2 worldPivot = new(player.position.X + size.X * normalizedPivot.X, player.position.Y + size.Y * normalizedPivot.Y + player.gfxOffY);
                Vector2 scaleOffset = world - worldPivot;
                world = new Vector2(worldPivot.X + scaleOffset.X * sx, worldPivot.Y + scaleOffset.Y * sy);
            }

            float fullRot = player.fullRotation;
            if (float.IsFinite(fullRot) && MathF.Abs(fullRot) > VisualEpsilon)
            {
                Vector2 pivot = new(player.position.X + player.fullRotationOrigin.X, player.position.Y + player.fullRotationOrigin.Y + player.gfxOffY);
                Vector2 rel = world - pivot;
                (float sin, float cos) = MathF.SinCos(fullRot);
                world = new Vector2(pivot.X + rel.X * cos - rel.Y * sin, pivot.Y + rel.X * sin + rel.Y * cos);
            }

            return world;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool TryGetActiveRootScale(out float sx, out float sy)
        {
            if ((ActiveParts & VanillaPlayerParts.RootScale) != 0)
            {
                sx = ActiveRootScale.X;
                sy = ActiveRootScale.Y;
                if (float.IsFinite(sx) && float.IsFinite(sy) && (MathF.Abs(sx - 1f) > VisualEpsilon || MathF.Abs(sy - 1f) > VisualEpsilon))
                    return true;
            }

            sx = 1f;
            sy = 1f;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private Vector2 ResolveNormalizedScalePivot(Player player)
        {
            float pivotX = float.IsFinite(ScalePivot.X) ? ScalePivot.X : 0.5f;
            float pivotY = float.IsFinite(ScalePivot.Y) ? ScalePivot.Y : 1f;
            if (player.gravDir < 0f)
                pivotY = 1f - pivotY;
            return new Vector2(pivotX, pivotY);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ApplyAxisScaleToRotationAndScale(ref float rotation, ref Vector2 scale, float sx, float sy, bool uniform, float areaScale)
        {
            if (uniform || MathF.Abs(rotation) <= VisualEpsilon)
            {
                scale = new Vector2(scale.X * sx, scale.Y * sy);
                return;
            }

            // 非均匀缩放下同步旋转主轴方向并按面积守恒计算副轴缩放，使纸片转身时斜向部件也能被真正压平。
            (float sin, float cos) = MathF.SinCos(rotation);
            float scaledCos = cos * sx;
            float scaledSin = sin * sy;
            float localSx = MathF.Sqrt(scaledCos * scaledCos + scaledSin * scaledSin);
            if (localSx > MathEpsilon)
            {
                rotation = MathF.Atan2(scaledSin, scaledCos);
                float localSy = areaScale / localSx;
                scale = new Vector2(scale.X * localSx, scale.Y * localSy);
            }
            else
            {
                scale = Vector2.Zero;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector2 GetHeadgearStepOffset(Player player)
        {
            // 对齐 DrawPlayer_12_SkinComposite_BackArmShirt / DrawPlayer_28_ArmOverItemComposite：
            // OffsetsPlayerHeadgear[frame] 在静止帧为 (0,2)、行走抬步帧 7..9/14..16 为 (0,0)，减 (0,2) 后按 gravDir 符号叠加 2px 步频。
            Vector2[]? offsets = Main.OffsetsPlayerHeadgear;
            int frameHeight = player.bodyFrame.Height;
            if (offsets is null || frameHeight <= 0)
                return Vector2.Zero;

            int frameIndex = player.bodyFrame.Y / frameHeight;
            if ((uint)frameIndex >= (uint)offsets.Length)
                return Vector2.Zero;

            Vector2 offset = offsets[frameIndex];
            offset.Y -= 2f;
            float gravSign = player.gravDir < 0f ? -1f : 1f;
            return new Vector2(offset.X * gravSign, offset.Y * gravSign);
        }

        private float ComputeCompositeArmRotation(int boneIndex, float dir)
        {
            // 仅基于手臂局部旋转（结合水平朝向 dir），剥离父级 Root/Body 旋转与非均匀缩放：
            // 原版绘制会再叠加 bodyRotation 与 fullRotation，且 gravDir == -1 时 SetCompositeArm 内部会对传入角取反。
            Quaternion localRot = MathUtils.NormalizeSafe(Pose.GetLocalRef(boneIndex).Rotation);
            Vector3 localAxis = Vector3.Transform(Vector3.UnitX, localRot);
            float dx = localAxis.X * dir;
            float dy = localAxis.Y;
            if (!float.IsFinite(dx) || !float.IsFinite(dy) || dx * dx + dy * dy <= MathEpsilon * MathEpsilon)
                return 0f;

            return MathF.Atan2(dy, dx) - MathHelper.PiOver2;
        }

        private void CacheSlotIds(string normalizedPrefix)
        {
            string head = normalizedPrefix.Length == 0 ? string.Empty : normalizedPrefix + ".";
            _slotRootRotation = head + "Root.Rotation";
            _slotRootScale = head + "Root.Scale";
            _slotBodyPosition = head + "Body.Position";
            _slotBodyRotation = head + "Body.Rotation";
            _slotHeadPosition = head + "Head.Position";
            _slotHeadRotation = head + "Head.Rotation";
            _slotFrontArmRotation = head + "FrontArm.Rotation";
            _slotFrontArmScale = head + "FrontArm.Scale";
            _slotBackArmRotation = head + "BackArm.Rotation";
            _slotBackArmScale = head + "BackArm.Scale";
            _slotLegsPosition = head + "Legs.Position";
            _slotLegsRotation = head + "Legs.Rotation";
            _slotFrontArmStretch = head + PropFrontArmStretch;
            _slotBackArmStretch = head + PropBackArmStretch;
            _slotLegFrame = head + PropLegFrame;
            _slotBodyFrame = head + PropBodyFrame;
            _slotDirection = head + PropDirection;
            _mountMask = normalizedPrefix.Length == 0 ? MountOrSeatedMask : CreateMountOrSeatedMask(normalizedPrefix);
        }

        private static void ClearPlayerParts(Player player, VanillaPlayerParts parts)
        {
            Vector2 restPosition = new(0f, GetGravityBaseOffsetY(player));
            if ((parts & VanillaPlayerParts.Root) != 0)
                player.fullRotation = 0f;

            if ((parts & VanillaPlayerParts.Body) != 0)
            {
                player.bodyPosition = restPosition;
                player.bodyRotation = 0f;
            }

            if ((parts & VanillaPlayerParts.Head) != 0)
            {
                player.headPosition = restPosition;
                player.headRotation = 0f;
            }

            if ((parts & VanillaPlayerParts.FrontArm) != 0)
                player.SetCompositeArmFront(false, Player.CompositeArmStretchAmount.None, 0f);

            if ((parts & VanillaPlayerParts.BackArm) != 0)
                player.SetCompositeArmBack(false, Player.CompositeArmStretchAmount.None, 0f);

            if ((parts & VanillaPlayerParts.Legs) != 0)
            {
                player.legPosition = restPosition;
                player.legRotation = 0f;
            }
        }

        private static float GetGravityBaseOffsetY(Player player) => player.gravDir < 0f && !player.dead ? InvertedGravityBaseOffsetY : 0f;

        private static Vector2 ToPlayerOffset(Vector3 localDelta, float dir, float grav)
            => new(SanitizeFinite(localDelta.X, 0f) * dir, SanitizeFinite(localDelta.Y, 0f) * grav);

        private static float SanitizeFinite(float value, float fallback) => float.IsFinite(value) ? value : fallback;

        private static Player.CompositeArmStretchAmount MapArmStretch(float scaleX)
        {
            if (!float.IsFinite(scaleX))
                return Player.CompositeArmStretchAmount.Full;

            float absX = MathF.Abs(scaleX);
            if (absX <= 0.15f)
                return Player.CompositeArmStretchAmount.None;
            if (absX <= 0.45f)
                return Player.CompositeArmStretchAmount.Quarter;
            if (absX <= 0.8f)
                return Player.CompositeArmStretchAmount.ThreeQuarters;
            return Player.CompositeArmStretchAmount.Full;
        }

        private static void ApplyFrameIndex(ref Rectangle frame, int index)
        {
            int height = frame.Height > 0 ? frame.Height : DefaultFrameHeight;
            frame.Y = index * height;
        }

        private static Rectangle CreateCompositeArmFrame(int column, Player.CompositeArmStretchAmount stretch)
        {
            // 对齐 PlayerDrawSet.UpdateCompositeArm：枚举值 Full=0/None=1/Quarter=2/ThreeQuarters=3 对应图集行 0/3/2/1。
            int row = stretch switch
            {
                Player.CompositeArmStretchAmount.Full => 0,
                Player.CompositeArmStretchAmount.ThreeQuarters => 1,
                Player.CompositeArmStretchAmount.Quarter => 2,
                Player.CompositeArmStretchAmount.None => 3,
                _ => 0,
            };
            return new Rectangle(column * CompositeFrameWidth, row * CompositeFrameHeight, CompositeFrameWidth, CompositeFrameHeight);
        }

        private static SkeletonAsset BuildAsset()
        {
            return new SkeletonAsset.Builder("VanillaPlayer")
                .AddBone(BoneRoot, null, 0f, Transform3D.Identity)
                .AddBone(BoneBody, BoneRoot, 0f, Transform3D.Identity)
                .AddBone2D(BoneHead, BoneBody, 12f, new Vector2(0f, -12f))
                .AddBone2D(BoneFrontArm, BoneBody, 10f, new Vector2(-4f, -2f))
                .AddBone2D(BoneBackArm, BoneBody, 10f, new Vector2(6f, -2f))
                .AddBone2D(BoneLegs, BoneRoot, 12f, new Vector2(0f, 10f))
                .AddSocket2D(SocketFrontHand, BoneFrontArm, new Vector2(10f, 0f))
                .AddSocket2D(SocketBackHand, BoneBackArm, new Vector2(10f, 0f))
                .AddSocket2D(SocketHeadTop, BoneHead, new Vector2(0f, -14f))
                .AddSocket2D(SocketBack, BoneBody, new Vector2(-6f, 0f))
                .Build();
        }

        private static AnimationMask CreateMountOrSeatedMask(string normalizedPrefix)
        {
            string head = normalizedPrefix.Length == 0 ? string.Empty : normalizedPrefix + ".";
            return new AnimationMask(AnimationMaskMode.Include)
                .Add(head + "Head.Position")
                .Add(head + "Head.Rotation")
                .Add(head + "Head.Scale")
                .Add(head + "FrontArm.Position")
                .Add(head + "FrontArm.Rotation")
                .Add(head + "FrontArm.Scale")
                .Add(head + "BackArm.Position")
                .Add(head + "BackArm.Rotation")
                .Add(head + "BackArm.Scale")
                .Add(head + PropFrontArmStretch)
                .Add(head + PropBackArmStretch)
                .Add(head + PropDirection);
        }
    }
}
