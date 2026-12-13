using System.Collections.Generic;
using Nitrox.Model.DataStructures;
using Nitrox.Model.Subnautica.DataStructures.GameLogic;
using Nitrox.Model.Subnautica.DataStructures.GameLogic.Entities;
using Nitrox.Server.Subnautica.Models.GameLogic.Entities;
using Nitrox.Server.Subnautica.Models.Packets.Core;

namespace Nitrox.Server.Subnautica.Models.Packets.Processors;

sealed class CellVisibilityChangedProcessor(EntitySimulation entitySimulation, WorldEntityManager worldEntityManager) : IAuthPacketProcessor<CellVisibilityChanged>
{
    private readonly EntitySimulation entitySimulation = entitySimulation;
    private readonly WorldEntityManager worldEntityManager = worldEntityManager;

    public async Task Process(AuthProcessorContext context, CellVisibilityChanged packet)
    {
        context.Sender.AddCells(packet.Added);
        context.Sender.RemoveCells(packet.Removed);

        List<Entity> totalEntities = [];
        List<SimulatedEntity> totalSimulationChanges = [];
        List<NitroxId> droppedSimulations = [];

        foreach (AbsoluteEntityCell addedCell in packet.Added)
        {
            await worldEntityManager.LoadUnspawnedEntitiesAsync(addedCell.BatchId, false);

            totalSimulationChanges.AddRange(entitySimulation.GetSimulationChangesForCell(context.Sender, addedCell));
            List<WorldEntity> newEntities = worldEntityManager.GetEntities(addedCell);

            totalEntities.AddRange(newEntities);
        }

        foreach (AbsoluteEntityCell removedCell in packet.Removed)
        {
            entitySimulation.FillWithRemovedCells(context.Sender, removedCell, totalSimulationChanges, droppedSimulations);
        }

        // Simulation update must be broadcasted before the entities are spawned
        if (totalSimulationChanges.Count > 0)
        {
            entitySimulation.BroadcastSimulationChanges(new(totalSimulationChanges));
        }

        // Nobody took these over: same message as when an out-of-cell entity is unseen (see PlayerUnseeOutOfCellEntityProcessor)
        foreach (NitroxId droppedId in droppedSimulations)
        {
            await context.SendToAllAsync(new DropSimulationOwnership(droppedId));
        }

        // We send this data whether it's empty because the client needs to know about it (see Terrain)
        List<SimulatedEntity> otherPlayersSimulations = entitySimulation.GetOtherPlayersSimulations(context.Sender, totalEntities);
        await context.ReplyAsync(new SpawnEntities(totalEntities, otherPlayersSimulations, packet.Added, true));
    }
}
