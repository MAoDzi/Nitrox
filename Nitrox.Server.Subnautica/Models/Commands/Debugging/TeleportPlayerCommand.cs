using System.ComponentModel;
using Nitrox.Model.DataStructures;
using Nitrox.Model.DataStructures.GameLogic;
using Nitrox.Model.DataStructures.Unity;
using Nitrox.Server.Subnautica.Models.Commands.Core;
using Nitrox.Server.Subnautica.Models.GameLogic;
using Nitrox.Server.Subnautica.Models.Packets.Core;

namespace Nitrox.Server.Subnautica.Models.Commands.Debugging;

/// <summary>
///     Diagnostic: moves a player to a position from the server console, to bring test players near what is being tested.
/// </summary>
[Alias("tpp")]
[RequiresPermission(Perms.MODERATOR)]
internal sealed class TeleportPlayerCommand(IPacketSender packetSender) : ICommandHandler<Player, int, int, int>
{
    private readonly IPacketSender packetSender = packetSender;

    [Description("Diagnostic: teleports a player to a position")]
    public async Task Execute(ICommandContext context, [Description("Player to teleport")] Player player, [Description("x coordinate")] int x, [Description("y coordinate")] int y,
                              [Description("z coordinate")] int z)
    {
        NitroxVector3 position = new(x, y, z);
        player.Teleport(position, Optional.Empty, packetSender);
        await context.ReplyAsync($"Teleported {player.Name} to {position}");
    }
}
