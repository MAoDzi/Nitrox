using System.Collections.Generic;
using System.Linq;
using NitroxClient.Communication.Abstract;
using NitroxClient.GameLogic;
using Nitrox.Model.Core;
using Nitrox.Model.DataStructures;
using Nitrox.Model.Packets;
using Nitrox.Model.Subnautica.DataStructures;
using Nitrox.Model.Subnautica.Packets;
using UnityEngine;
using static Nitrox.Model.Subnautica.Packets.EntityTransformUpdates;

namespace NitroxClient.MonoBehaviours;

public class EntityPositionBroadcaster : MonoBehaviour
{
    public static readonly float BROADCAST_INTERVAL = 0.25f;

    /// <summary>
    ///     Swimming creatures' states wait at most this long before being sent: corrections must arrive quickly, a burst of them must not
    ///     flood the network (only an entity's latest state is sent).
    /// </summary>
    private const float SWIM_SEND_INTERVAL = 0.1f;

    private static HashSet<NitroxId> watchingEntityIds = new();

    private static Dictionary<NitroxId, SplineTransformUpdate> splineUpdatesById = new();

    /// <summary>
    ///     Swimming creatures we simulate, each with the prediction other players make of it from the last state we sent.
    /// </summary>
    private static readonly Dictionary<NitroxId, OwnedSwimmer> swimmersById = new();

    private static readonly List<NitroxId> lostSwimmers = new();

    private IPacketSender packetSender;

    private float time;

    private float swimTime;

    public void Awake()
    {
        packetSender = NitroxServiceLocator.LocateService<IPacketSender>();
    }

    public void Update()
    {
        SyncClock.Sample();
        FishSyncStats.Tick(swimmersById.Count);
        CrashfishSync.DebugTick(this.Resolve<SimulationOwnership>(), this.Resolve<PlayerManager>());
        MapRoomDroneTest.Tick();
        CyclopsDockTest.Tick();

        swimTime += Time.deltaTime;
        if (splineUpdatesById.Count > 0 && swimTime >= (FishSyncStats.PredictionEnabled ? SWIM_SEND_INTERVAL : BROADCAST_INTERVAL))
        {
            swimTime = 0;
            SendSplineUpdates();
        }

        time += Time.deltaTime;

        // Only do on a specific cadence to avoid hammering server
        if (time >= BROADCAST_INTERVAL)
        {
            time = 0;

            if (watchingEntityIds.Count > 0)
            {
                Dictionary<NitroxId, GameObject> nonSplineEntitiesById = NitroxEntity.GetObjectsFrom(watchingEntityIds)
                                                                                     .Where(item => !item.Value.GetComponent<SwimBehaviour>() && 
                                                                                                    !item.Value.GetComponent<WalkBehaviour>())
                                                                                     .ToDictionary(item => item.Key, item => item.Value);
                
                List<EntityTransformUpdate> updates = BuildUpdates(nonSplineEntitiesById);

                if (updates.Count > 0)
                {
                    packetSender.Send(new EntityTransformUpdates(updates));
                }
            }
        }
    }

    /// <summary>
    ///     Compares each swimming creature we simulate with what other players predict of it, and sends its state when they drift apart.
    /// </summary>
    public void FixedUpdate()
    {
        if (swimmersById.Count == 0 || !SyncClock.TryGetBodyTime(out double now))
        {
            return;
        }
        float threshold = FishSyncStats.DriftThreshold;
        foreach (KeyValuePair<NitroxId, OwnedSwimmer> pair in swimmersById)
        {
            OwnedSwimmer swimmer = pair.Value;
            if (!swimmer.Spline || !watchingEntityIds.Contains(pair.Key))
            {
                lostSwimmers.Add(pair.Key);
                continue;
            }
            SwimPrediction prediction = swimmer.Prediction;
            if (!prediction.Valid)
            {
                continue;
            }
            prediction.AdvanceTo(now);
            Vector3 drift = swimmer.Body.position - prediction.PositionAt(now);
            if (drift.sqrMagnitude > threshold * threshold || swimmer.Body.isKinematic != prediction.Frozen || StoppedUnexpectedly(swimmer))
            {
                RecordSwimState(pair.Key, swimmer, false);
            }
        }
        foreach (NitroxId id in lostSwimmers)
        {
            swimmersById.Remove(id);
        }
        lostSwimmers.Clear();
    }

    /// <summary>
    ///     The AI stopped the creature (SplineFollowing.Idle) away from its destination, which the prediction cannot guess.
    /// </summary>
    private static bool StoppedUnexpectedly(OwnedSwimmer swimmer)
    {
        SwimPrediction prediction = swimmer.Prediction;
        float range = prediction.TargetRange * 2f;
        return prediction.Driving && !swimmer.Spline.driving && (prediction.Destination - swimmer.Body.position).sqrMagnitude > range * range;
    }

    private void SendSplineUpdates()
    {
        // Only send data for entities still simulated by the local player
        SimulationOwnership simulationOwnership = this.Resolve<SimulationOwnership>();
        List<EntityTransformUpdate> updates = new();
        foreach (SplineTransformUpdate update in splineUpdatesById.Values)
        {
            if (simulationOwnership.HasAnyLockType(update.Id))
            {
                updates.Add(update);
                FishSyncStats.Sent((update.Flags & SwimFlags.NewPath) != 0);
            }
        }
        splineUpdatesById.Clear();
        if (updates.Count > 0)
        {
            packetSender.Send(new EntityTransformUpdates(updates));
        }
    }

