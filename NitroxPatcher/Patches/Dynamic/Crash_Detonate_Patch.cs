using System.Reflection;
using NitroxClient.Communication.Abstract;
using NitroxClient.GameLogic;
using Nitrox.Model.DataStructures;
using Nitrox.Model.Subnautica.Packets;

namespace NitroxPatcher.Patches.Dynamic;

/// <summary>
///     The crashfish we simulate tells others it detonates, before its death is broadcast. A copy only detonates when told so: on its own, it
///     would explode at another time than the owner's, or after the owner's death removed it.
/// </summary>
public sealed partial class Crash_Detonate_Patch : NitroxPatch, IDynamicPatch
{
    private static readonly MethodInfo TARGET_METHOD = Reflect.Method((Crash t) => t.Detonate());

    public static bool Prefix(Crash __instance)
    {
        if (!__instance.TryGetNitroxId(out NitroxId crashId))
        {
            return true;
        }
        if (Resolve<SimulationOwnership>().HasAnyLockType(crashId))
        {
            Resolve<IPacketSender>().Send(new CrashStateChanged(crashId, CrashStateChanged.DETONATED, __instance.transform.position.ToDto()));
            return true;
        }
        return CrashfishSync.ReplayingDetonation;
    }
}
