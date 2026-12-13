using System;
using System.Collections.Generic;
using System.Linq;
using Nitrox.Model.DataStructures;
using Nitrox.Model.Subnautica.Packets;
using NitroxClient.MonoBehaviours;
using UnityEngine;

namespace NitroxClient.GameLogic;

/// <summary>
///     Replays on our copy of a crashfish what its owner's did. A crashfish rests, kinematic, inside its home until its owner's AI makes it
///     agitated, angry, then attack (<see cref="Crash.AttackLastTarget" />): only then does it leave its home and swim, before it inflates and
///     detonates. Copies run none of that AI, so without this they stayed shut in their homes while the owner's attacked and exploded.
/// </summary>
public static class CrashfishSync
{
    /// <summary>
    ///     True while our copy replays its owner's detonation, the only time a copy may detonate (see Crash_Detonate_Patch). Its death is the
    ///     owner's, which the owner already broadcast.
    /// </summary>
    public static bool ReplayingDetonation { get; private set; }

    public static void ApplyOwnerState(Crash crash, int state, Vector3 ownerPosition)
    {
        Log.Info($"[CrashSync] {crash.name} at {crash.transform.position}: {(state == CrashStateChanged.DETONATED ? "detonates" : ((Crash.State)state).ToString())}, as its owner's");
        if (state == CrashStateChanged.DETONATED)
        {
            // Explosion effects and damage around our copy: that is how our own player gets hurt, as with any creature's attack
            float healthBefore = Player.main ? Player.main.liveMixin.health : 0;
            // Explodes where the owner's did, as the damage falls off with the distance
            crash.transform.position = ownerPosition;
            ReplayingDetonation = true;
            try
            {
                crash.Detonate();
            }
            finally
            {
                ReplayingDetonation = false;
            }
            if (Player.main)
            {
                Log.Info($"[CrashSync] {Vector3.Distance(Player.main.transform.position, crash.transform.position):0.0} m from our player, whose health went {healthBefore:0} -> {Player.main.liveMixin.health:0}");
            }
            return;
        }

        Crash.State newState = (Crash.State)state;
        switch (newState)
        {
            case Crash.State.Attacking:
                // Leaves its home: turns dynamic so it can follow the owner's path, plays the attack animation and sound
                crash.AttackLastTarget();
                break;
            case Crash.State.Inflating:
                // Sound and animation. The detonation it schedules waits for the owner's.
                crash.Inflate();
                break;
            default:
                crash.OnState(newState, true);
                break;
        }
    }

    private static readonly bool debugEnabled = Environment.GetEnvironmentVariable("NITROX_CRASH_DEBUG") == "1";
    private static readonly bool seekEnabled = debugEnabled && Environment.GetEnvironmentVariable("NITROX_CRASH_SEEK") == "1";
    private static readonly HashSet<NitroxId> soughtCrashes = [];
    private static float nextDebugTime;
    private static Vector3? swimCenter;

