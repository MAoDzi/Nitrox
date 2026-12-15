using System.Reflection;
using NitroxClient.GameLogic;
using NitroxClient.GameLogic.Simulation;
using NitroxClient.MonoBehaviours;
using Nitrox.Model.DataStructures;

namespace NitroxPatcher.Patches.Dynamic;

/// <summary>
///     Switching to another drone while piloting takes that drone's exclusive lock first, as in <see cref="MapRoomScreen_OnHandClick_Patch" />.
///     The previous drone's lock is downgraded by <see cref="MapRoomCamera_FreeCamera_Patch" />.
/// </summary>
public sealed partial class MapRoomScreen_CycleCamera_Patch : NitroxPatch, IDynamicPatch
{
    private static readonly MethodInfo TARGET_METHOD = Reflect.Method((MapRoomScreen t) => t.CycleCamera(default(int)));
    private static bool skipPrefix;

    public static bool Prefix(MapRoomScreen __instance, int direction)
    {
        if (skipPrefix)
        {
            return true;
        }
        MapRoomCamera drone = MapRoomDrones.PeekCamera(__instance, direction, direction);
        if (!drone || drone == __instance.currentCamera || !drone.TryGetNitroxId(out NitroxId droneId) || Resolve<SimulationOwnership>().HasExclusiveLock(droneId))
        {
            return true;
        }

        Resolve<SimulationOwnership>().RequestSimulationLock(new LockRequest<CycleRequest>(droneId, SimulationLockType.EXCLUSIVE, ReceivedSimulationLockResponse, new CycleRequest(__instance, direction)));
        return false;
    }

    private static void ReceivedSimulationLockResponse(NitroxId droneId, bool lockAcquired, CycleRequest request)
    {
        if (!lockAcquired)
        {
            MapRoomDrones.ShowDroneInUse();
            return;
        }
        // Lock responses leave broadcasting to the requester: share the pilot's moves
        EntityPositionBroadcaster.WatchEntity(droneId);
        // The player may have stopped piloting meanwhile
        if (!request.Screen || !request.Screen.currentCamera)
        {
            Resolve<SimulationOwnership>().RequestSimulationLock(droneId, SimulationLockType.TRANSIENT);
            return;
        }
        skipPrefix = true;
        try
        {
            request.Screen.CycleCamera(request.Direction);
        }
        finally
        {
            skipPrefix = false;
        }
    }

    private sealed class CycleRequest(MapRoomScreen screen, int direction) : LockRequestContext
    {
        public MapRoomScreen Screen { get; } = screen;
        public int Direction { get; } = direction;
    }
}
