using Nitrox.Model.Subnautica.Packets;
using NitroxClient.Communication.Packets.Processors.Core;
using NitroxClient.GameLogic;
using NitroxClient.MonoBehaviours;

namespace NitroxClient.Communication.Packets.Processors;

internal sealed class CrashStateChangedProcessor(SimulationOwnership simulationOwnership) : IClientPacketProcessor<CrashStateChanged>
{
    private readonly SimulationOwnership simulationOwnership = simulationOwnership;

    public Task Process(ClientProcessorContext context, CrashStateChanged packet)
    {
        if (!simulationOwnership.HasAnyLockType(packet.CrashId) && NitroxEntity.TryGetComponentFrom(packet.CrashId, out Crash crash))
        {
            CrashfishSync.ApplyOwnerState(crash, packet.State, packet.Position.ToUnity());
        }
        return Task.CompletedTask;
    }
}
