using System;
using Nitrox.Model.Packets;

namespace Nitrox.Model.Subnautica.Packets;

/// <summary>
///     Sent by the server's <c>snapshot</c> command: every client writes its view of the world to its logs folder under the same id.
/// </summary>
[Serializable]
public class DiagSnapshotRequest(string snapshotId) : Packet
{
    public string SnapshotId { get; } = snapshotId;
}
