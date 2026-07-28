using GameLogic;
using GameLogic.Utility;
using System.Collections.Generic;
using UnityEngine;
using GRect = GameLogic.Math.Rect;
using GVector2 = GameLogic.Math.Vector2;
using URect = UnityEngine.Rect;
using UVector2 = UnityEngine.Vector2;

namespace HitboxHelper
{
    internal static class BerryTrajectories
    {
        private sealed class BerryInfo
        {
            public uint EntityId;
            public UVector2 Position;
            public UVector2 Velocity;
            public UVector2 HalfSize;
            public Entity.EntityType EntityType;
            public float Mass;
            public bool Grounded;
            public bool IsThrown;
            public float AttackTime;
            public float LastSeenTime;
        }

        private struct TraceHit
        {
            public bool Hit;
            public float Time;
            public UVector2 Normal;
            public HitboxOverlay.HitboxSnapshot Collider;
        }

        private static readonly Dictionary<uint, BerryInfo> Berries =
            new Dictionary<uint, BerryInfo>();

        private static BerryInfo LocalHeldBerryPreview;
        private static bool TrajectoriesAvailable;

        private const float PredictionTime = 1.85f;
        private const float StepTime = 1f / 60f;
        private const int MaxBounces = 2;
        private const float MinimumMovingVelocitySq = 0.01f;
        private const float CollisionNudge = 0.01f;
        private const float BerryRadius = 0.22f;
        private const float FloorBounceHorizontalVelocityRetention = 0.9785f;
        private const float FloorBounceVerticalVelocityRetention = 0.985f;
        private const float StaleTrajectoryDeletionTime = 0.1f;

        public static bool AreAvailable
        {
            get { return TrajectoriesAvailable; }
        }

        public static void SetLocalGameActive(bool isLocalGame)
        {
            if (TrajectoriesAvailable == isLocalGame)
                return;

            TrajectoriesAvailable = isLocalGame;

            if (!TrajectoriesAvailable)
                Clear();
        }

        public static void Clear()
        {
            Berries.Clear();
            LocalHeldBerryPreview = null;
        }

        public static void TrackEntity(Entity entity)
        {
            if (!TrajectoriesAvailable)
                return;

            if (entity == null)
                return;

            if (!entity.isBerry && !entity.isThrownBerry)
                return;

            GRect rect = entity.colliderRect;

            Berries[entity.id] = new BerryInfo
            {
                EntityId = entity.id,
                Position = new UVector2(entity.pos.x, entity.pos.y),
                Velocity = new UVector2(entity.dP.x, entity.dP.y),
                HalfSize = new UVector2(rect.width * 0.5f, rect.height * 0.5f),
                EntityType = entity.entityType,
                Mass = entity.mass,
                Grounded = entity.isGrounded,
                IsThrown = entity.isThrownBerry,
                AttackTime = entity.attackTime,
                LastSeenTime = Time.unscaledTime
            };
        }

        public static void TrackLocalHeldBerryPreview(Entity entity)
        {
            if (!TrajectoriesAvailable)
            {
                LocalHeldBerryPreview = null;
                return;
            }

            if (entity == null || !entity.inUse || !entity.isRunner || !entity.isHoldingBerry)
            {
                LocalHeldBerryPreview = null;
                return;
            }

            GameConfigurationSerializer.BerryThrow berryThrow = entity.isRidingSnail
                ? Game.gameConfiguration.runner.berryThrowSnail
                : Game.gameConfiguration.runner.berryThrow;

            if (!berryThrow.enabled)
            {
                LocalHeldBerryPreview = null;
                return;
            }

            GVector2 throwOffset = berryThrow.offset;
            if (!entity.facingRight)
                throwOffset.x = -throwOffset.x;

            UVector2 position = new UVector2(
                entity.pos.x + throwOffset.x,
                entity.pos.y + throwOffset.y);

            UVector2 velocity = CalculateHeldBerryThrowVelocity(entity, berryThrow);

            LocalHeldBerryPreview = new BerryInfo
            {
                EntityId = entity.id,
                Position = position,
                Velocity = velocity,
                HalfSize = new UVector2(BerryRadius, BerryRadius),
                EntityType = Entity.EntityType.Berry,
                Mass = berryThrow.mass,
                Grounded = false,
                IsThrown = true,
                AttackTime = 0f,
                LastSeenTime = Time.unscaledTime
            };
        }

