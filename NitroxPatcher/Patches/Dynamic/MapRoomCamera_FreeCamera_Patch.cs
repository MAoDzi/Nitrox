using System.Reflection;
using NitroxClient.GameLogic;
using Nitrox.Model.DataStructures;

namespace NitroxPatcher.Patches.Dynamic;

/// <summary>
///     The pilot leaves a scanner room drone (or switches to another one): downgrade to a transient lock so the drone's last moves are
///     still shared and another player can take it.
/// </summary>
public sealed partial class MapRoomCamera_FreeCamera_Patch : NitroxPatch, IDynamicPatch
{
    private static readonly MethodInfo TARGET_METHOD = Reflect.Method((MapRoomCamera t) => t.FreeCamera(default(bool)));

    public static void Postfix(MapRoomCamera __instance)
    {
        if (__instance.TryGetNitroxId(out NitroxId droneId) && Resolve<SimulationOwnership>().HasExclusiveLock(droneId))
        {
            Resolve<SimulationOwnership>().RequestSimulationLock(droneId, SimulationLockType.TRANSIENT);
        }
    }
}
