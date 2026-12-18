using System;
using System.Collections;
using System.IO;
using System.Linq;
using NitroxClient.MonoBehaviours;
using Nitrox.Model.Core;
using Nitrox.Model.DataStructures;
using UnityEngine;
using UWE;

namespace NitroxClient.GameLogic;

/// <summary>
///     Test aid, off unless <c>NITROX_DOCK_TEST</c> is set. Replays the cyclops incident of 17 Dec 2026 on a copy of the save taken just
///     before it. <c>dock</c> gets into the PRAWN, holds it under the cyclops docking bay and docks it as soon as the file named by
///     <c>NITROX_DOCK_TEST_GO</c> appears: the test script creates it while the other player is loading. <c>pilot</c> logs how it sees the
///     PRAWN once loaded, takes the cyclops helm, waits, pushes the cyclops forward a little and waits again. Both log the cyclops, the PRAWN
///     and the other player twice a second (<c>[DockTest]</c>).
/// </summary>
public static class CyclopsDockTest
{
    private static readonly string role = Environment.GetEnvironmentVariable("NITROX_DOCK_TEST");
    private static readonly string goFile = Environment.GetEnvironmentVariable("NITROX_DOCK_TEST_GO");
    private static readonly NitroxId cyclopsId = new("0f2890bb-4307-4d8a-98ea-f7fd19a108dd");
    private static readonly NitroxId exosuitId = new("b61bbd42-5595-4b7d-a6e9-5d36e6eaa400");
    private static readonly NitroxId dockId = new("14556ac9-936a-49e5-972b-526c31157ab0");
    private static bool started;

    public static void Tick()
    {
        if (started || role is not ("dock" or "pilot") || !Player.main || !LargeWorldStreamer.main || !LargeWorldStreamer.main.IsWorldSettled() ||
            !Multiplayer.Main || !Multiplayer.Main.InitialSyncCompleted)
        {
            return;
        }
        started = true;
        Log.Info($"[DockTest] starting as {role}");
        LogState("after load");
        CoroutineHost.StartCoroutine(role == "dock" ? Dock() : Pilot());
        CoroutineHost.StartCoroutine(LogLoop());
    }

