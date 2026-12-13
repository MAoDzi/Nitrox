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

    private static HashSet<NitroxId> watchingEntityIds = new();

    private static Dictionary<NitroxId, SplineTransformUpdate> splineUpdatesById = new();

    private IPacketSender packetSender;

    private float time;

    public void Awake()
    {
        packetSender = NitroxServiceLocator.LocateService<IPacketSender>();
    }

    public void Update()
    {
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

        // Only send data for entities still simulated by the local player
        updates.AddRange(splineUpdatesById.Values.Where(
            splineUpdate => this.Resolve<SimulationOwnership>().HasAnyLockType(splineUpdate.Id)
        ));
        
        splineUpdatesById.Clear();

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
    }

    private static TimeManager timeManager;

    /// <summary>
    ///     Records the path the creature just started: its start point (p0, where it stood when the path was computed), its orientation,
    ///     its destination, its speed, the progress of the point it chases and the shared time, so receivers can replay the same path in step.
    /// </summary>
    public static void RegisterSplineMovementChange(NitroxId id, SplineFollowing splineFollowing)
    {
        if (watchingEntityIds.Contains(id))
        {
            timeManager ??= NitroxServiceLocator.LocateService<TimeManager>();
            float sentinelTime = splineFollowing.sentinelTime;
            if (splineFollowing.respectLOD)
            {
                // The game's next step covers all the time since its previous one: after a pause, the carrot leaps ahead.
                // Receivers only know about the time after this instant, so the time before it is counted here.
                sentinelTime = RemotelyControlled.StepSentinel(splineFollowing, sentinelTime, Mathf.Max(0f, Time.time - splineFollowing.lastUpdateTime));
            }
            splineUpdatesById[id] = new(id, splineFollowing.p0.ToDto(), splineFollowing.transform.rotation.ToDto(), splineFollowing.targetPosition.ToDto(),
                                        splineFollowing.targetDirection.ToDto(), splineFollowing.medianSpeed, timeManager.RealTimeElapsed, sentinelTime,
                                        splineFollowing.useRigidbody.velocity.ToDto());
        }
    }

    public static void RemoveEntityMovementControl(GameObject gameObject, NitroxId entityId)
    {
        if (gameObject.TryGetComponent(out RemotelyControlled remotelyControlled))
        {
            Destroy(remotelyControlled);
        }
        StopWatchingEntity(entityId);
    }
}