    /// <summary>
    ///     Diagnostic (NITROX_CRASH_DEBUG=1): every 2 s, the crashfish near a player, with what drives their AI.
    /// </summary>
    public static void DebugTick(SimulationOwnership simulationOwnership, PlayerManager playerManager)
    {
        if (!debugEnabled || !Player.main)
        {
            return;
        }
        if (swimCenter.HasValue)
        {
            SwimAround(swimCenter.Value);
        }
        if (Time.time < nextDebugTime)
        {
            return;
        }
        nextDebugTime = Time.time + 2f;
        RemotePlayer[] remotePlayers = playerManager.GetAll().ToArray();
        foreach (Crash crash in UnityEngine.Object.FindObjectsOfType<Crash>())
        {
            Vector3 position = crash.transform.position;
            float localDistance = Vector3.Distance(Player.main.transform.position, position);
            float remoteDistance = remotePlayers.Length > 0 ? remotePlayers.Min(r => r.Body ? Vector3.Distance(r.Body.transform.position, position) : float.MaxValue) : float.MaxValue;
            if (Mathf.Min(localDistance, remoteDistance) > 20f)
            {
                continue;
            }
            bool owned = crash.TryGetNitroxId(out NitroxId id) && simulationOwnership.HasAnyLockType(id);
            Creature creature = crash.GetComponent<Creature>();
            AggressiveWhenSeeTarget aggressive = crash.GetComponent<AggressiveWhenSeeTarget>();
            LastTarget lastTarget = crash.GetComponent<LastTarget>();
            string aggressiveText = aggressive ? $"{aggressive.enabled}/{aggressive.targetType}/{aggressive.maxRangeScalar}" : "none";
            string targetText = lastTarget && lastTarget.target ? lastTarget.target.name : "-";
            string remoteText = string.Join(",", remotePlayers.Select(r => $"{r.PlayerName}:{r.CanBeAttacked()}/{(r.EscapePod ? "pod" : "-")}"));
            Log.Info($"[CrashDebug] {id} owned={owned} state={crash.state} aggression={(creature ? creature.Aggression.Value : -1):0.00} target={targetText} aggressiveComp={aggressiveText} kinematic={crash.useRigidbody.isKinematic} local={localDistance:0.0}m canBeAttacked={Player.main.CanBeAttacked()} escapePod={Player.main.escapePod.value} remote={remoteDistance:0.0}m remoteAttackable={remoteText}");
            if (creature)
            {
                Vector3 eyes = creature.eyesOnTop ? crash.transform.up : crash.transform.forward;
                Vector3 toPlayer = (Player.main.transform.position - position).normalized;
                bool terrainBetween = Physics.Linecast(position, Player.main.transform.position, out RaycastHit hit, Voxeland.GetTerrainLayerMask());
                string hitText = terrainBetween ? $"{hit.collider.name} (parent {(hit.collider.transform.parent ? hit.collider.transform.parent.name : "-")}) at {hit.distance:0.00} m, normal {hit.normal}" : "-";
                bool buried = Physics.CheckSphere(position, 0.1f, Voxeland.GetTerrainLayerMask());
                IEcoTarget found = aggressive && EcoRegionManager.main != null ? EcoRegionManager.main.FindNearestTarget(aggressive.targetType, position, null, aggressive.maxSearchRings) : null;
                Log.Info($"[CrashDebug]   eyes={creature.hasEyes} onTop={creature.eyesOnTop} fov={creature.eyeFOV:0.00} dotToOurPlayer={Vector3.Dot(eyes, toPlayer):0.00} terrainBetween={terrainBetween} hit={hitText} buried={buried} backfaces={Physics.queriesHitBackfaces} rotation={crash.transform.rotation.eulerAngles} nearestTarget={(found != null ? $"{found.GetName()} at {Vector3.Distance(found.GetPosition(), position):0.0}m" : "none")} canSeeOurPlayer={creature.GetCanSeeObject(Player.main.gameObject)}");
                if (seekEnabled && localDistance < 20f && id != null && !creature.GetCanSeeObject(Player.main.gameObject) && soughtCrashes.Add(id) && TryFindClearView(creature, out Vector3 clearPoint))
                {
                    // Test helper: moves our player where this crashfish can see it, as players placed blindly end up behind rocks
                    Log.Info($"[CrashDebug]   moving our player to {clearPoint}, {Vector3.Distance(clearPoint, position):0.0} m from the crashfish, in its view");
                    Player.main.SetPosition(clearPoint);
                    swimCenter = clearPoint;
                }
                else if (swimCenter.HasValue && localDistance > 25f)
                {
                    swimCenter = null;
                }
            }
        }
    }

    private static bool TryFindClearView(Creature creature, out Vector3 point)
    {
        Vector3 origin = creature.transform.position;
        Vector3 eyes = creature.eyesOnTop ? creature.transform.up : creature.transform.forward;
        int terrain = Voxeland.GetTerrainLayerMask();
        foreach (float radius in new[] { 5f, 7f, 9f })
        {
            for (int i = 0; i < 64; i++)
            {
                // Directions spread over the sphere, best aligned with the crashfish's eyes first
                float y = 1f - (i + 0.5f) / 64f * 2f;
                float ring = Mathf.Sqrt(1f - y * y);
                float angle = i * 2.39996f;
                Vector3 direction = Quaternion.FromToRotation(Vector3.up, eyes) * new Vector3(Mathf.Cos(angle) * ring, y, Mathf.Sin(angle) * ring);
                point = origin + direction * radius;
                if (point.y < -1f && (Mathf.Approximately(creature.eyeFOV, -1f) || Vector3.Dot(direction, eyes) >= creature.eyeFOV) &&
                    !Physics.Linecast(origin, point, terrain) && !Physics.Linecast(point, origin, terrain) && !Physics.CheckSphere(point, 1f, terrain))
                {
                    return true;
                }
            }
        }
        point = default;
        return false;
    }

    /// <summary>
    ///     Test helper: our player swims slowly in a 1 m circle, as crashfish ignore targets that do not move.
    /// </summary>
    private static void SwimAround(Vector3 center)
    {
        if ((Player.main.transform.position - center).sqrMagnitude > 9f)
        {
            // Teleported away by the test: stop
            swimCenter = null;
            return;
        }
        float angle = Time.time * 1.5f;
        Vector3 target = center + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));
        Vector3 velocity = new Vector3(-Mathf.Sin(angle), 0, Mathf.Cos(angle)) * 1.5f;
        Player.main.SetPosition(target);
        if (Player.main.rigidBody)
        {
            Player.main.rigidBody.velocity = velocity;
        }
    }
}
