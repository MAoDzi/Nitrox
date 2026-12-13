using System;
using Nitrox.Model.DataStructures;
using Nitrox.Model.DataStructures.Unity;
using Nitrox.Model.Packets;

namespace Nitrox.Model.Subnautica.Packets;

/// <summary>
///     A crashfish its owner simulates changed state (agitated, angry, attacking, inflating) or detonated, so other players' copies do the same.
/// </summary>
[Serializable]
public class CrashStateChanged : Packet
{
    /// <summary>
    ///     <see cref="State" /> of a crashfish that detonated.
    /// </summary>
    public const int DETONATED = -1;

    public NitroxId CrashId { get; }

    /// <summary>
    ///     The game's Crash.State, or <see cref="DETONATED" />.
    /// </summary>
    public int State { get; }

    /// <summary>
    ///     Where the owner's crashfish is: copies lag a little behind, and the damage of a detonation depends on its distance.
    /// </summary>
    public NitroxVector3 Position { get; }

    public CrashStateChanged(NitroxId crashId, int state, NitroxVector3 position)
    {
        CrashId = crashId;
        State = state;
        Position = position;
    }
}