        private static UVector2 CalculateHeldBerryThrowVelocity(
            Entity entity,
            GameConfigurationSerializer.BerryThrow berryThrow)
        {
            float radians = berryThrow.degrees * UnityEngine.Mathf.PI / 180f;

            UVector2 throwVelocity = new UVector2(
                UnityEngine.Mathf.Cos(radians),
                UnityEngine.Mathf.Sin(radians)) * berryThrow.velocity;

            if (!entity.facingRight)
                throwVelocity.x = -throwVelocity.x;

            UVector2 velocity =
                ToUnityVector(entity.dP) * berryThrow.velocityMultiplier +
                throwVelocity;

            velocity.x = UnityEngine.Mathf.Clamp(
                velocity.x,
                berryThrow.maxThrowVelocityH.x,
                berryThrow.maxThrowVelocityH.y);

            velocity.y = UnityEngine.Mathf.Clamp(
                velocity.y,
                berryThrow.minThrowVelocityV,
                berryThrow.jumpThrowMaxVelocityV.y);

            return velocity;
        }

        public static void Draw()
        {
            if (!TrajectoriesAvailable)
            {
                Clear();
                return;
            }

            Camera camera = Camera.main;
            if (camera == null)
                return;

            if (LocalHeldBerryPreview != null &&
                Time.unscaledTime - LocalHeldBerryPreview.LastSeenTime <= 0.1f &&
                LocalHeldBerryPreview.Velocity.sqrMagnitude >= MinimumMovingVelocitySq)
            {
                DrawPredictedArc(camera, LocalHeldBerryPreview);
            }

            List<uint> stale = new List<uint>();

            foreach (KeyValuePair<uint, BerryInfo> pair in Berries)
            {
                BerryInfo berry = pair.Value;

                if (Time.unscaledTime - berry.LastSeenTime > StaleTrajectoryDeletionTime)
                {
                    stale.Add(pair.Key);
                    continue;
                }

                if (berry.Velocity.sqrMagnitude < MinimumMovingVelocitySq)
                    continue;

                DrawPredictedArc(camera, berry);
            }

            for (int i = 0; i < stale.Count; i++)
                Berries.Remove(stale[i]);
        }

        private static void DrawPredictedArc(Camera camera, BerryInfo berry)
        {
            List<HitboxOverlay.HitboxSnapshot> colliders =
                HitboxOverlay.GetHitboxSnapshots();

            UVector2 position = berry.Position;
            UVector2 velocity = berry.Velocity;
            bool grounded = berry.Grounded;
            float attackTime = berry.AttackTime;

            float elapsed = 0f;
            int bounces = 0;

            while (elapsed < PredictionTime)
            {
                UVector2 previous = position;
                UVector2 acceleration = GetBerryGravity();
                if (berry.IsThrown)
                    attackTime += StepTime;

                UVector2 drag = grounded ? GetBerryGroundDrag() : GetBerryAirDrag(berry.IsThrown, attackTime);

                velocity += (acceleration - Hadamard(drag, velocity)) * StepTime;
                velocity = ClampBerryVelocity(velocity, grounded);
                UVector2 next = position + velocity * StepTime;

                TraceHit hit = FindFirstHit(
                    berry.EntityId,
                    position,
                    next,
                    berry.HalfSize,
                    colliders
                );

                if (hit.Hit)
                {
                    UVector2 impact = UVector2.Lerp(position, next, hit.Time);
                    DrawWorldLine(camera, previous, impact, Color.green, 2f);

                    if (hit.Collider.StopsBerry)
                        return;

                    bool hitFloor = hit.Collider.IsWall && hit.Normal.y > 0.5f;

                    velocity = ResolveCollisionVelocity(
                        velocity,
                        acceleration,
                        hit.Normal,
                        hit.Collider,
                        berry.EntityType,
                        berry.Mass,
                        StepTime);

                    if (hitFloor)
                    {
                        velocity.x *= FloorBounceHorizontalVelocityRetention;
                        velocity.y *= FloorBounceVerticalVelocityRetention;
                    }

                    position = impact + hit.Normal * CollisionNudge;

                    grounded = hitFloor && velocity.y <= 0.01f;

                    bounces++;
                    if (bounces > MaxBounces)
                        return;
                }
                else
                {
                    DrawWorldLine(camera, previous, next, Color.green, 2f);
                    position = next;
                }

                elapsed += StepTime;
            }
        }