    private static IEnumerator Dock()
    {
        if (!Find(out SubRoot cyclops, out Exosuit exosuit, out VehicleDockingBay dock))
        {
            yield break;
        }

        if (Player.main.GetVehicle() != exosuit)
        {
            Player.main.SetPosition(exosuit.transform.position + Vector3.up * 2.5f);
            yield return new WaitForSeconds(3);
            exosuit.OnHandClick(Player.main.guiHand);
            float enterEnd = Time.time + 20;
            while (Time.time < enterEnd && Player.main.GetVehicle() != exosuit)
            {
                yield return new WaitForSeconds(0.5f);
            }
        }
        Log.Info($"[DockTest] in the PRAWN: {Player.main.GetVehicle() == exosuit}");
        if (Player.main.GetVehicle() != exosuit)
        {
            yield break;
        }

        Collider trigger = dock.GetComponents<Collider>().FirstOrDefault(collider => collider.isTrigger && collider.enabled);
        Vector3 below = trigger ? new Vector3(trigger.bounds.center.x, trigger.bounds.min.y - 2, trigger.bounds.center.z) : dock.dockingEndPosExo.position + Vector3.down * 6;
        Log.Info($"[DockTest] dock trigger {(trigger ? trigger.bounds.ToString() : "none")}, end position {dock.dockingEndPosExo.position}, holding at {below}, needs animation state {dock.requiresAnimationStateForDocking} '{dock.animationStateNameForDocking}', powered {dock.IsPowered()}");

        // Wait under the bay until the other player is loading. The bay's trigger is off meanwhile: the PRAWN would otherwise dock early
        // while it is held, and the other player would get the docking with the server's state.
        if (trigger)
        {
            trigger.enabled = false;
        }
        bool go = false;
        float goEnd = Time.time + 600;
        bool readyLogged = false;
        while (!go && Time.time < goEnd && !exosuit.docked)
        {
            Hold(exosuit, below, dock.dockingEndPosExo.rotation);
            yield return new WaitForFixedUpdate();
            if (!readyLogged && Time.time > goEnd - 590)
            {
                readyLogged = true;
                Log.Info("[DockTest] ready");
            }
            go = readyLogged && !string.IsNullOrEmpty(goFile) && File.Exists(goFile);
        }
        if (trigger)
        {
            trigger.enabled = true;
        }
        Log.Info($"[DockTest] go: {go}{(exosuit.docked ? " (DOCKED TOO EARLY, test not valid)" : "")}");

        for (int attempt = 1; attempt <= 3 && go; attempt++)
        {
            float riseEnd = Time.time + 5;
            while (Time.time < riseEnd && dock.interpolatingVehicle != exosuit && !exosuit.docked)
            {
                exosuit.useRigidbody.velocity = Vector3.up * 3;
                exosuit.useRigidbody.angularVelocity = Vector3.zero;
                yield return new WaitForFixedUpdate();
            }
            if (dock.interpolatingVehicle == exosuit || exosuit.docked)
            {
                Log.Info($"[DockTest] docking started (attempt {attempt})");
                break;
            }
            Log.Warn($"[DockTest] attempt {attempt} did not dock: PRAWN at {exosuit.transform.position}, nearby {(bool)dock.nearbyVehicle}, bay state {(dock.animator ? dock.animator.GetCurrentAnimatorStateInfo(0).shortNameHash.ToString() : "-")}");
            float holdEnd = Time.time + 3;
            while (Time.time < holdEnd && !exosuit.docked)
            {
                Hold(exosuit, below, dock.dockingEndPosExo.rotation);
                yield return new WaitForFixedUpdate();
            }
        }

        float dockedEnd = Time.time + 10;
        while (Time.time < dockedEnd && !exosuit.docked)
        {
            yield return null;
        }
        Log.Info($"[DockTest] docked: {exosuit.docked}");
    }

    private static void Hold(Exosuit exosuit, Vector3 position, Quaternion rotation)
    {
        exosuit.useRigidbody.position = position;
        exosuit.useRigidbody.rotation = rotation;
        exosuit.useRigidbody.velocity = Vector3.zero;
        exosuit.useRigidbody.angularVelocity = Vector3.zero;
    }

    private static IEnumerator Pilot()
    {
        if (!Find(out SubRoot cyclops, out Exosuit _, out VehicleDockingBay _))
        {
            yield break;
        }
        PilotingChair chair = cyclops.GetComponentInChildren<PilotingChair>(true);
        if (!chair)
        {
            Log.Error("[DockTest] no piloting chair in the cyclops");
            yield break;
        }

        yield return new WaitForSeconds(5);
        Player.main.SetPosition(chair.transform.position + Vector3.up);
        Player.main.SetCurrentSub(cyclops, true);
        yield return new WaitForSeconds(5);
        LogState("before taking the helm");
        chair.OnHandClick(Player.main.guiHand);
        float end = Time.time + 15;
        while (Time.time < end && Player.main.GetMode() != Player.Mode.Piloting)
        {
            yield return new WaitForSeconds(0.5f);
        }
        Log.Info($"[DockTest] at the helm: {Player.main.GetMode() == Player.Mode.Piloting}");
        if (Player.main.GetMode() != Player.Mode.Piloting)
        {
            yield break;
        }

        yield return new WaitForSeconds(20);
        Log.Info("[DockTest] pushing forward");
        end = Time.time + 6;
        Rigidbody body = cyclops.GetComponent<Rigidbody>();
        while (Time.time < end && cyclops)
        {
            body.AddForce(cyclops.subAxis.forward * 1.5f, ForceMode.Acceleration);
            yield return new WaitForFixedUpdate();
        }
        Log.Info("[DockTest] stopped pushing");
        yield return new WaitForSeconds(20);
        Log.Info("[DockTest] done");
    }

