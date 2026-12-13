using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Nitrox.Model.DataStructures;
using Nitrox.Model.DataStructures.GameLogic;
using Nitrox.Model.DataStructures.Unity;
using Nitrox.Model.Networking;
using Nitrox.Model.Subnautica.DataStructures.GameLogic;
using Nitrox.Model.Subnautica.DataStructures.GameLogic.Entities;
using Nitrox.Server.Subnautica.Models.Commands.Core;
using Nitrox.Server.Subnautica.Models.GameLogic;
using Nitrox.Server.Subnautica.Models.GameLogic.Entities;

namespace Nitrox.Server.Subnautica.Models.Commands.Debugging;

/// <summary>
///     Diagnostic: writes the server's view of the world to the logs folder and asks every connected client to write its own view under the
///     same id, so the files can be compared (see tools/diag/compare_snapshots.py).
/// </summary>
[RequiresPermission(Perms.ADMIN)]
[Description("Diagnostic: saves the world state of the server and of every connected player to their logs folder, for comparison")]
internal sealed class SnapshotCommand(EntityRegistry entityRegistry, PlayerManager playerManager, SimulationOwnershipData simulationOwnershipData) : ICommandHandler
{
    private readonly EntityRegistry entityRegistry = entityRegistry;
    private readonly PlayerManager playerManager = playerManager;
    private readonly SimulationOwnershipData simulationOwnershipData = simulationOwnershipData;

    public async Task Execute(ICommandContext context)
    {
        string snapshotId = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        PacketTrace.Note($"snapshot {snapshotId} requested");
        string path = WriteServerSnapshot(snapshotId);
        await context.SendToAllAsync(new DiagSnapshotRequest(snapshotId));
        await context.ReplyAsync($"Snapshot {snapshotId}: server state saved to {path}. Connected players are saving theirs.");
    }

    private string WriteServerSnapshot(string snapshotId)
    {
        string directory = NitroxDirectory.LogsPath;
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"snapshot-{snapshotId}-server.tsv");

        List<Player> connectedPlayers = playerManager.GetConnectedPlayers();
        List<Entity> entities = entityRegistry.GetAllEntities();
        List<KeyValuePair<NitroxId, SimulationOwnershipData.PlayerLock>> locks = simulationOwnershipData.GetAllLocks();

        using StreamWriter writer = new(path, false, new UTF8Encoding(false));
        writer.WriteLine($"# snapshot\t{snapshotId}\tside=server\tutc={DateTime.UtcNow:O}");
        writer.WriteLine("kind\tid\tname_or_type\ttech_type\tparent_id\tx\ty\tz\textra");

        foreach (Player player in playerManager.GetAllPlayers())
        {
            bool connected = connectedPlayers.Contains(player);
            string subRoot = player.SubRootId.HasValue ? player.SubRootId.Value.ToString() : "-";
            writer.WriteLine(Row("player", player.GameObjectId?.ToString(), player.Name, "-", subRoot, player.Position,
                                 $"session={player.SessionId} connected={connected} perms={player.Permissions}"));
        }

        foreach (Entity entity in entities)
        {
            NitroxVector3? position = null;
            string extra = "";
            if (entity is WorldEntity worldEntity)
            {
                try
                {
                    position = worldEntity.Transform?.Position;
                }
                catch (Exception)
                {
                    // Broken parent chain: leave the position empty rather than failing the whole snapshot.
                }
                extra = $"level={worldEntity.Level} class={worldEntity.ClassId}";
            }
            extra = $"{extra} children={entity.ChildEntities?.Count ?? 0}".Trim();
            writer.WriteLine(Row("entity", entity.Id?.ToString(), entity.GetType().Name, entity.TechType?.Name ?? "-", entity.ParentId?.ToString() ?? "-", position, extra));
        }

        foreach (KeyValuePair<NitroxId, SimulationOwnershipData.PlayerLock> pair in locks)
        {
            writer.WriteLine(Row("lock", pair.Key.ToString(), pair.Value.Player.Name, "-", "-", null, $"lock={pair.Value.LockType}"));
        }

        writer.WriteLine($"# end\tplayers={playerManager.GetAllPlayers().Count()}\tentities={entities.Count}\tlocks={locks.Count}");
        return path;
    }

    private static string Row(string kind, string? id, string name, string techType, string parentId, NitroxVector3? position, string extra)
    {
        string x = "", y = "", z = "";
        if (position.HasValue)
        {
            x = position.Value.X.ToString("0.###", CultureInfo.InvariantCulture);
            y = position.Value.Y.ToString("0.###", CultureInfo.InvariantCulture);
            z = position.Value.Z.ToString("0.###", CultureInfo.InvariantCulture);
        }
        return string.Join("\t", kind, id ?? "-", Clean(name), Clean(techType), parentId, x, y, z, Clean(extra));
    }

    private static string Clean(string? text) => string.IsNullOrEmpty(text) ? "-" : text!.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
}
