using Nitrox.Model.DataStructures;
using Nitrox.Model.Subnautica.DataStructures.GameLogic;
using Nitrox.Model.Subnautica.DataStructures.GameLogic.Entities;
using Nitrox.Server.Subnautica.Models.GameLogic;
using Nitrox.Server.Subnautica.Models.GameLogic.Entities;
using Nitrox.Server.Subnautica.Models.Packets.Core;

namespace Nitrox.Server.Subnautica.Models.Packets.Processors;

internal sealed class EntitySpawnedByClientProcessor(PlayerManager playerManager, EntityRegistry entityRegistry, WorldEntityManager worldEntityManager, EntitySimulation entitySimulation)
    : IAuthPacketProcessor<EntitySpawnedByClient>
{
    private readonly PlayerManager playerManager = playerManager;
    private readonly EntityRegistry entityRegistry = entityRegistry;
    private readonly WorldEntityManager worldEntityManager = worldEntityManager;
    private readonly EntitySimulation entitySimulation = entitySimulation;

    public async Task Process(AuthProcessorContext context, EntitySpawnedByClient packet)
    {
        Entity entity = packet.Entity;

        // A world object respawned as something else (an item put straight from the world into a locker, for example) or elsewhere
        // must leave the cell it was tracked in: the registry only swaps the entity, and the old one would stay in that cell, spawning
        // again for whoever loads it, and impossible to pick up for good.
        if (entityRegistry.TryGetEntityById(entity.Id, out WorldEntity previousWorldEntity))
        {
            worldEntityManager.StopTrackingEntity(previousWorldEntity);
        }

        // If the entity already exists in the registry, it is fine to update.  This is a normal case as the player
        // may have an item in their inventory (that the registry knows about) then wants to spawn it into the world.
        entityRegistry.AddOrUpdate(entity);

        SimulatedEntity simulatedEntity = null;
        if (entity is WorldEntity worldEntity)
        {
            // A child's transform is relative to its parent, as when the world is loaded: link them so its world position (and cell) are right
            if (worldEntity.ParentId != null && worldEntity.Transform != null && entityRegistry.TryGetEntityById(worldEntity.ParentId, out WorldEntity parentWorldEntity))
            {
                worldEntity.Transform.SetParent(parentWorldEntity.Transform, false);
            }
            worldEntityManager.TrackEntityInTheWorld(worldEntity);
        }

        if (packet.RequireSimulation && entitySimulation.TryAssignEntityToPlayer(entity, context.Sender, true, out simulatedEntity))
        {
            SimulationOwnershipChange ownershipChangePacket = new(simulatedEntity);
            await context.SendToAllAsync(ownershipChangePacket);
        }

        SpawnEntities spawnEntities = new(entity, simulatedEntity, packet.RequireRespawn);
        foreach (Player player in playerManager.GetConnectedPlayers())
        {
            bool isOtherPlayer = player != context.Sender;
            if (isOtherPlayer && player.CanSee(entity))
            {
                await context.SendAsync(spawnEntities, player.SessionId);
            }
        }
    }
}