    private List<EntityTransformUpdate> BuildUpdates(Dictionary<NitroxId, GameObject> nonSplineEntitiesById)
    {
        List<EntityTransformUpdate> updates = new();

        foreach (KeyValuePair<NitroxId, GameObject> gameObjectWithId in nonSplineEntitiesById)
        {
            if (gameObjectWithId.Value)
            {
                updates.Add(new RawTransformUpdate(gameObjectWithId.Key, gameObjectWithId.Value.transform.position.ToDto(), gameObjectWithId.Value.transform.rotation.ToDto()));
            }
        }

        return updates;
    }

    public static void WatchEntity(NitroxId id)
    {
        watchingEntityIds.Add(id);

        // The game object may not exist at this very moment (due to being spawned in async). This is OK as we will
        // automatically start sending updates when we finally get it in the world. This behavior will also allow us
        // to resync or respawn entities while still have broadcasting enabled without doing anything extra.
        
        if (NitroxEntity.TryGetComponentFrom(id, out RemotelyControlled remotelyControlled))
        {
            Object.Destroy(remotelyControlled);
        }
    }

    /// <summary>
    ///     Whether this client sends position updates for the entity, for diagnostic snapshots.
    /// </summary>
    public static bool IsWatching(NitroxId id) => watchingEntityIds.Contains(id);

    public static void StopWatchingEntity(NitroxId id)
    {
        watchingEntityIds.Remove(id);
        swimmersById.Remove(id);
    }

    /// <summary>
    ///     The creature just started a new path: records its state so receivers replay the same path in step, and predicts it from now on.
    /// </summary>
    public static void RegisterSplineMovementChange(NitroxId id, SplineFollowing splineFollowing)
    {
        if (!watchingEntityIds.Contains(id))
        {
            return;
        }
        if (!swimmersById.TryGetValue(id, out OwnedSwimmer swimmer) || swimmer.Spline != splineFollowing)
        {
            swimmer = new OwnedSwimmer(splineFollowing);
            // Walkers stand on the ground, which the prediction knows nothing about: they only send their paths
            if (FishSyncStats.PredictionEnabled && !splineFollowing.GetComponent<WalkBehaviour>())
            {
                swimmersById[id] = swimmer;
            }
        }
        RecordSwimState(id, swimmer, true);
    }

    /// <summary>
    ///     Records the creature's whole motion state for the next send and restarts the prediction from it, as receivers will.
    /// </summary>
    private static void RecordSwimState(NitroxId id, OwnedSwimmer swimmer, bool newPath)
    {
        double ownerTime = SyncClock.TryGetBodyTime(out double bodyTime) ? bodyTime : 0; // 0 tells receivers the clock was not ready
        SplineTransformUpdate update = CaptureSwimState(id, swimmer.Spline, ownerTime, newPath);
        splineUpdatesById[id] = update;
        if (ownerTime > 0)
        {
            swimmer.Prediction.Reset(update, swimmer.Spline.gameObject);
        }
    }

    private static SplineTransformUpdate CaptureSwimState(NitroxId id, SplineFollowing spline, double ownerTime, bool newPath)
    {
        Rigidbody body = spline.useRigidbody;
        Locomotion locomotion = spline.locomotion;
        bool locomotionOn = locomotion && locomotion.isActiveAndEnabled;

        SwimFlags flags = SwimFlags.None;
        if (spline.driving && locomotionOn)
        {
            flags |= SwimFlags.Driving;
        }
        if (body.isKinematic)
        {
            flags |= SwimFlags.Frozen;
        }
        if (!locomotionOn)
        {
            flags |= SwimFlags.NoLocomotion;
        }
        if (newPath)
        {
            flags |= SwimFlags.NewPath;
        }

        // When the chased point moves next, and how much time its move covers (SplineFollowing.ManagedUpdate)
        float bodyGameTime = Time.inFixedTimeStep ? Time.fixedTime : Time.fixedTime + Time.fixedDeltaTime;
        float interval = CarrotInterval(spline);
        float carrotDelay = spline.respectLOD ? spline.nextUpdateTime - bodyGameTime : 0f;
        float carrotSinceLast = spline.respectLOD ? bodyGameTime - spline.lastUpdateTime : interval;

        return new SplineTransformUpdate(id, body.position.ToDto(), spline.transform.rotation.ToDto(), spline.targetPosition.ToDto(), spline.targetDirection.ToDto(),
                                         spline.medianSpeed, ownerTime, spline.sentinelTime, body.velocity.ToDto(), spline.p0.ToDto(), spline.v0.ToDto(),
                                         locomotion ? locomotion.acceleration.ToDto() : Vector3.zero.ToDto(), locomotion ? locomotion.maxVelocity : spline.medianSpeed,
                                         carrotDelay, carrotSinceLast, interval, flags);
    }

    /// <summary>
    ///     Time between two moves of the chased point: set by the level of detail (SplineFollowing.ManagedUpdate), but at most once per frame.
    /// </summary>
    private static float CarrotInterval(SplineFollowing spline)
    {
        float frame = Mathf.Max(Time.smoothDeltaTime, 0.005f);
        if (!spline.respectLOD || !spline.levelOfDetail)
        {
            return frame;
        }
        float frequency = spline.levelOfDetail.current switch
        {
            LODState.Full => 0.033333f,
            LODState.Medium => 0.2f,
            _ => 0.5f
        };
        return Mathf.Max(frequency, frame);
    }

    public static void RemoveEntityMovementControl(GameObject gameObject, NitroxId entityId)
    {
        if (gameObject.TryGetComponent(out RemotelyControlled remotelyControlled))
        {
            Destroy(remotelyControlled);
        }
        StopWatchingEntity(entityId);
    }

    private sealed class OwnedSwimmer
    {
        public readonly SplineFollowing Spline;
        public readonly Rigidbody Body;
        public readonly SwimPrediction Prediction = new();

        public OwnedSwimmer(SplineFollowing spline)
        {
            Spline = spline;
            Body = spline.useRigidbody;
        }
    }
}
