#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Core;
using Friflo.Engine.ECS;
using Microsoft.Xna.Framework;
using Terraria;

namespace Apotheosis.Runtime.Particles.Systems
{
    /// <summary>Terraria 物块地形碰撞模拟系统（支持实心块、半砖、普通/半格平台、高速子步扫掠、真墙顶黏附与局部空间子系统）。</summary>
    public sealed class ParticleTileCollisionSystem : IParticleSimSystem
    {
        private const float TileSize = 16f;
        private const float InvTileSize = 1f / 16f;
        private const float SurfaceEpsilon = 0.05f;
        private const float SubstepMaxDisplacement = 7f;
        private const int MaxSubsteps = 8;
        private const float MinBounceCountSpeed = 30f;
        private const float SettleHorizontalSpeed = 18f;

        private const byte StuckRight = 1 << 0;
        private const byte StuckLeft = 1 << 1;
        private const byte StuckDown = 1 << 2;
        private const byte StuckUp = 1 << 3;
        private const byte StuckInside = 1 << 4;

        private enum CollisionOutcome : byte
        {
            /// <summary>无碰撞或无需姿态响应。</summary>
            None = 0,

            /// <summary>发生有效反弹，按切向保留率衰减角速度。</summary>
            DampAngular = 1,

            /// <summary>处于或切入黏附停稳态，清零角速度。</summary>
            ZeroAngular = 2,

            /// <summary>触发销毁条件，删除粒子实体。</summary>
            Destroy = 3,
        }

        private static readonly ParticleQuerySlot Query2DSlot = ParticleQuerySlot.Allocate();
        private static readonly ParticleQuerySlot Query3DSlot = ParticleQuerySlot.Allocate();

        public void Execute(ParticleStoreSlot slot, in ParticleSimContext ctx)
        {
            float dt = ctx.DeltaTime;
            if (ctx.UpdateDomain != ParticleUpdateDomain.World || !float.IsFinite(dt) || !(dt > 0f) || slot.EntityCount == 0)
                return;

            // 世界未就绪或卸载过渡期安全早退（WorldUnload 已由同步栅栏保护，此处叠加边界防线）
            Tilemap tilemap = Main.tile;
            int maxX = Math.Min(Main.maxTilesX, tilemap.Width);
            int maxY = Math.Min(Main.maxTilesY, tilemap.Height);
            bool[]? tileSolid = Main.tileSolid;
            bool[]? tileSolidTop = Main.tileSolidTop;
            if (maxX <= 0 || maxY <= 0 || tileSolid is null || tileSolidTop is null)
                return;

            bool isLocal = ctx.IsLocalSpace;
            if (isLocal)
            {
                float det = ctx.OriginWorldMatrix.Determinant();
                if (!float.IsFinite(det) || !(MathF.Abs(det) > 1e-12f))
                    return;
            }

            CommandBuffer cmd = slot.CommandBuffer;
            bool anyDeleted = false;

            var query2D = slot.GetOrCreateQuery(Query2DSlot, static s => s.Query<ParticleSpatial, ParticleTileCollision, ParticlePose2D>());
            foreach (var (spatialChunk, collisionChunk, poseChunk, entities) in query2D.Chunks)
            {
                Span<ParticleSpatial> spatials = spatialChunk.Span;
                Span<ParticleTileCollision> collisions = collisionChunk.Span;
                Span<ParticlePose2D> poses = poseChunk.Span;
                ReadOnlySpan<int> ids = entities.Ids;

                for (int i = 0; i < spatials.Length; i++)
                {
                    CollisionOutcome outcome = ProcessParticle(tilemap, tileSolid, tileSolidTop, maxX, maxY, dt, isLocal,
                        in ctx.OriginWorldMatrix, in ctx.InverseOriginMatrix, ref spatials[i], ref collisions[i], out float angularKeep);
                    if (outcome == CollisionOutcome.DampAngular)
                    {
                        poses[i].AngularVelocity *= angularKeep;
                    }
                    else if (outcome == CollisionOutcome.ZeroAngular)
                    {
                        poses[i].AngularVelocity = 0f;
                    }
                    else if (outcome == CollisionOutcome.Destroy)
                    {
                        cmd.DeleteEntity(ids[i]);
                        anyDeleted = true;
                    }
                }
            }

            var query3D = slot.GetOrCreateQuery(Query3DSlot, static s => s.Query<ParticleSpatial, ParticleTileCollision, ParticlePose3D>());
            foreach (var (spatialChunk, collisionChunk, poseChunk, entities) in query3D.Chunks)
            {
                Span<ParticleSpatial> spatials = spatialChunk.Span;
                Span<ParticleTileCollision> collisions = collisionChunk.Span;
                Span<ParticlePose3D> poses = poseChunk.Span;
                ReadOnlySpan<int> ids = entities.Ids;

                for (int i = 0; i < spatials.Length; i++)
                {
                    CollisionOutcome outcome = ProcessParticle(tilemap, tileSolid, tileSolidTop, maxX, maxY, dt, isLocal,
                        in ctx.OriginWorldMatrix, in ctx.InverseOriginMatrix, ref spatials[i], ref collisions[i], out float angularKeep);
                    if (outcome == CollisionOutcome.DampAngular)
                    {
                        poses[i].AngularVelocity *= angularKeep;
                    }
                    else if (outcome == CollisionOutcome.ZeroAngular)
                    {
                        poses[i].AngularVelocity = Vector3.Zero;
                    }
                    else if (outcome == CollisionOutcome.Destroy)
                    {
                        cmd.DeleteEntity(ids[i]);
                        anyDeleted = true;
                    }
                }
            }

            if (anyDeleted)
                slot.PlaybackCommandBuffer();
        }

