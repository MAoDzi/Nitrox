using Nitrox.Model.Subnautica.DataStructures.GameLogic;
using Nitrox.Model.Subnautica.DataStructures.GameLogic.Entities;
using Nitrox.Server.Subnautica.Models.GameLogic;
using Nitrox.Server.Subnautica.Models.GameLogic.Entities;
using Nitrox.Server.Subnautica.Models.Packets.Core;

namespace Nitrox.Server.Subnautica.Models.Packets.Processors;

/// <summary>
///     Sends a crashfish's state to the players who see its home: a resting crashfish stands in its home, and an attacking one never strays far.
/// </summary>
internal sealed class CrashStateChangedProcessor(PlayerManager playerManager, EntityRegistry entityRegistry) : IAuthPacketProcessor<CrashStateChanged>
{
    private readonly PlayerManager playerManager = playerManager;
    private readonly EntityRegistry entityRegistry = entityRegistry;

    public async Task Process(AuthProcessorContext context, CrashStateChanged packet)
    {
        if (!entityRegistry.TryGetEntityById(packet.CrashId, out Entity crash))
        {
            return;
        }
        Entity seen = crash.ParentId != null && entityRegistry.TryGetEntityById(crash.ParentId, out Entity home) ? home : crash;
        foreach (Player player in playerManager.GetConnectedPlayersExcept(context.Sender))
        {
            if (player.CanSee(seen))
            {
                await context.SendAsync(packet, player.SessionId);
            }
        }
    }
}