        private static TraceHit FindFirstHit(
            uint movingEntityId,
            UVector2 from,
            UVector2 to,
            UVector2 movingHalfSize,
            List<HitboxOverlay.HitboxSnapshot> colliders)
        {
            TraceHit best = new TraceHit
            {
                Hit = false,
                Time = 1f,
                Normal = UVector2.zero,
                Collider = default(HitboxOverlay.HitboxSnapshot)
            };

            UVector2 delta = to - from;

            for (int i = 0; i < colliders.Count; i++)
            {
                HitboxOverlay.HitboxSnapshot collider = colliders[i];

                if (collider.EntityId == movingEntityId)
                    continue;
                if (!collider.BouncesBerry && !collider.StopsBerry)
                    continue;

                TraceHit hit = collider.EntityType == Entity.EntityType.BerryDeposit
                    ? TracePointAgainstBerryDeposit(from, delta, collider.Rect)
                    : TracePointAgainstExpandedRect(from, delta, collider.Rect, movingHalfSize);

                if (hit.Hit && hit.Time < best.Time)
                {
                    hit.Collider = collider;
                    best = hit;
                }
            }

            return best;
        }

        internal static bool CanBounceBerry(Entity entity)
        {
            if (entity == null)
                return false;

            if (!entity.collides)
                return false;

            if (entity.isWall || entity.isMorningStarWall)
                return true;

            if (entity.isPlayerEntity || entity.isRunner || entity.isWarrior || entity.isQueen)
                return true;

            if (entity.isBerry || entity.isThrownBerry)
                return true;

            return false;
        }

        internal static bool CanStopBerry(Entity entity)
        {
            if (entity == null)
                return false;

            if (!entity.collides)
                return false;

            if (entity.isBerryDeposit && entity.isOpen && !entity.isOccupied)
                return true;

            if (entity.isRunner && !entity.isHoldingBerry)
                return true;

            return false;
        }

        private static UVector2 ResolveCollisionVelocity(
            UVector2 berryVelocity,
            UVector2 berryAcceleration,
            UVector2 normal,
            HitboxOverlay.HitboxSnapshot hitCollider,
            Entity.EntityType berryType,
            float berryMass,
            float dt)
        {
            float restitution = GetRestitution(berryType, hitCollider.EntityType);
            float massA = berryMass;
            float massB = hitCollider.Mass;

            if (IsBerryType(berryType) && IsBerryType(hitCollider.EntityType))
            {
                massA = 1f;
                massB = 1f;
            }

            if (hitCollider.IsWall || hitCollider.EntityType == Entity.EntityType.MorningStarWall)
                massB = 0f;

            UVector2 otherVelocity = hitCollider.IsWall
                ? UVector2.zero
                : ToUnityVector(hitCollider.Velocity);

            UVector2 relativeVelocity = berryVelocity - otherVelocity;
            float relativeNormalVelocity = UVector2.Dot(relativeVelocity, normal);

            if (relativeNormalVelocity > 0f)
                return berryVelocity;

            float targetNormalVelocity = -relativeNormalVelocity * restitution;
            float accelerationNormalDelta = UVector2.Dot(berryAcceleration, normal) * dt;

            if (accelerationNormalDelta < 0f)
            {
                targetNormalVelocity += restitution * accelerationNormalDelta;
                if (targetNormalVelocity < 0f)
                    targetNormalVelocity = 0f;
            }

            float normalVelocityDelta = targetNormalVelocity - relativeNormalVelocity;
            float inverseMassA = massA == 0f ? 0f : 1f / massA;
            float inverseMassB = massB == 0f ? 0f : 1f / massB;
            float inverseMassTotal = inverseMassA + inverseMassB;

            if (inverseMassTotal <= 0f)
                return berryVelocity;

            float impulse = normalVelocityDelta / inverseMassTotal;
            return berryVelocity + normal * impulse * inverseMassA;
        }

