using System;
using System.Collections.Generic;
using Oculus.Interaction.ComprehensiveSample;
using Oculus.Interaction.Locomotion;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace NorthStar
{
    /// <summary>
    /// FirstHand only. Reads what is happening in the game (teleports, drone building, snap zones, levers, coins,
    /// the drone fight, blaster shots, the two-hand door gesture, voice commands) and turns it into one context event
    /// for FirstHandDirector. Rules, highest priority first:
    ///   1 CTX_TELEPORT (teleportHoldSeconds after a teleport)           -> Wide
    ///   2 CTX_SCENE_ENTER (sceneEnterSeconds after a scene loads)       -> Wide
    ///   3 CTX_BUILD / CTX_TWO_HAND / CTX_GESTURE                        -> BothHands
    ///   4 CTX_PLACE / CTX_PRESS                                         -> Close
    ///   5 CTX_LEVER / CTX_COIN / CTX_DRONE_FIGHT / CTX_AIM / CTX_GRAB / CTX_POINT -> Hand
    ///   6 glide: skipped (no glider; the blimp is only in DevHub, outside the AI scenes)
    ///   7 CTX_VOICE                                                     -> Stabilized
    ///   8 IDLE -> Stabilized; after idleWideAfterSeconds of idle it alternates with Wide every idleAlternateSeconds
    ///     (the label stays IDLE)
    /// Tutorial prompts are skipped: PromptTutorialHandler keeps its prompt state private.
    /// </summary>
    public class GameContextEvents : MonoBehaviour
    {
        public enum Shot { Stabilized, Wide, BothHands, Close, Hand }

        [Header("Timing (seconds)")]
        [Tooltip("Set every frame from FirstHandDirector.reestablishSeconds.")]
        public float teleportHoldSeconds = 10f;
        public float sceneEnterSeconds = 8f;
        [Tooltip("Teleports this soon after a scene load are the scene placing the player: they count as CTX_SCENE_ENTER.")]
        public float sceneStartTeleportGrace = 2f;
        public float aimHoldSeconds = 2f;
        public float idleWideAfterSeconds = 15f;
        public float idleAlternateSeconds = 8f;
        [Tooltip("How often the game objects (snap zones, minigames, voice) are looked up again.")]
        public float refreshSeconds = 3f;

        float sceneLoadedAt = -999f, teleportAt = -999f, aimAt = -999f, idleSince = -1f, nextRefresh;
        PlayerLocomotor locomotor;
        readonly List<IsCompatibleSnapInteractorHeld> buildZones = new List<IsCompatibleSnapInteractorHeld>();
        readonly List<IsCompatibleSnapInteractorHeld> placeZones = new List<IsCompatibleSnapInteractorHeld>();
        GesturesWithinTriggerArea[] gestures = new GesturesWithinTriggerArea[0];
        DroneMiniGame[] droneGames = new DroneMiniGame[0];
        DroneVoiceController[] voices = new DroneVoiceController[0];
        Transform lastTarget;
        bool targetIsLever, targetIsCoin;

        void OnEnable()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
            BlasterProjectile.WhenAnyFire += OnAnyFire;
        }

        void OnDisable()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            BlasterProjectile.WhenAnyFire -= OnAnyFire;
            BindLocomotor(null);
        }

        void OnSceneLoaded(Scene s, LoadSceneMode m)
        {
            sceneLoadedAt = Time.time;
            nextRefresh = 0f;   // look the objects up again on the next Evaluate
        }

        void OnAnyFire(BlasterProjectile.Owner owner)
        {
            if (owner == BlasterProjectile.Owner.Player) aimAt = Time.time;
        }

        void OnLocomotion(LocomotionEvent e, Pose delta)
        {
            if (e.IsTeleport()) NotifyTeleport();
        }

        /// <summary>A teleport happened (locomotion event or a head jump). Ignored right after a scene load.</summary>
        public void NotifyTeleport()
        {
            if (Time.time - sceneLoadedAt < sceneStartTeleportGrace) return;
            teleportAt = Time.time;
        }

        void BindLocomotor(PlayerLocomotor l)
        {
            if (locomotor == l) return;
            if (locomotor != null) locomotor.WhenLocomotionEventHandled -= OnLocomotion;
            locomotor = l;
            if (locomotor != null) locomotor.WhenLocomotionEventHandled += OnLocomotion;
        }

        void Refresh()
        {
            BindLocomotor(FindAnyObjectByType<PlayerLocomotor>());

            buildZones.Clear(); placeZones.Clear();
            foreach (var z in FindObjectsByType<IsCompatibleSnapInteractorHeld>(FindObjectsSortMode.None))
                (z.GetComponent<BuildADroneSnapZone>() != null ? buildZones : placeZones).Add(z);
            gestures = FindObjectsByType<GesturesWithinTriggerArea>(FindObjectsSortMode.None);
            droneGames = FindObjectsByType<DroneMiniGame>(FindObjectsSortMode.None);
            voices = FindObjectsByType<DroneVoiceController>(FindObjectsSortMode.None);
        }

        /// <summary>
        /// Returns the context event label and the shot type for this frame.
        /// grabbing / anyPoke / anyRay come from HandInteractionState (the director may override them for testing);
        /// target is the object the hands are interacting with (HandInteractionState.TargetObject).
        /// </summary>
        public string Evaluate(int grabbing, bool anyPoke, bool anyRay, Transform target, bool forceTeleport, out Shot shot)
        {
            if (Time.unscaledTime >= nextRefresh)
            {
                Refresh();
                // look again sooner while the player rig (locomotor) is missing, e.g. just after a scene load
                nextRefresh = Time.unscaledTime + (locomotor == null ? 1f : refreshSeconds);
            }
            float now = Time.time;
            string ev = Pick(now, grabbing, anyPoke, anyRay, target, forceTeleport, out shot);

            if (ev != "IDLE") { idleSince = -1f; return ev; }
            if (idleSince < 0f) idleSince = now;
            float idle = now - idleSince - idleWideAfterSeconds;
            if (idle >= 0f && ((int)(idle / Mathf.Max(0.5f, idleAlternateSeconds))) % 2 == 0)
                shot = Shot.Wide;   // still labelled IDLE, so replay auto-save and ZoomDirector treat it as idle
            return ev;
        }

        string Pick(float now, int grabbing, bool anyPoke, bool anyRay, Transform target, bool forceTeleport, out Shot shot)
        {
            // 1-2: establishing shots
            shot = Shot.Wide;
            if (forceTeleport || now - teleportAt < teleportHoldSeconds) return "CTX_TELEPORT";
            if (now - sceneLoadedAt < sceneEnterSeconds) return "CTX_SCENE_ENTER";

            // 3: both hands
            shot = Shot.BothHands;
            if (AnyActive(buildZones)) return "CTX_BUILD";
            if (grabbing >= 2) return "CTX_TWO_HAND";
            if (GestureBothHands()) return "CTX_GESTURE";

            // 4: close work
            shot = Shot.Close;
            if (AnyActive(placeZones)) return "CTX_PLACE";
            if (anyPoke) return "CTX_PRESS";

            // 5: one hand
            shot = Shot.Hand;
            ClassifyTarget(target);
            if (grabbing >= 1 && targetIsLever) return "CTX_LEVER";
            if (grabbing >= 1 && targetIsCoin) return "CTX_COIN";
            if (DroneFightPlaying()) return "CTX_DRONE_FIGHT";
            if (now - aimAt < aimHoldSeconds) return "CTX_AIM";
            if (grabbing >= 1) return "CTX_GRAB";
            if (anyRay) return "CTX_POINT";

            // 7: voice
            shot = Shot.Stabilized;
            if (VoiceListening()) return "CTX_VOICE";

            // 8: idle
            return "IDLE";
        }

        void ClassifyTarget(Transform target)
        {
            if (target == lastTarget) return;
            lastTarget = target;
            targetIsLever = target != null && target.GetComponentInParent<FHLever>() != null;
            targetIsCoin = target != null && target.GetComponentInParent<CollectCoin>() != null;
        }

        static bool AnyActive(List<IsCompatibleSnapInteractorHeld> zones)
        {
            foreach (var z in zones) if (z != null && z.isActiveAndEnabled && z.Active) return true;
            return false;
        }

        bool GestureBothHands()
        {
            foreach (var g in gestures)
            {
                if (g == null || !g.isActiveAndEnabled) continue;
                try { if (g.LeftHandInZone && g.RightHandInZone) return true; }
                catch (Exception) { }   // an unassigned active state reference
            }
            return false;
        }

        bool DroneFightPlaying()
        {
            foreach (var d in droneGames) if (d != null && d.isActiveAndEnabled && d.IsPlaying) return true;
            return false;
        }

        bool VoiceListening()
        {
            foreach (var v in voices) if (v != null && v.isActiveAndEnabled && v.IsListening) return true;
            return false;
        }
    }
}
