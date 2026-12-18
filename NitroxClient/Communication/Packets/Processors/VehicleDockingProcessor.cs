using System.Collections;
using Nitrox.Model.Core;
using Nitrox.Model.DataStructures;
using Nitrox.Model.Subnautica.Packets;
using NitroxClient.Communication.Packets.Processors.Core;
using NitroxClient.GameLogic;
using NitroxClient.MonoBehaviours;
using NitroxClient.MonoBehaviours.Vehicles;
using NitroxClient.Unity.Helper;
using UnityEngine;

namespace NitroxClient.Communication.Packets.Processors;

internal sealed class VehicleDockingProcessor(Vehicles vehicles) : IClientPacketProcessor<VehicleDocking>
{
    private readonly Vehicles vehicles = vehicles;

    public Task Process(ClientProcessorContext context, VehicleDocking packet)
    {
        // The vehicle or the dock may not be spawned yet during the initial sync. If the docking was lost, the vehicle would stay a solid
        // object stuck inside the cyclops for us, which throws the cyclops around as soon as we simulate it.
        bool skipAnimation = !Multiplayer.Main.InitialSyncCompleted;
        Multiplayer.RunAfterInitialSync(packet, () => StartDocking(packet, skipAnimation));
        return Task.CompletedTask;
    }

    private void StartDocking(VehicleDocking packet, bool skipAnimation)
    {
        if (!NitroxEntity.TryGetComponentFrom(packet.VehicleId, out Vehicle vehicle))
        {
            Log.Error($"[{nameof(VehicleDockingProcessor)}] could not find Vehicle component on {packet.VehicleId}");
            return;
        }

        if (!NitroxEntity.TryGetComponentFrom(packet.DockId, out VehicleDockingBay dockingBay))
        {
            Log.Error($"[{nameof(VehicleDockingProcessor)}] could not find VehicleDockingBay component on {packet.DockId}");
            return;
        }

        if (vehicle.TryGetComponent(out VehicleMovementReplicator vehicleMovementReplicator))
        {
            vehicleMovementReplicator.enabled = false;
            Log.Debug($"[{nameof(VehicleDockingProcessor)}] Disabled VehicleMovementReplicator on {packet.VehicleId}");
        }

        if (skipAnimation)
        {
            // It was docked a while ago, and an undocking may be waiting right behind
            DockRemoteVehicle(dockingBay, vehicle);
            vehicles.SetOnPilotMode(packet.VehicleId, packet.SessionId, false);
            return;
        }

        vehicle.StartCoroutine(DelayAnimationAndDisablePiloting(vehicle, vehicleMovementReplicator, dockingBay, packet.VehicleId, packet.SessionId));
    }

    private IEnumerator DelayAnimationAndDisablePiloting(Vehicle vehicle, VehicleMovementReplicator vehicleMovementReplicator, VehicleDockingBay vehicleDockingBay, NitroxId vehicleId, SessionId sessionId)
    {
        // Consider the vehicle movement latency (we don't teleport the vehicle to the docking position)
        if (vehicleMovementReplicator)
        {
            // NB: We don't have a lifetime ahead of us
            float waitTime = Mathf.Clamp(vehicleMovementReplicator.MaxAllowedLatency, 0f, 2f);
            yield return new WaitForSeconds(waitTime);
        }
        else
        {
            yield return Yielders.WaitFor1Second;
        }

        DockRemoteVehicle(vehicleDockingBay, vehicle);

        yield return Yielders.WaitFor2Seconds;
        vehicles.SetOnPilotMode(vehicleId, sessionId, false);
    }

    /// Copy of
    /// <see cref="VehicleDockingBay.DockVehicle" />
    /// without the player centric bits
    private void DockRemoteVehicle(VehicleDockingBay bay, Vehicle vehicle)
    {
        bay.dockedVehicle = vehicle;
        LargeWorldStreamer.main.cellManager.UnregisterEntity(bay.dockedVehicle.gameObject);
        bay.dockedVehicle.transform.parent = bay.GetSubRoot().transform;
        vehicle.docked = true;
        bay.vehicle_docked_param = true;
        SkyEnvironmentChanged.Broadcast(vehicle.gameObject, bay.subRoot);
        bay.GetSubRoot().BroadcastMessage("UnlockDoors", SendMessageOptions.DontRequireReceiver);

        // We are only actually adding the health if we have a lock on the vehicle so we're fine to keep this routine going on.
        // If vehicle ownership changes then it'll still be fine because the verification will still be on the vehicle ownership.
        bay.CancelInvoke(nameof(VehicleDockingBay.RepairVehicle));
        bay.InvokeRepeating(nameof(VehicleDockingBay.RepairVehicle), 0.0f, 5f);

        // DockVehicle sets the rigid body kinematic of the vehicle to true, we don't want that behaviour
        // Therefore disable kinematic (again) to remove the bouncing behavior
        vehicle.useRigidbody.isKinematic = false;
    }
}
