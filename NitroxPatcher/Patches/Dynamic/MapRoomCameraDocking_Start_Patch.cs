using System.Reflection;
using NitroxClient.GameLogic;

namespace NitroxPatcher.Patches.Dynamic;

/// <summary>
///     Spawns a scanner room's docked drones once, for the player who builds it, and shares them. See <see cref="MapRoomDrones" />.
/// </summary>
public sealed partial class MapRoomCameraDocking_Start_Patch : NitroxPatch, IDynamicPatch
{
    private static readonly MethodInfo TARGET_METHOD = Reflect.Method((MapRoomCameraDocking t) => t.Start());

    public static bool Prefix(MapRoomCameraDocking __instance) => __instance.deserialized || MapRoomDrones.ShouldSpawnDockedDrone(__instance);

    public static void Postfix(MapRoomCameraDocking __instance, bool __runOriginal)
    {
        if (__runOriginal && !__instance.deserialized && __instance.camera)
        {
            Resolve<Items>().Dropped(__instance.camera.gameObject, TechType.MapRoomCamera, true);
        }
    }
}
