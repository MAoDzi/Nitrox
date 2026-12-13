using System.Collections;
using Nitrox.Model.Core;
using Nitrox.Model.DataStructures;
using Nitrox.Model.Subnautica.DataStructures.GameLogic.Entities.Metadata;
using NitroxClient.GameLogic.Spawning.Metadata;
using NitroxClient.GameLogic.Spawning.Metadata.Processor;
using Nitrox.Model.Subnautica.DataStructures.GameLogic.Entities;
using UnityEngine;

namespace NitroxClient.GameLogic.Spawning.WorldEntities;

public class CrashEntitySpawner : IWorldEntitySpawner, IWorldEntitySyncSpawner
{
    public IEnumerator SpawnAsync(WorldEntity entity, Optional<GameObject> parent, EntityCell cellRoot, TaskResult<Optional<GameObject>> result)
    {
        if (!DefaultWorldEntitySpawner.TryGetCachedPrefab(out GameObject prefab, classId: entity.ClassId))
        {
            TaskResult<GameObject> prefabResult = new();
            yield return DefaultWorldEntitySpawner.RequestPrefab(entity.ClassId, prefabResult);
            if (!prefabResult.Get())
            {
                Log.Error($"Couldn't find a prefab for {nameof(WorldEntity)} of ClassId {entity.ClassId}");
                yield break;
            }
            prefab = prefabResult.Get();
        }

        GameObject gameObject = GameObjectExtensions.InstantiateWithId(prefab, entity.Id);
        if (!VerifyCanSpawnOrError(entity, gameObject, parent.Value, out Crash crash, out CrashHome crashHome))
        {
            yield break;
        }
        SetupObject(entity, crash, crashHome);

        result.Set(gameObject);
    }

    public bool SpawnsOwnChildren() => false;

    public bool SpawnSync(WorldEntity entity, Optional<GameObject> parent, EntityCell cellRoot, TaskResult<Optional<GameObject>> result)
    {
        if (!DefaultWorldEntitySpawner.TryGetCachedPrefab(out GameObject prefab, classId: entity.ClassId))
        {
            return false;
        }

        GameObject gameObject = GameObjectExtensions.InstantiateWithId(prefab, entity.Id);
        if (!VerifyCanSpawnOrError(entity, gameObject, parent.Value, out Crash crash, out CrashHome crashHome))
        {
            return true;
        }
        SetupObject(entity, crash, crashHome);

        result.Set(gameObject);
        return true;
    }

    private static bool VerifyCanSpawnOrError(WorldEntity entity, GameObject prefabObject, GameObject parentObject, out Crash crash, out CrashHome crashHome)
    {
        if (!prefabObject.TryGetComponent(out crash))
        {
            Log.Error($"Couldn't find component {nameof(Crash)} on prefab with ClassId: {entity.ClassId}");
            crashHome = null;
            return false;
        }
        if (parentObject && parentObject.TryGetComponent(out crashHome))
        {
            return true;
        }

        crashHome = null;
        Log.Error($"Couldn't find a valid parent for {entity}");
        return false;
    }

    private static void SetupObject(WorldEntity worldEntity, Crash crash, CrashHome crashHome)
    {
        // Like CrashHome.Spawn: the crashfish's transform is relative to its home
        Transform crashTransform = crash.transform;
        Vector3 position = worldEntity.Transform.LocalPosition.ToUnity();
        Quaternion rotation = worldEntity.Transform.LocalRotation.ToUnity();
        crashTransform.SetParent(crashHome.transform, false);
        if (IsSavedInWorldSpace(position, crashHome.transform.position))
        {
            crashTransform.SetPositionAndRotation(position, rotation);
        }
        else
        {
            crashTransform.localPosition = position;
            crashTransform.localRotation = rotation;
        }
        crashTransform.localScale = worldEntity.Transform.LocalScale.ToUnity();
        crashHome.crash = crash;
        CancelPendingRespawn(crashHome);
        CrashHomeMetadataProcessor.UpdateCrashHomeOpen(crashHome);
        LargeWorldStreamer.main.MakeEntityTransient(crash.gameObject);
        Log.Debug($"[CrashSync] {worldEntity.Id} spawned at {crashTransform.position} (saved {position}, home at {crashHome.transform.position})");
    }

    /// <summary>
    ///     A home loaded before its crashfish believes it died and schedules a new one in 20 minutes, which then made a second crashfish
    ///     in the same home. Its crashfish being there, nothing is pending, as when the game spawns one.
    /// </summary>
    private static void CancelPendingRespawn(CrashHome crashHome)
    {
        if (crashHome.spawnTime < 0f)
        {
            return;
        }
        crashHome.spawnTime = -1f;
        if (crashHome.TryGetNitroxId(out NitroxId crashHomeId) && NitroxServiceLocator.LocateService<SimulationOwnership>().HasAnyLockType(crashHomeId))
        {
            Optional<EntityMetadata> metadata = NitroxServiceLocator.LocateService<EntityMetadataManager>().Extract(crashHome);
            if (metadata.HasValue)
            {
                NitroxServiceLocator.LocateService<Entities>().BroadcastMetadataUpdate(crashHomeId, metadata.Value);
            }
        }
    }

    /// <summary>
    ///     Crashfish used to be saved with their world position. A crashfish never strays far from its home: a position closer to the home's
    ///     world position than to the home itself is one of those.
    /// </summary>
    private static bool IsSavedInWorldSpace(Vector3 savedPosition, Vector3 homePosition)
    {
        return (savedPosition - homePosition).sqrMagnitude < savedPosition.sqrMagnitude;
    }
}