    private static bool Find(out SubRoot cyclops, out Exosuit exosuit, out VehicleDockingBay dock)
    {
        NitroxEntity.TryGetComponentFrom(cyclopsId, out cyclops);
        NitroxEntity.TryGetComponentFrom(exosuitId, out exosuit);
        NitroxEntity.TryGetComponentFrom(dockId, out dock);
        if (!cyclops || !exosuit || !dock)
        {
            Log.Error($"[DockTest] cyclops found: {(bool)cyclops}, PRAWN found: {(bool)exosuit}, dock found: {(bool)dock}");
            return false;
        }
        return true;
    }

    private static IEnumerator LogLoop()
    {
        for (int i = 0; i < 400; i++)
        {
            yield return new WaitForSeconds(0.5f);
            LogState("state");
        }
    }

    private static void LogState(string label)
    {
        NitroxEntity.TryGetComponentFrom(cyclopsId, out SubRoot cyclops);
        NitroxEntity.TryGetComponentFrom(exosuitId, out Exosuit exosuit);
        NitroxEntity.TryGetComponentFrom(dockId, out VehicleDockingBay dock);
        SimulationOwnership simulationOwnership = NitroxServiceLocator.LocateService<SimulationOwnership>();

        string cyclopsState = "cyclops missing";
        if (cyclops)
        {
            Rigidbody body = cyclops.GetComponent<Rigidbody>();
            cyclopsState = $"cyclops at {Format(cyclops.transform.position)} tilt {Vector3.Angle(cyclops.transform.up, Vector3.up):F1} yaw {cyclops.transform.eulerAngles.y:F1} speed {(body ? body.velocity.magnitude : -1):F2} kinematic {(body && body.isKinematic)} lock {Lock(simulationOwnership, cyclopsId)}";
        }

        string exosuitState = "PRAWN missing";
        if (exosuit)
        {
            int solid = exosuit.collisionModel?.Count(collider => collider && collider.activeInHierarchy) ?? -1;
            string fromDock = dock ? Vector3.Distance(exosuit.transform.position, dock.dockingEndPosExo.position).ToString("F1") : "-";
            string inCyclops = cyclops ? Format(cyclops.transform.InverseTransformPoint(exosuit.transform.position)) : "-";
            exosuitState = $"PRAWN docked {exosuit.docked} parent {(exosuit.transform.parent ? exosuit.transform.parent.name : "-")} kinematic {exosuit.useRigidbody.isKinematic} solid parts {solid}/{exosuit.collisionModel?.Length ?? -1} {fromDock} m from the dock, at {inCyclops} in cyclops space, lock {Lock(simulationOwnership, exosuitId)}";
        }

        string bayState = dock ? $"bay holds {(dock.GetDockedVehicle() ? dock.GetDockedVehicle().name : "nothing")}{(dock.interpolatingVehicle ? " (docking)" : "")}" : "bay missing";
        SubRoot mySub = Player.main ? Player.main.GetCurrentSub() : null;
        string me = Player.main ? $"me {Player.main.GetMode()} in {(mySub ? mySub.name : "-")} vehicle {(Player.main.GetVehicle() ? Player.main.GetVehicle().name : "-")}" : "no player";
        string others = string.Join(", ", NitroxServiceLocator.LocateService<PlayerManager>().GetAll()
                                                              .Select(player => $"{player.PlayerName} in {(player.SubRoot ? player.SubRoot.name : "-")} vehicle {(player.Vehicle ? player.Vehicle.name : "-")} helm {(bool)player.PilotingChair}"));
        Log.Info($"[DockTest] {label}: {cyclopsState} | {exosuitState} | {bayState} | {me} | {others}");
    }

    private static string Lock(SimulationOwnership simulationOwnership, NitroxId id) =>
        simulationOwnership.HasExclusiveLock(id) ? "exclusive" : simulationOwnership.HasAnyLockType(id) ? "transient" : "none";

    private static string Format(Vector3 vector) => $"({vector.x:F1}, {vector.y:F1}, {vector.z:F1})";
}
