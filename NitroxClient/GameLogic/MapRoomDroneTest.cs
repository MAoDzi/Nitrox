using System;
using System.Collections;
using System.Linq;
using NitroxClient.MonoBehaviours;
using Nitrox.Model.Core;
using Nitrox.Model.DataStructures;
using UnityEngine;
using UWE;

namespace NitroxClient.GameLogic;

/// <summary>
///     Test aid, off unless <c>NITROX_DRONE_TEST</c> is set. <c>pilot</c> deploys a drone under the escape pod, takes it from the first
///     scanner room screen, moves it 12 s and lets go. <c>watch</c> tries to take the same drone while it is piloted (it must be
///     refused), then takes it once released and moves it the other way. Both log every drone each second (<c>[DroneTest]</c>).
/// </summary>
public static class MapRoomDroneTest
{
    private static readonly string role = Environment.GetEnvironmentVariable("NITROX_DRONE_TEST");
    private static bool started;

    public static void Tick()
    {
        if (started || role is not ("pilot" or "watch") || !Player.main || !LargeWorldStreamer.main || !LargeWorldStreamer.main.IsWorldSettled() ||
            !Multiplayer.Main || !Multiplayer.Main.InitialSyncCompleted)
        {
            return;
        }
        started = true;
        Log.Info($"[DroneTest] starting as {role}");
        CoroutineHost.StartCoroutine(role == "pilot" ? Pilot() : Watch());
        CoroutineHost.StartCoroutine(LogDrones());
    }

    private static IEnumerator Pilot()
    {
        yield return new WaitForSeconds(10);
        MapRoomScreen screen = UnityEngine.Object.FindObjectOfType<MapRoomScreen>();
        if (!screen)
        {
            Log.Error("[DroneTest] no scanner room screen");
            yield break;
        }

        CoroutineTask<GameObject> prefabTask = CraftData.GetPrefabForTechTypeAsync(TechType.MapRoomCamera, false);
        yield return prefabTask;
        Vector3 deployAt = EscapePod.main.transform.position + new Vector3(0, -8, 0);
        GameObject drone = UnityEngine.Object.Instantiate(prefabTask.GetResult(), deployAt, Quaternion.identity);
        CrafterLogic.NotifyCraftEnd(drone, TechType.MapRoomCamera);
        NitroxServiceLocator.LocateService<Items>().Dropped(drone, TechType.MapRoomCamera, true);
        MapRoomCamera deployed = drone.GetComponent<MapRoomCamera>();
        Log.Info($"[DroneTest] deployed {Describe(deployed)}");

        // Give the other player time to join and settle in the scanner room
        PlayerManager playerManager = NitroxServiceLocator.LocateService<PlayerManager>();
        float waitUntil = Time.time + 180;
        while (Time.time < waitUntil && !playerManager.GetAll().Any())
        {
            yield return new WaitForSeconds(1);
        }
        yield return new WaitForSeconds(40);
        EnterRoom(screen);
        yield return new WaitForSeconds(3);
        yield return PilotFor(screen, deployed, 20, Vector3.forward * 3);
    }

    private static IEnumerator Watch()
    {
        float waitUntil = Time.time + 120;
        while (Time.time < waitUntil && MapRoomCamera.cameras.Count(camera => camera && camera.GetComponent<NitroxEntity>() && camera.CanBeControlled()) < 1)
        {
            yield return new WaitForSeconds(0.5f);
        }
        yield return new WaitForSeconds(5);
        MapRoomCamera drone = MapRoomCamera.cameras.FirstOrDefault(camera => camera && camera.GetComponent<NitroxEntity>() && camera.CanBeControlled());
        MapRoomScreen screen = UnityEngine.Object.FindObjectOfType<MapRoomScreen>();
        if (!drone || !screen)
        {
            Log.Error($"[DroneTest] drone found: {(bool)drone}, screen found: {(bool)screen}");
            yield break;
        }
        Log.Info($"[DroneTest] drones seen: {string.Join(", ", MapRoomCamera.cameras.Where(camera => camera).Select(Describe))}");
        EnterRoom(screen);

        // Wait for the other player to move one
        TaskResult<MapRoomCamera> moving = new();
        yield return WaitForAnyMovement(moving, 180);
        drone = moving.Get();
        if (!drone)
        {
            yield break;
        }
        Log.Info($"[DroneTest] {Describe(drone)} moves: trying to take it");
        screen.currentIndex = MapRoomCamera.cameras.IndexOf(drone);
        screen.OnHandClick(null);
        yield return new WaitForSeconds(2);
        Log.Info($"[DroneTest] while piloted by the other player: {(screen.currentCamera ? "TOOK IT (wrong)" : "refused (right)")}");
        if (screen.currentCamera)
        {
            yield break;
        }

        yield return WaitForMovement(drone, false, 60);
        yield return new WaitForSeconds(3);
        yield return PilotFor(screen, drone, 6, Vector3.back * 3);
    }

