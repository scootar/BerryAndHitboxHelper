using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.Mono;
using GameLogic;
using GameLogic.Utility;
using HarmonyLib;
using LiquidBit.KillerQueenX;
using System.Collections.Generic;
using UnityEngine;
using GRect = GameLogic.Math.Rect;
using URect = UnityEngine.Rect;
using GVector2 = GameLogic.Math.Vector2;

namespace HitboxHelper
{
    [BepInPlugin("scootar.kqb.berryandhitboxhelper", "BerryAndHitboxHelper", "1.0.0")]
    public sealed class HitboxOverlayPlugin : BaseUnityPlugin
    {
        // Basic plugin contruction logic
        internal static ManualLogSource Log;
        internal static bool ShowHitboxes = false;
        internal static bool ShowBerryBounce = false;

        private void Awake()
        {
            Log = Logger;

            var harmony = new Harmony("scootar.kqb.berryandhitboxhelper");
            harmony.PatchAll(typeof(HitboxOverlayPlugin).Assembly);

            Logger.LogInfo("BerryAndHitboxHelper plugin loaded.");
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.P))
            {
                if (!RefreshLocalFeatureAvailability())
                {
                    ShowHitboxes = false;
                    HitboxOverlay.Clear();
                    Logger.LogInfo("Hitboxes are only available in local matches.");
                    return;
                }

                ShowHitboxes = !ShowHitboxes;
                Logger.LogInfo("Hitboxes " + (ShowHitboxes ? "ON" : "OFF"));
            }
            if (Input.GetKeyDown(KeyCode.T))
            {
                if (!RefreshLocalFeatureAvailability())
                {
                    ShowBerryBounce = false;
                    BerryTrajectories.Clear();
                    Logger.LogInfo("Berry trajectories are only available in local matches.");
                    return;
                }

                ShowBerryBounce = !ShowBerryBounce;
                Logger.LogInfo("Berry trajectories " + (ShowBerryBounce ? "ON" : "OFF"));
            }
        }

        // Hitbox overlay texture logic
        private static Texture2D _whiteTexture;

        private void OnGUI()
        {
            if (ShowHitboxes && RefreshLocalFeatureAvailability())
            {
                HitboxOverlay.Draw();
            }
            if (ShowBerryBounce && RefreshLocalFeatureAvailability())
            {
                BerryTrajectories.Draw();
            }
        }

        internal static bool RefreshLocalFeatureAvailability()
        {
            MatchClient currentClient = null;
            GameManager gameManager = null;
            bool clientIsLocal = false;
            bool clientMatchTypeIsLocal = false;
            bool gameManagerIsLocal = false;
            bool hasLocalSimulation = false;

            try
            {
                gameManager = GameManager.GMInstance;
                if (gameManager != null)
                {
                    currentClient = gameManager.currentClient;
                    gameManagerIsLocal = gameManager.isLocalMatch;
                    hasLocalSimulation = gameManager.localSim != null;
                }

                MatchManager matchManager = MatchManager.Instance;
                if (currentClient == null && matchManager != null)
                    currentClient = matchManager.currentClient;
            }
            catch
            {
                currentClient = null;
            }

            if (currentClient != null)
            {
                try
                {
                    clientIsLocal = currentClient.isLocalMatch;
                }
                catch
                {
                    clientIsLocal = false;
                }

                try
                {
                    clientMatchTypeIsLocal = currentClient.matchType == MatchType.Local;
                }
                catch
                {
                    clientMatchTypeIsLocal = false;
                }
            }

            bool isLocalMatch = gameManagerIsLocal || hasLocalSimulation || clientIsLocal || clientMatchTypeIsLocal;
            SetLocalFeatureAvailability(isLocalMatch);

            return isLocalMatch;
        }

        internal static void SetLocalFeatureAvailability(bool isLocalMatch)
        {
            BerryTrajectories.SetLocalGameActive(isLocalMatch);

            if (!isLocalMatch)
            {
                ShowHitboxes = false;
                ShowBerryBounce = false;
                HitboxOverlay.Clear();
                BerryTrajectories.Clear();
            }
        }

        internal static Texture2D WhiteTexture
        {
            get
            {
                if (_whiteTexture == null)
                {
                    _whiteTexture = new Texture2D(1, 1);
                    _whiteTexture.SetPixel(0, 0, Color.white);
                    _whiteTexture.Apply();
                }

                return _whiteTexture;
            }
        }
    }

    [HarmonyPatch(typeof(EntityInterpolator), "Interpolate")]
    internal static class HitboxOverlayPatch
    {
        private static void Postfix(
            EntityInterpolator __instance,
            EntityHistory entityHistory,
            Entity lerpedEntity,
            double renderingTime,
            bool __result)
        {
            if (!__result)
            {
                return;
            }
            if (lerpedEntity == null)
            {
                return;
            }
            if (lerpedEntity.isBerry || lerpedEntity.isThrownBerry)
            {
                BerryTrajectories.TrackEntity(lerpedEntity);
            }
            if (__instance.isLocalControlled)
            {
                BerryTrajectories.TrackLocalHeldBerryPreview(lerpedEntity);
            }
            if (!lerpedEntity.collides)
            {
                return;
            }
        }
    }

    [HarmonyPatch(typeof(MatchClient), "UpdateEntities")]
    internal static class MatchClientUpdateEntitesPatch
    {
        private static void Postfix(MatchClient __instance)
        {
            if (__instance == null)
            {
                HitboxOverlayPlugin.SetLocalFeatureAvailability(false);
                return;
            }

            bool isLocalMatch = __instance.isLocalMatch || __instance.matchType == MatchType.Local;
            HitboxOverlayPlugin.SetLocalFeatureAvailability(isLocalMatch);
            if (!isLocalMatch)
            {
                return;
            }

            if (__instance.gameLogic == null)
            {
                return;
            }

            GameState state = __instance.gameLogic.gameState;
            if (state == null || state.entities == null)
            {
                return;
            }

            for (int i = 0; i < state.entities.Length; i++)
            {
                Entity entity = state.entities[i];

                if (entity == null)
                {
                    continue;
                }
                if (!entity.inUse || !entity.collides)
                {
                    continue;
                }

                bool bouncesBerry = BerryTrajectories.CanBounceBerry(entity);
                bool stopsBerry = BerryTrajectories.CanStopBerry(entity);
                bool isWall = entity.isWall || entity.isWarp;

                Color color = GetEntityColor(entity);

                // Even if it's a wall that we don't want to draw, it needs to be passed into the overlay so that it 
                HitboxOverlay.SetHitbox(
                    entity.id,
                    entity.actorNr,
                    entity.entityType,
                    entity.colliderRect,
                    color,
                    bouncesBerry,
                    stopsBerry,
                    isWall,
                    entity.dP,
                    entity.mass
                );
            }
        }

        private static Color GetEntityColor(Entity entity)
        {
            if (entity.isPlayerEntity || entity.isRunner || entity.isWarrior || entity.isQueen)
                return Color.red;

            if (entity.isBerry)
                return Color.ghostWhite;

            return new Color(1f, 0.2f, 0.85f, 1f); // pink
        }
    }
    internal static class HitboxOverlay
    {
        private sealed class HitboxInfo
        {
            public uint EntityId;
            public int Actor;
            public Entity.EntityType EntityType;
            public GRect Rect;
            public float LastSeenTime;
            public Color Color;
            public bool BouncesBerry;
            public bool StopsBerry;
            public bool IsWall;
            public GVector2 Velocity;
            public float Mass;
        }

        internal struct HitboxSnapshot
        {
            public uint EntityId;
            public int Actor;
            public Entity.EntityType EntityType;
            public GRect Rect;
            public bool BouncesBerry;
            public bool StopsBerry;
            public bool IsWall;
            public GVector2 Velocity;
            public float Mass;
        }

        private static readonly Dictionary<uint, HitboxInfo> Hitboxes =
            new Dictionary<uint, HitboxInfo>();
        private const float StaleHitboxSeconds = 0.2f;

        public static void Clear()
        {
            Hitboxes.Clear();
        }

        public static List<HitboxSnapshot> GetHitboxSnapshots()
        {
            RemoveStaleHitboxes();

            List<HitboxSnapshot> snapshots = new List<HitboxSnapshot>();

            foreach (KeyValuePair<uint, HitboxInfo> pair in Hitboxes)
            {
                HitboxInfo hitbox = pair.Value;

                snapshots.Add(new HitboxSnapshot
                {
                    EntityId = hitbox.EntityId,
                    Actor = hitbox.Actor,
                    EntityType = hitbox.EntityType,
                    Rect = hitbox.Rect,
                    BouncesBerry = hitbox.BouncesBerry,
                    StopsBerry = hitbox.StopsBerry,
                    IsWall = hitbox.IsWall,
                    Velocity = hitbox.Velocity,
                    Mass = hitbox.Mass
                });
            }

            return snapshots;
        }

        public static void SetHitbox(
            uint entityId,
            int actor,
            Entity.EntityType entityType,
            GRect rect,
            Color color,
            bool bouncesBerry,
            bool stopsBerry,
            bool isWall,
            GVector2 velocity,
            float mass)
        {
            Hitboxes[entityId] = new HitboxInfo
            {
                EntityId = entityId,
                Actor = actor,
                EntityType = entityType,
                Rect = rect,
                LastSeenTime = Time.unscaledTime,
                Color = color,
                BouncesBerry = bouncesBerry,
                StopsBerry = stopsBerry,
                IsWall = isWall,
                Velocity = velocity,
                Mass = mass
            };
        }

        public static void Draw()
        {
            RemoveStaleHitboxes();

            Camera camera = Camera.main;
            if (camera == null)
                return;

            foreach (KeyValuePair<uint, HitboxInfo> pair in Hitboxes)
            {
                HitboxInfo hitbox = pair.Value;

                if (hitbox.IsWall)
                {
                    continue;
                }

                DrawGameRect(camera, hitbox.Rect, hitbox.Color);
            }
        }

        private static void RemoveStaleHitboxes()
        {
            List<uint> staleEntities = new List<uint>();

            foreach (KeyValuePair<uint, HitboxInfo> pair in Hitboxes)
            {
                if (Time.unscaledTime - pair.Value.LastSeenTime > StaleHitboxSeconds)
                    staleEntities.Add(pair.Key);
            }

            for (int i = 0; i < staleEntities.Count; i++)
            {
                Hitboxes.Remove(staleEntities[i]);
            }
        }

        private static void DrawGameRect(Camera camera, GRect gameRect, Color color)
        {
            Vector3 screenMin = camera.WorldToScreenPoint(
                new Vector3(gameRect.min.x, gameRect.min.y, 0f));

            Vector3 screenMax = camera.WorldToScreenPoint(
                new Vector3(gameRect.max.x, gameRect.max.y, 0f));

            if (screenMin.z < 0f || screenMax.z < 0f)
                return;

            float xMin = UnityEngine.Mathf.Min(screenMin.x, screenMax.x);
            float xMax = UnityEngine.Mathf.Max(screenMin.x, screenMax.x);

            float yMin = Screen.height - UnityEngine.Mathf.Max(screenMin.y, screenMax.y);
            float yMax = Screen.height - UnityEngine.Mathf.Min(screenMin.y, screenMax.y);

            URect rect = new URect(xMin, yMin, xMax - xMin, yMax - yMin);

            DrawBorder(rect, 2f, color);
        }

        private static void DrawBorder(URect rect, float thickness, Color color)
        {
            Color oldColor = GUI.color;
            GUI.color = color;

            GUI.DrawTexture(new URect(rect.xMin, rect.yMin, rect.width, thickness), HitboxOverlayPlugin.WhiteTexture);
            GUI.DrawTexture(new URect(rect.xMin, rect.yMax - thickness, rect.width, thickness), HitboxOverlayPlugin.WhiteTexture);
            GUI.DrawTexture(new URect(rect.xMin, rect.yMin, thickness, rect.height), HitboxOverlayPlugin.WhiteTexture);
            GUI.DrawTexture(new URect(rect.xMax - thickness, rect.yMin, thickness, rect.height), HitboxOverlayPlugin.WhiteTexture);

            GUI.color = oldColor;
        }
    }
}
