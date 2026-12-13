using System.Reflection;
using NitroxClient.GameLogic;
using Nitrox.Model.DataStructures;

namespace NitroxPatcher.Patches.Dynamic;

/// <summary>
///     <see cref="Crash.Update" /> steers an attacking crashfish towards its target and inflates it once close. On copies, the owner's path and
///     state are replayed instead (see <see cref="CrashfishSync" />).
/// </summary>
public sealed partial class Crash_Update_Patch : NitroxPatch, IDynamicPatch
{
    private static readonly MethodInfo TARGET_METHOD = Reflect.Method((Crash t) => t.Update());

    public static bool Prefix(Crash __instance)
    {
        return !__instance.TryGetNitroxId(out NitroxId crashId) || Resolve<SimulationOwnership>().HasAnyLockType(crashId);
    }
}
