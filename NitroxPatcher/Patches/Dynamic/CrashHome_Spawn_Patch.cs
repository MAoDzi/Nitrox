using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using NitroxClient.GameLogic;
using NitroxClient.GameLogic.Spawning.Metadata;
using NitroxClient.MonoBehaviours;
using Nitrox.Model.DataStructures;
using Nitrox.Model.Subnautica.DataStructures.GameLogic;
using Nitrox.Model.Subnautica.DataStructures.GameLogic.Entities;
using Nitrox.Model.Subnautica.DataStructures.GameLogic.Entities.Metadata;
using UnityEngine;

namespace NitroxPatcher.Patches.Dynamic;

public sealed partial class CrashHome_Spawn_Patch : NitroxPatch, IDynamicPatch
{
    internal static readonly MethodInfo TARGET_METHOD = Reflect.Method((CrashHome t) => t.Spawn());

    public static bool Prefix(CrashHome __instance)
    {
        if (!__instance.TryGetNitroxId(out NitroxId crashHomeId) || !Resolve<SimulationOwnership>().HasAnyLockType(crashHomeId))
        {
            return false;
        }
        if (__instance.crash)
        {
            // A respawn scheduled while the home's crashfish was not loaded yet: it is there, so no second one
            __instance.spawnTime = -1f;
            Optional<EntityMetadata> metadata = Resolve<EntityMetadataManager>().Extract(__instance);
            if (metadata.HasValue)
            {
                Resolve<Entities>().BroadcastMetadataUpdate(crashHomeId, metadata.Value);
            }
            return false;
        }
        return true;
    }

    /*
     * this.spawnTime = -1f;
     * BroadcastFishCreated(gameObject);            [INSERTED LINE]
     * if (LargeWorldStreamer.main != null)
     */
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        return new CodeMatcher(instructions).MatchStartForward(new CodeMatch(OpCodes.Stfld, Reflect.Field((CrashHome t) => t.spawnTime)))
                                            .Advance(1)
                                            .InsertAndAdvance(new CodeInstruction(OpCodes.Ldloc_0))
                                            .InsertAndAdvance(new CodeInstruction(OpCodes.Call, Reflect.Method(() => BroadcastFishCreated(default))))
                                            .InstructionEnumeration();
    }

    public static void BroadcastFishCreated(GameObject crashFishObject)
    {
        if (!crashFishObject.TryGetComponentInParent(out CrashHome crashHome, true) ||
            !crashHome.TryGetNitroxId(out NitroxId crashHomeId) || !DayNightCycle.main)
        {
            return;
        }
        NitroxId crashFishId = NitroxEntity.GenerateNewId(crashFishObject);
        LargeWorldEntity largeWorldEntity = crashFishObject.GetComponent<LargeWorldEntity>();
        UniqueIdentifier uniqueIdentifier = crashFishObject.GetComponent<UniqueIdentifier>();

        // Broadcast the new CrashHome's metadata (spawnTime = -1)
        Optional<EntityMetadata> metadata = Resolve<EntityMetadataManager>().Extract(crashHome);
        if (metadata.HasValue)
        {
            Resolve<Entities>().BroadcastMetadataUpdate(crashHomeId, metadata.Value);
        }

        // Create the entity
        // Relative to its home, like every child entity: the server composes it with the home's transform
        WorldEntity crashFishEntity = new(crashFishObject.transform.ToLocalDto(), (int)largeWorldEntity.cellLevel, uniqueIdentifier.classId, false, crashFishId, TechType.Crash.ToDto(), null, crashHomeId, new List<Entity>());
        Resolve<Entities>().BroadcastEntitySpawnedByClient(crashFishEntity);
        Log.Debug($"[CrashSync] {crashFishId} grew at {crashFishObject.transform.position}, saved relative to its home {crashFishEntity.Transform.LocalPosition}");
    }
}
