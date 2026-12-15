using System.Reflection;
using NitroxClient.GameLogic;

namespace NitroxPatcher.Patches.Dynamic;

public sealed partial class MapRoomScreen_OnHandHover_Patch : NitroxPatch, IDynamicPatch
{
    private static readonly MethodInfo TARGET_METHOD = Reflect.Method((MapRoomScreen t) => t.OnHandHover(default(GUIHand)));

    public static void Prefix(MapRoomScreen __instance) => MapRoomDrones.RefreshScreen(__instance);
}