        private static CollisionOutcome ProcessParticle(Tilemap tilemap, bool[] tileSolid, bool[] tileSolidTop, int maxX, int maxY, float dt, bool isLocal,
            in Matrix originWorld, in Matrix inverseOrigin, ref ParticleSpatial spatial, ref ParticleTileCollision col, out float angularKeep)
        {
            angularKeep = 1f;

            Vector3 worldPos = isLocal ? Vector3.Transform(spatial.Position, originWorld) : spatial.Position;
            Vector3 worldVel = isLocal ? Vector3.TransformNormal(spatial.Velocity, originWorld) : spatial.Velocity;
            if (!IsFinite(worldPos) || !IsFinite(worldVel))
                return CollisionOutcome.None;

            Vector3 prevPos = worldPos - worldVel * dt;
            if (!IsFinite(prevPos))
                return CollisionOutcome.None;

            float radius = float.IsFinite(col.Radius) && col.Radius > 0f ? MathF.Min(col.Radius, 7.5f) : 0f;

            // 已处于黏附/停稳态时检查支撑物块是否仍在：仍在则回锁表面并清零线速度与角速度，已被挖除则立即解除黏附恢复自由运动
            if (col.StuckMask != 0 && (col.Mode == ParticleTileCollisionMode.Stick || col.Mode == ParticleTileCollisionMode.BounceThenStick))
            {
                if (IsStillSupported(tilemap, tileSolid, tileSolidTop, maxX, maxY, prevPos.X, prevPos.Y, radius, col.StuckMask))
                {
                    WriteBackSpatial(ref spatial, prevPos, Vector3.Zero, isLocal, in inverseOrigin);
                    return CollisionOutcome.ZeroAngular;
                }

                col.StuckMask = 0;
                if (col.Mode == ParticleTileCollisionMode.BounceThenStick)
                    col.BounceCount = 0;
            }

            // 起点中心已位于实心物块内部时严格阻断：避免扫掠误判为从外部撞击表面而反向瞬移或穿地
            if (HitSolidAtPoint(tilemap, tileSolid, tileSolidTop, maxX, maxY, prevPos.X, prevPos.Y, out _))
            {
                if (col.Mode == ParticleTileCollisionMode.Destroy)
                    return CollisionOutcome.Destroy;

                bool stickInside = col.Mode == ParticleTileCollisionMode.Stick || col.Mode == ParticleTileCollisionMode.BounceThenStick;
                if (stickInside)
                    col.StuckMask = StuckInside;

                WriteBackSpatial(ref spatial, prevPos, Vector3.Zero, isLocal, in inverseOrigin);
                return stickInside ? CollisionOutcome.ZeroAngular : CollisionOutcome.None;
            }

            // 高速粒子（>7px/步，覆盖半砖与单格墙）启用上限 8 段零 GC 子步扫掠，低速粒子直走单步快路径
            float totalDx = worldPos.X - prevPos.X;
            float totalDy = worldPos.Y - prevPos.Y;
            float maxDisp = MathF.Max(MathF.Abs(totalDx), MathF.Abs(totalDy));
            int steps = maxDisp > SubstepMaxDisplacement ? Math.Min(MaxSubsteps, (int)MathF.Ceiling(maxDisp / SubstepMaxDisplacement)) : 1;

            float stepDx = totalDx / steps;
            float stepDy = totalDy / steps;
            float curX = prevPos.X;
            float curY = prevPos.Y;
            float resolvedX = worldPos.X;
            float resolvedY = worldPos.Y;
            bool hitX = false;
            bool hitY = false;
            byte hitMask = 0;

            for (int s = 0; s < steps; s++)
            {
                float nextX = s == steps - 1 ? worldPos.X : curX + stepDx;
                float nextY = s == steps - 1 ? worldPos.Y : curY + stepDy;
                resolvedX = nextX;
                resolvedY = nextY;

                if (MathF.Abs(stepDx) > 1e-5f)
                {
                    float probeX = stepDx > 0f ? nextX + radius : nextX - radius;
                    if (HitSolidAtPoint(tilemap, tileSolid, tileSolidTop, maxX, maxY, probeX, curY, out int hitTx))
                    {
                        hitX = true;
                        hitMask |= stepDx > 0f ? StuckRight : StuckLeft;
                        resolvedX = stepDx > 0f
                            ? hitTx * TileSize - radius - SurfaceEpsilon
                            : (hitTx + 1) * TileSize + radius + SurfaceEpsilon;
                    }
                }

                if (MathF.Abs(stepDy) > 1e-5f)
                {
                    float probeY = stepDy > 0f ? nextY + radius : nextY - radius;
                    bool fallingDown = stepDy > 0f;
                    if (HitVerticalAtPoint(tilemap, tileSolid, tileSolidTop, maxX, maxY, resolvedX, probeY, curY + radius, fallingDown, out int hitTy, out float surfaceTopY))
                    {
                        hitY = true;
                        hitMask |= fallingDown ? StuckDown : StuckUp;
                        resolvedY = fallingDown
                            ? surfaceTopY - radius - SurfaceEpsilon
                            : (hitTy + 1) * TileSize + radius + SurfaceEpsilon;
                    }
                }

                if (hitX || hitY)
                    break;

                curX = nextX;
                curY = nextY;
            }

            if (!hitX && !hitY)
                return CollisionOutcome.None;

            // 若窄缝/半砖碰撞半径推离意外把中心压入对侧实心块，回退至本子步安全位置，防止二次嵌块或穿墙
            if (col.Mode != ParticleTileCollisionMode.Destroy && HitSolidAtPoint(tilemap, tileSolid, tileSolidTop, maxX, maxY, resolvedX, resolvedY, out _))
            {
                if (hitX && !HitSolidAtPoint(tilemap, tileSolid, tileSolidTop, maxX, maxY, curX, resolvedY, out _))
                    resolvedX = curX;
                else if (hitY && !HitSolidAtPoint(tilemap, tileSolid, tileSolidTop, maxX, maxY, resolvedX, curY, out _))
                    resolvedY = curY;
                else
                {
                    resolvedX = curX;
                    resolvedY = curY;
                }
            }

            switch (col.Mode)
            {
                case ParticleTileCollisionMode.Destroy:
                    return CollisionOutcome.Destroy;

                case ParticleTileCollisionMode.Stick:
                    worldPos.X = resolvedX;
                    worldPos.Y = resolvedY;
                    col.StuckMask = hitMask != 0 ? hitMask : StuckInside;
                    WriteBackSpatial(ref spatial, worldPos, Vector3.Zero, isLocal, in inverseOrigin);
                    return CollisionOutcome.ZeroAngular;

                case ParticleTileCollisionMode.BounceThenStick:
                {
                    float tangentKeep = ApplyBounceImpulse(ref col, ref worldPos, ref worldVel, resolvedX, resolvedY, hitX, hitY, out _);
                    bool hitFloor = hitY && (hitMask & StuckDown) != 0;
                    // 仅在下方地面/平台满足最大反弹次数或竖直与水平滑移均已衰减至静止阈值时停稳，侧墙/天花板绝不黏附
                    if (hitFloor && ((col.MaxBounces > 0 && col.BounceCount >= col.MaxBounces)
                        || (worldVel.Y == 0f && MathF.Abs(worldVel.X) <= SettleHorizontalSpeed)))
                    {
                        col.StuckMask = StuckDown;
                        WriteBackSpatial(ref spatial, worldPos, Vector3.Zero, isLocal, in inverseOrigin);
                        return CollisionOutcome.ZeroAngular;
                    }

                    angularKeep = tangentKeep;
                    WriteBackSpatial(ref spatial, worldPos, worldVel, isLocal, in inverseOrigin);
                    return CollisionOutcome.DampAngular;
                }

                default: // Bounce
                {
                    float tangentKeep = ApplyBounceImpulse(ref col, ref worldPos, ref worldVel, resolvedX, resolvedY, hitX, hitY, out bool significantBounce);
                    if (significantBounce && col.MaxBounces > 0 && col.BounceCount >= col.MaxBounces)
                        return CollisionOutcome.Destroy;

                    angularKeep = tangentKeep;
                    WriteBackSpatial(ref spatial, worldPos, worldVel, isLocal, in inverseOrigin);
                    return CollisionOutcome.DampAngular;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float ApplyBounceImpulse(ref ParticleTileCollision col, ref Vector3 worldPos, ref Vector3 worldVel,
            float resolvedX, float resolvedY, bool hitX, bool hitY, out bool significantBounce)
        {
            float restitution = float.IsFinite(col.Restitution) ? Math.Clamp(col.Restitution, 0f, 1f) : 0.5f;
            float friction = float.IsFinite(col.Friction) ? Math.Clamp(col.Friction, 0f, 1f) : 0.2f;
            float tangentKeep = 1f - friction;
            significantBounce = (hitX && MathF.Abs(worldVel.X) > MinBounceCountSpeed)
                || (hitY && MathF.Abs(worldVel.Y) > MinBounceCountSpeed);

            worldPos.X = resolvedX;
            worldPos.Y = resolvedY;

            if (hitX)
            {
                worldVel.X = MathF.Abs(worldVel.X) > MinBounceCountSpeed ? -worldVel.X * restitution : 0f;
                worldVel.Y *= tangentKeep;
                worldVel.Z *= tangentKeep;
            }

            if (hitY)
            {
                worldVel.Y = MathF.Abs(worldVel.Y) > MinBounceCountSpeed ? -worldVel.Y * restitution : 0f;
                worldVel.X *= tangentKeep;
                worldVel.Z *= tangentKeep;
            }

            if (significantBounce && col.BounceCount < byte.MaxValue)
                col.BounceCount++;

            return tangentKeep;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void WriteBackSpatial(ref ParticleSpatial spatial, Vector3 worldPos, Vector3 worldVel, bool isLocal, in Matrix inverseOrigin)
        {
            if (isLocal)
            {
                spatial.Position = Vector3.Transform(worldPos, inverseOrigin);
                spatial.Velocity = Vector3.TransformNormal(worldVel, inverseOrigin);
            }
            else
            {
                spatial.Position = worldPos;
                spatial.Velocity = worldVel;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsStillSupported(Tilemap tilemap, bool[] tileSolid, bool[] tileSolidTop, int maxX, int maxY,
            float x, float y, float radius, byte stuckMask)
        {
            const float probePad = 1.5f;
            if ((stuckMask & StuckRight) != 0 && HitSolidAtPoint(tilemap, tileSolid, tileSolidTop, maxX, maxY, x + radius + probePad, y, out _))
                return true;
            if ((stuckMask & StuckLeft) != 0 && HitSolidAtPoint(tilemap, tileSolid, tileSolidTop, maxX, maxY, x - radius - probePad, y, out _))
                return true;
            if ((stuckMask & StuckDown) != 0 && HitVerticalAtPoint(tilemap, tileSolid, tileSolidTop, maxX, maxY, x, y + radius + probePad, y + radius, fallingDown: true, out _, out _))
                return true;
            if ((stuckMask & StuckUp) != 0 && HitVerticalAtPoint(tilemap, tileSolid, tileSolidTop, maxX, maxY, x, y - radius - probePad, y + radius, fallingDown: false, out _, out _))
                return true;
            if ((stuckMask & StuckInside) != 0 && HitSolidAtPoint(tilemap, tileSolid, tileSolidTop, maxX, maxY, x, y, out _))
                return true;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool HitSolidAtPoint(Tilemap tilemap, bool[] tileSolid, bool[] tileSolidTop, int maxX, int maxY, float worldX, float worldY, out int hitTx)
        {
            int tx = (int)MathF.Floor(worldX * InvTileSize);
            int ty = (int)MathF.Floor(worldY * InvTileSize);
            hitTx = tx;

            if ((uint)tx >= (uint)maxX || (uint)ty >= (uint)maxY)
                return false;

            Tile tile = tilemap[tx, ty];
            if (!tile.HasUnactuatedTile)
                return false;

            ushort tileType = tile.TileType;
            if ((uint)tileType >= (uint)tileSolid.Length || !tileSolid[tileType])
                return false;

            // 平台（tileSolidTop）不阻挡水平运动
            if ((uint)tileType < (uint)tileSolidTop.Length && tileSolidTop[tileType])
                return false;

            // 半砖仅占据单元格下半部分 [ty*16+8, ty*16+16]
            if (tile.IsHalfBlock && worldY < ty * TileSize + 8f)
                return false;

            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool HitVerticalAtPoint(Tilemap tilemap, bool[] tileSolid, bool[] tileSolidTop, int maxX, int maxY,
            float worldX, float probeY, float prevBottomY, bool fallingDown, out int hitTy, out float surfaceTopY)
        {
            int tx = (int)MathF.Floor(worldX * InvTileSize);
            int ty = (int)MathF.Floor(probeY * InvTileSize);
            hitTy = ty;
            surfaceTopY = ty * TileSize;

            if ((uint)tx >= (uint)maxX || (uint)ty >= (uint)maxY)
                return false;

            Tile tile = tilemap[tx, ty];
            if (!tile.HasUnactuatedTile)
                return false;

            ushort tileType = tile.TileType;
            if ((uint)tileType >= (uint)tileSolid.Length || !tileSolid[tileType])
                return false;

            bool isPlatform = (uint)tileType < (uint)tileSolidTop.Length && tileSolidTop[tileType];
            if (isPlatform)
            {
                if (!fallingDown)
                    return false;

                // 兼容被锤击成下半格的平台（IsHalfBlock 顶面位于 ty*16 + 8）
                float top = tile.IsHalfBlock ? ty * TileSize + 8f : ty * TileSize;
                if (probeY < top || prevBottomY > top + 6f)
                    return false;

                surfaceTopY = top;
                return true;
            }

            if (tile.IsHalfBlock)
            {
                float halfTop = ty * TileSize + 8f;
                if (probeY < halfTop)
                    return false;

                surfaceTopY = halfTop;
                return true;
            }

            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    }
}