        private static float GetRestitution(Entity.EntityType entityAType, Entity.EntityType entityBType)
        {
            if (entityBType < entityAType)
            {
                Entity.EntityType temp = entityAType;
                entityAType = entityBType;
                entityBType = temp;
            }

            if ((entityAType == Entity.EntityType.Wall || entityAType == Entity.EntityType.MorningStarWall) &&
                entityBType == Entity.EntityType.Berry)
                return 0.4f;

            GameConfigurationSerializer.BounceParams bounceParams = Game.gameConfiguration.bounceParams;

            if (bounceParams.entries != null)
            {
                for (int i = 0; i < bounceParams.entries.Count; i++)
                {
                    GameConfigurationSerializer.BounceParamsEntry entry = bounceParams.entries[i];

                    if (entry.entityAType == (int)entityAType &&
                        entry.entityBType == (int)entityBType)
                        return entry.restitution;
                }
            }

            return 0f;
        }

        private static UVector2 GetBerryGravity()
        {
            GVector2 gravity = Game.gameConfiguration.berry.moveSpec.gravity;
            return new UVector2(gravity.x, gravity.y);
        }

        private static UVector2 GetBerryAirDrag(bool isThrown, float attackTime)
        {
            GVector2 airDrag = Game.gameConfiguration.berry.moveSpec.airDrag;
            UVector2 drag = new UVector2(airDrag.x, airDrag.y);

            if (isThrown)
                drag *= 1f + attackTime * Game.gameConfiguration.berry.thrownBerryAirDragMultiplier;

            return drag;
        }

        private static UVector2 GetBerryGroundDrag()
        {
            GVector2 groundDrag = Game.gameConfiguration.berry.moveSpec.groundDrag;
            return new UVector2(groundDrag.x, groundDrag.y);
        }

        private static UVector2 ClampBerryVelocity(UVector2 velocity, bool grounded)
        {
            GameConfigurationSerializer.MoveSpec moveSpec = Game.gameConfiguration.berry.moveSpec;

            float maxH = grounded ? moveSpec.maxGroundedVelocityH : moveSpec.maxAirVelocityH;
            float maxV = grounded ? moveSpec.maxGroundedVelocityV : moveSpec.maxAirVelocityV.y;
            float minV = grounded ? -moveSpec.maxGroundedVelocityV : moveSpec.maxAirVelocityV.x;

            velocity.x = UnityEngine.Mathf.Clamp(velocity.x, -maxH, maxH);
            velocity.y = UnityEngine.Mathf.Clamp(velocity.y, minV, maxV);

            return velocity;
        }

        private static UVector2 Hadamard(UVector2 a, UVector2 b)
        {
            return new UVector2(a.x * b.x, a.y * b.y);
        }

        private static UVector2 ToUnityVector(GVector2 vector)
        {
            return new UVector2(vector.x, vector.y);
        }

        private static bool IsBerryType(Entity.EntityType entityType)
        {
            return entityType == Entity.EntityType.Berry;
        }

        private static TraceHit TracePointAgainstBerryDeposit(
            UVector2 start,
            UVector2 delta,
            GRect rect)
        {
            UVector2 center = new UVector2(
                (rect.min.x + rect.max.x) * 0.5f,
                (rect.min.y + rect.max.y) * 0.5f);

            float distanceSq = Game.gameConfiguration.berry.throwInDistance;
            if (distanceSq <= 0f)
                return new TraceHit { Hit = false };

            UVector2 toStart = start - center;
            float c = UVector2.Dot(toStart, toStart) - distanceSq;

            if (c <= 0f)
            {
                UVector2 startNormal = toStart.sqrMagnitude > 0.0001f
                    ? toStart.normalized
                    : UVector2.up;

                return new TraceHit
                {
                    Hit = true,
                    Time = 0f,
                    Normal = startNormal
                };
            }

            float a = UVector2.Dot(delta, delta);
            if (a <= 0.0001f)
                return new TraceHit { Hit = false };

            float b = 2f * UVector2.Dot(toStart, delta);
            float discriminant = b * b - 4f * a * c;

            if (discriminant < 0f)
                return new TraceHit { Hit = false };

            float t = (-b - UnityEngine.Mathf.Sqrt(discriminant)) / (2f * a);
            if (t < 0f || t > 1f)
                return new TraceHit { Hit = false };

            UVector2 impact = start + delta * t;
            UVector2 normal = impact - center;

            return new TraceHit
            {
                Hit = true,
                Time = t,
                Normal = normal.sqrMagnitude > 0.0001f ? normal.normalized : UVector2.up
            };
        }

