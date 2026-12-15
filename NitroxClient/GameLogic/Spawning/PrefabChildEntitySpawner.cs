using System.Collections;
using System.Linq;
using Nitrox.Model.DataStructures;
using Nitrox.Model.Subnautica.DataStructures.GameLogic.Entities;
using NitroxClient.GameLogic.Spawning.Abstract;
using NitroxClient.MonoBehaviours;
using UnityEngine;

namespace NitroxClient.GameLogic.Spawning;

public class PrefabChildEntitySpawner : SyncEntitySpawner<PrefabChildEntity>
{
    // When we encounter a PrefabChildEntity, we need to assign the id to a prefab with the same class id and index.
    private readonly InstalledBatteryEntitySpawner installedBatterySpawner = new();

    protected override IEnumerator SpawnAsync(PrefabChildEntity entity, TaskResult<Optional<GameObject>> result)
    {
        if (!FindPrefab(entity) && TryGetAsInstalledBattery(entity, out InstalledBatteryEntity installedBattery))
        {
            yield return installedBatterySpawner.SpawnAsync(installedBattery, result);
            yield break;
        }
        SpawnSync(entity, result);
    }

    protected override bool SpawnSync(PrefabChildEntity entity, TaskResult<Optional<GameObject>> result)
    {
        PrefabIdentifier? prefab = FindPrefab(entity);

        if (prefab != null)
        {
            NitroxEntity.SetNewId(prefab.gameObject, entity.Id);
            result.Set(Optional.OfNullable(prefab.gameObject));
        }
        else if (TryGetAsInstalledBattery(entity, out _))
        {
            // Spawning the battery is asynchronous
            return false;
        }
        else
        {
            Log.Error($"Unable to find prefab for: {entity}");
            result.Set(Optional.Empty);
        }
        return true;
    }

    protected override bool SpawnsOwnChildren(PrefabChildEntity entity) => false;

    private static PrefabIdentifier? FindPrefab(PrefabChildEntity entity)
    {
        GameObject parent = NitroxEntity.RequireObjectFrom(entity.ParentId);
        return parent.GetAllComponentsInChildren<PrefabIdentifier>()
                     .Where(prefab => prefab.classId == entity.ClassId)
                     .ElementAtOrDefault(entity.ComponentIndex);
    }

    /// <summary>
    ///     Objects dropped in the world used to save their battery as a prefab child, which can't be found again: it is installed back into
    ///     the parent's first empty EnergyMixin that takes it.
    /// </summary>
    private static bool TryGetAsInstalledBattery(PrefabChildEntity entity, out InstalledBatteryEntity installedBattery)
    {
        installedBattery = null;
        if (!NitroxEntity.TryGetObjectFrom(entity.ParentId, out GameObject parent))
        {
            return false;
        }
        TechType batteryType = entity.TechType.ToUnity();
        EnergyMixin[] energyMixins = parent.GetAllComponentsInChildren<EnergyMixin>();
        for (int componentIndex = 0; componentIndex < energyMixins.Length; componentIndex++)
        {
            EnergyMixin energyMixin = energyMixins[componentIndex];
            if (energyMixin.compatibleBatteries.Contains(batteryType) && !energyMixin.batterySlot?.storedItem?.item)
            {
                installedBattery = new InstalledBatteryEntity(componentIndex, entity.Id, entity.TechType, entity.Metadata, entity.ParentId, []);
                return true;
            }
        }
        return false;
    }
}
