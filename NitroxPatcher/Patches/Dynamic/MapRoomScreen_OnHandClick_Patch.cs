using System.Reflection;
using NitroxClient.GameLogic;
using NitroxClient.GameLogic.Simulation;
using NitroxClient.MonoBehaviours;
using Nitrox.Model.DataStructures;

namespace NitroxPatcher.Patches.Dynamic;

/// <summary>
///     Piloting a scanner room drone takes its exclusive lock, like a vehicle: the pilot's movements are shared and nobody else can
///     take it at the same time.
/// </summary>
public sealed partial class MapRoomScreen_OnHandClick_Patch : NitroxPatch, IDynamicPatch
{
    private static readonly MethodInfo TARGET_METHOD = Reflect.Method((MapRoomScreen t) => t.OnHandClick(default(GUIHand)));
    private static bool skipPrefix;

    public static bool Prefix(MapRoomScreen __instance, GUIHand guiHand)
    {
        if (skipPrefix)
        {
            return true;
        }
        MapRoomDrones.RefreshScreen(__instance);
        if (__instance.currentIndex == -1)
        {
            return true;
        }

        MapRoomCamera drone = MapRoomDrones.PeekCamera(__instance, 0, 1);
        if (!drone || !drone.TryGetNitroxId(out NitroxId droneId) || Resolve<SimulationOwnership>().HasExclusiveLock(droneId))
        {
            return true;
        }

        HandInteraction<MapRoomScreen> context = new(__instance, guiHand);
        Resolve<SimulationOwnership>().RequestSimulationLock(new LockRequest<HandInteraction<MapRoomScreen>>(droneId, SimulationLockType.EXCLUSIVE, ReceivedSimulationLockResponse, context));
        return false;
    }

    private static void ReceivedSimulationLockResponse(NitroxId droneId, bool lockAcquired, HandInteraction<MapRoomScreen> context)
    {
        if (!lockAcquired)
        {
            MapRoomDrones.ShowDroneInUse();
            return;
        }
        // Lock responses leave broadcasting to the requester: share the pilot's moves
        EntityPositionBroadcaster.WatchEntity(droneId);
        if (!context.Target)
        {
            return;
        }
        skipPrefix = true;
        try
        {
            context.Target.OnHandClick(context.GuiHand);
        }
        finally
        {
            skipPrefix = false;
        }
    }
}
