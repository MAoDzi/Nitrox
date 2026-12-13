using System.Reflection;
using NitroxClient.Communication.Abstract;
using NitroxClient.GameLogic;
using Nitrox.Model.DataStructures;
using Nitrox.Model.Subnautica.Packets;

namespace NitroxPatcher.Patches.Dynamic;

/// <summary>
///     Broadcasts the state changes of the crashfish we simulate (agitated, angry, attacking, inflating), which copies replay (see <see cref="CrashfishSync" />).
/// </summary>
public sealed partial class Crash_OnState_Patch : NitroxPatch, IDynamicPatch
{
    private static readonly MethodInfo TARGET_METHOD = Reflect.Method((Crash t) => t.OnState(default, default));

    public static void Prefix(Crash __instance, out Crash.State __state)
    {
        __state = __instance.state;
    }

    public static void Postfix(Crash __instance, Crash.State __state)
    {
        if (__instance.state == __state || !__instance.TryGetNitroxId(out NitroxId crashId) || !Resolve<SimulationOwnership>().HasAnyLockType(crashId))
        {
            return;
        }
        Resolve<IPacketSender>().Send(new CrashStateChanged(crashId, (int)__instance.state, __instance.transform.position.ToDto()));
    }
}