        private static TraceHit TracePointAgainstExpandedRect(
            UVector2 start,
            UVector2 delta,
            GRect rect,
            UVector2 expand)
        {
            float minX = rect.min.x - expand.x;
            float maxX = rect.max.x + expand.x;
            float minY = rect.min.y - expand.y;
            float maxY = rect.max.y + expand.y;

            float tEnter = 0f;
            float tExit = 1f;
            UVector2 normal = UVector2.zero;

            if (!ClipAxis(start.x, delta.x, minX, maxX, new UVector2(-1f, 0f), new UVector2(1f, 0f), ref tEnter, ref tExit, ref normal))
                return new TraceHit { Hit = false };

            if (!ClipAxis(start.y, delta.y, minY, maxY, new UVector2(0f, -1f), new UVector2(0f, 1f), ref tEnter, ref tExit, ref normal))
                return new TraceHit { Hit = false };

            if (tEnter < 0f || tEnter > 1f)
                return new TraceHit { Hit = false };

            return new TraceHit
            {
                Hit = true,
                Time = tEnter,
                Normal = normal
            };
        }

        private static bool ClipAxis(
            float start,
            float delta,
            float min,
            float max,
            UVector2 nearNormal,
            UVector2 farNormal,
            ref float tEnter,
            ref float tExit,
            ref UVector2 normal)
        {
            if (UnityEngine.Mathf.Abs(delta) < 0.0001f)
                return start >= min && start <= max;

            float invDelta = 1f / delta;
            float t1 = (min - start) * invDelta;
            float t2 = (max - start) * invDelta;

            UVector2 axisNormal = nearNormal;

            if (t1 > t2)
            {
                float temp = t1;
                t1 = t2;
                t2 = temp;
                axisNormal = farNormal;
            }

            if (t1 > tEnter)
            {
                tEnter = t1;
                normal = axisNormal;
            }

            if (t2 < tExit)
                tExit = t2;

            return tEnter <= tExit;
        }

        private static void DrawWorldLine(Camera camera, UVector2 worldA, UVector2 worldB, Color color, float thickness)
        {
            Vector3 screenA3 = camera.WorldToScreenPoint(new Vector3(worldA.x, worldA.y, 0f));
            Vector3 screenB3 = camera.WorldToScreenPoint(new Vector3(worldB.x, worldB.y, 0f));

            if (screenA3.z < 0f || screenB3.z < 0f)
                return;

            UVector2 screenA = new UVector2(screenA3.x, Screen.height - screenA3.y);
            UVector2 screenB = new UVector2(screenB3.x, Screen.height - screenB3.y);

            DrawScreenLine(screenA, screenB, color, thickness);
        }

        private static void DrawScreenLine(UVector2 pointA, UVector2 pointB, Color color, float thickness)
        {
            Color oldColor = GUI.color;
            Matrix4x4 oldMatrix = GUI.matrix;

            UVector2 delta = pointB - pointA;
            float angle = UnityEngine.Mathf.Atan2(delta.y, delta.x) * UnityEngine.Mathf.Rad2Deg;
            float length = delta.magnitude;

            GUI.color = color;
            GUIUtility.RotateAroundPivot(angle, pointA);
            GUI.DrawTexture(
                new URect(pointA.x, pointA.y - thickness * 0.5f, length, thickness),
                HitboxOverlayPlugin.WhiteTexture
            );

            GUI.matrix = oldMatrix;
            GUI.color = oldColor;
        }
    }
}