    private static IEnumerator WaitForAnyMovement(TaskResult<MapRoomCamera> moving, float timeout)
    {
        float end = Time.time + timeout;
        MapRoomCamera[] drones = MapRoomCamera.cameras.Where(camera => camera && camera.GetComponent<NitroxEntity>()).ToArray();
        Vector3[] last = drones.Select(drone => drone.transform.position).ToArray();
        while (Time.time < end)
        {
            yield return new WaitForSeconds(1);
            for (int i = 0; i < drones.Length; i++)
            {
                if (drones[i] && Vector3.Distance(drones[i].transform.position, last[i]) > 0.5f)
                {
                    moving.Set(drones[i]);
                    yield break;
                }
                last[i] = drones[i] ? drones[i].transform.position : last[i];
            }
        }
        Log.Warn("[DroneTest] timed out waiting for a drone to move");
    }

    /// <summary>Waits until the drone moves more than 0.5 m in a second, or stays within that for 3 s.</summary>
    private static IEnumerator WaitForMovement(MapRoomCamera drone, bool moving, float timeout)
    {
        float end = Time.time + timeout;
        Vector3 last = drone.transform.position;
        int stillSeconds = 0;
        while (Time.time < end && drone)
        {
            yield return new WaitForSeconds(1);
            float moved = Vector3.Distance(drone.transform.position, last);
            last = drone.transform.position;
            stillSeconds = moved > 0.5f ? 0 : stillSeconds + 1;
            if (moving ? moved > 0.5f : stillSeconds >= 3)
            {
                yield break;
            }
        }
        Log.Warn($"[DroneTest] timed out waiting for the drone to {(moving ? "move" : "stop")}");
    }

    private static IEnumerator PilotFor(MapRoomScreen screen, MapRoomCamera target, float seconds, Vector3 velocity)
    {
        Log.Info($"[DroneTest] taking {Describe(target)}");
        screen.currentIndex = MapRoomCamera.cameras.IndexOf(target);
        screen.OnHandClick(null);
        yield return new WaitForSeconds(2);
        MapRoomCamera drone = screen.currentCamera;
        Log.Info($"[DroneTest] piloting: {(drone ? Describe(drone) : "nothing")}{(drone && drone != target ? " (NOT THE TARGET)" : "")}");
        if (!drone)
        {
            yield break;
        }
        if (drone.dockingPoint)
        {
            drone.dockingPoint.UndockCamera();
        }
        float end = Time.time + seconds;
        while (Time.time < end && drone)
        {
            drone.rigidBody.velocity = velocity;
            yield return new WaitForFixedUpdate();
        }
        if (drone)
        {
            drone.FreeCamera();
            drone.ExitLockedMode();
        }
        Log.Info("[DroneTest] let go of the drone");
    }

    private static void EnterRoom(MapRoomScreen screen)
    {
        Player.main.SetPosition(screen.transform.position + screen.transform.forward * 1.5f);
        Player.main.SetCurrentSub(screen.baseRoot, true);
        Log.Info($"[DroneTest] in the scanner room, screen shows camera index {screen.currentIndex}");
    }

    private static IEnumerator LogDrones()
    {
        SimulationOwnership simulationOwnership = NitroxServiceLocator.LocateService<SimulationOwnership>();
        for (int i = 0; i < 240; i++)
        {
            foreach (MapRoomCamera drone in MapRoomCamera.cameras.Where(drone => drone))
            {
                string lockState = drone.TryGetNitroxId(out NitroxId id) ? simulationOwnership.HasExclusiveLock(id) ? "exclusive" : simulationOwnership.HasAnyLockType(id) ? "transient" : "none" : "-";
                Log.Info($"[DroneTest] {Describe(drone)} lock {lockState} controlled {drone.IsControlled()} kinematic {drone.rigidBody.isKinematic} docked {(bool)drone.dockingPoint}");
            }
            yield return new WaitForSeconds(1);
        }
    }

    private static string Describe(MapRoomCamera drone)
    {
        string id = drone.TryGetNitroxId(out NitroxId nitroxId) ? nitroxId.ToString().Substring(0, 8) : "no-id";
        Vector3 position = drone.transform.position;
        return $"#{drone.GetCameraNumber()} {id} at ({position.x:F1}, {position.y:F1}, {position.z:F1}) charge {drone.energyMixin.charge:F0}";
    }
}
