using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Nitrox.Model.DataStructures;
using Nitrox.Model.Helper;
using Nitrox.Model.Networking;
using Nitrox.Model.Subnautica.Packets;
using NitroxClient.Communication.Packets.Processors.Core;
using NitroxClient.GameLogic;
using NitroxClient.MonoBehaviours;
using UnityEngine;

namespace NitroxClient.Communication.Packets.Processors;

/// <summary>
///     Diagnostic: writes this client's view of the world (itself, the other players, every Nitrox entity it knows and the simulation
///     locks it believes it holds) so it can be compared with the server's and the other clients' snapshots.
/// </summary>
internal sealed class DiagSnapshotRequestProcessor(LocalPlayer localPlayer, PlayerManager playerManager, SimulationOwnership simulationOwnership)
    : IClientPacketProcessor<DiagSnapshotRequest>
{
    private readonly LocalPlayer localPlayer = localPlayer;
    private readonly PlayerManager playerManager = playerManager;
    private readonly SimulationOwnership simulationOwnership = simulationOwnership;

    public Task Process(ClientProcessorContext context, DiagSnapshotRequest packet)
    {
        try
        {
            PacketTrace.Note($"snapshot {packet.SnapshotId} taken");
            string path = WriteSnapshot(packet.SnapshotId);
            Log.Info($"[Diag] Snapshot {packet.SnapshotId} saved to {path}");
            Log.InGame($"Snapshot {packet.SnapshotId} saved");
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"[Diag] Failed to save snapshot {packet.SnapshotId}");
        }
        return Task.CompletedTask;
    }

    private string WriteSnapshot(string snapshotId)
    {
        string playerName = localPlayer.PlayerName ?? "unknown";
        string directory = NitroxDirectory.LogsPath;
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"snapshot-{snapshotId}-client-{SafeFileName(playerName)}-{System.Diagnostics.Process.GetCurrentProcess().Id}.tsv");

        using StreamWriter writer = new(path, false, new UTF8Encoding(false));
        writer.WriteLine($"# snapshot\t{snapshotId}\tside=client\tplayer={playerName}\tutc={DateTime.UtcNow:O}");
        writer.WriteLine("kind\tid\tname_or_type\ttech_type\tparent_id\tx\ty\tz\textra");

        // The local player.
        Player self = Player.main;
        if (self)
        {
            string selfId = self.TryGetNitroxId(out NitroxId id) ? id.ToString() : "-";
            string sub = self.currentSub && self.currentSub.TryGetNitroxId(out NitroxId subId) ? subId.ToString() : "-";
            Vehicle vehicle = self.GetVehicle();
            writer.WriteLine(Row("self", selfId, playerName, "-", sub, self.transform.position,
                                 $"session={localPlayer.SessionId?.ToString() ?? "-"} vehicle={(vehicle ? vehicle.name : "-")}"));
        }

        // The other players, as this client sees them. Visibility matters for "invisible player" reports.
        int remoteCount = 0;
        foreach (RemotePlayer remote in playerManager.GetAll())
        {
            remoteCount++;
            GameObject body = remote.Body;
            GameObject model = remote.PlayerModel;
            Vector3? position = body ? body.transform.position : model ? model.transform.position : null;
            string remoteId = body && body.TryGetNitroxId(out NitroxId bodyId) ? bodyId.ToString() : "-";
            string sub = remote.SubRoot && remote.SubRoot.TryGetNitroxId(out NitroxId subId) ? subId.ToString() : "-";
            int renderers = 0, visibleRenderers = 0;
            if (model)
            {
                foreach (Renderer renderer in model.GetComponentsInChildren<Renderer>(true))
                {
                    renderers++;
                    if (renderer.enabled && renderer.gameObject.activeInHierarchy)
                    {
                        visibleRenderers++;
                    }
                }
            }
            bool colliderEnabled = remote.Collider && remote.Collider.enabled;
            writer.WriteLine(Row("player", remoteId, remote.PlayerName, "-", sub, position,
                                 $"session={remote.SessionId} body_active={body && body.activeInHierarchy} model_active={model && model.activeInHierarchy} renderers={visibleRenderers}/{renderers} collider={colliderEnabled} vehicle={(remote.Vehicle ? remote.Vehicle.name : "-")}"));
        }

        // Every entity this client has registered.
        int entityCount = 0, destroyedCount = 0;
        foreach (KeyValuePair<NitroxId, GameObject> pair in NitroxEntity.GetGameObjects().ToList())
        {
            entityCount++;
            GameObject gameObject = pair.Value;
            if (!gameObject)
            {
                destroyedCount++;
                writer.WriteLine(Row("entity", pair.Key.ToString(), "<destroyed>", "-", "-", null, "destroyed=True"));
                continue;
            }
            Transform parent = gameObject.transform.parent;
            NitroxEntity parentEntity = parent ? parent.GetComponentInParent<NitroxEntity>() : null;
            string parentId = parentEntity ? parentEntity.Id?.ToString() ?? "-" : "-";
            writer.WriteLine(Row("entity", pair.Key.ToString(), gameObject.name, CraftData.GetTechType(gameObject).ToString(), parentId, gameObject.transform.position,
                                 EntityState(pair.Key, gameObject)));
        }

        // Simulation locks this client believes it holds.
        List<KeyValuePair<NitroxId, Nitrox.Model.DataStructures.SimulationLockType>> locks = simulationOwnership.GetSimulatedLocks();
        foreach (KeyValuePair<NitroxId, Nitrox.Model.DataStructures.SimulationLockType> pair in locks)
        {
            writer.WriteLine(Row("lock", pair.Key.ToString(), playerName, "-", "-", null, $"lock={pair.Value}"));
        }

        writer.WriteLine($"# end\tremote_players={remoteCount}\tentities={entityCount}\tdestroyed={destroyedCount}\tlocks={locks.Count}");
        return path;
    }

    /// <summary>
    ///     active: really running in the scene. self: its own flag (active but not self-inactive means a sleeping parent, e.g. a cell out of range).
    ///     rc: follows another player's updates. watched: this client sends its position. lock: this client simulates it. swim: moves with a swim spline.
    /// </summary>
    private string EntityState(NitroxId id, GameObject gameObject)
    {
        simulationOwnership.TryGetLockType(id, out Nitrox.Model.DataStructures.SimulationLockType lockType);
        string lockText = simulationOwnership.HasAnyLockType(id) ? lockType.ToString() : "-";
        LargeWorldEntity largeWorldEntity = gameObject.GetComponent<LargeWorldEntity>();
        Transform parent = gameObject.transform.parent;
        return $"active={gameObject.activeInHierarchy} self={gameObject.activeSelf} rc={(bool)gameObject.GetComponent<RemotelyControlled>()} watched={EntityPositionBroadcaster.IsWatching(id)} lock={lockText} swim={(bool)gameObject.GetComponent<SwimBehaviour>()} level={(largeWorldEntity ? largeWorldEntity.cellLevel.ToString() : "-")} parent={(parent ? parent.name : "-")} parent_active={(parent ? parent.gameObject.activeInHierarchy.ToString() : "-")}";
    }

    private static string Row(string kind, string id, string name, string techType, string parentId, Vector3? position, string extra)
    {
        string x = "", y = "", z = "";
        if (position.HasValue)
        {
            x = position.Value.x.ToString("0.###", CultureInfo.InvariantCulture);
            y = position.Value.y.ToString("0.###", CultureInfo.InvariantCulture);
            z = position.Value.z.ToString("0.###", CultureInfo.InvariantCulture);
        }
        return string.Join("\t", kind, id ?? "-", Clean(name), Clean(techType), parentId, x, y, z, Clean(extra));
    }

    private static string Clean(string text) => string.IsNullOrEmpty(text) ? "-" : text.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    private static string SafeFileName(string text)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        return new string(text.Select(c => Array.IndexOf(invalid, c) >= 0 || c == ' ' ? '_' : c).ToArray());
    }
}
