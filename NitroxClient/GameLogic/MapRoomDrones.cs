using System.Collections.Generic;
using UnityEngine;

namespace NitroxClient.GameLogic;

/// <summary>
///     Scanner room camera drones in multiplayer.
/// </summary>
/// <remarks>
///     A new scanner room comes with a drone in each of its docks: <see cref="MapRoomCameraDocking" /> spawns one when it starts without
///     saved data. Nitrox rebuilds bases instead of loading them, so every player spawned these again at each load: drones nobody else
///     saw, without a battery (Nitrox spawns batteries itself), which the screen ignores. Only the player who builds the room gets them
///     now, with a battery, shared like any deployed drone.
/// </remarks>
public static class MapRoomDrones
{
    private static readonly HashSet<MapRoomFunctionality> builtHere = [];

    /// <summary>The local player has just built this scanner room: its docks may spawn their drones.</summary>
    public static void MarkBuiltLocally(MapRoomFunctionality mapRoom)
    {
        builtHere.RemoveWhere(room => !room);
        builtHere.Add(mapRoom);
    }

    public static bool ShouldSpawnDockedDrone(MapRoomCameraDocking docking)
    {
        MapRoomFunctionality mapRoom = docking.GetComponentInParent<MapRoomFunctionality>();
        return mapRoom && builtHere.Contains(mapRoom);
    }

    /// <summary>
    ///     The screen only looks for drones when the player enters the base. A player joining inside the base gets there before the drones
    ///     are spawned, and a drone deployed from inside never shows up: look again while the screen shows none.
    /// </summary>
    public static void RefreshScreen(MapRoomScreen screen)
    {
        if (screen.currentIndex != -1 || !Player.main || Player.main.currentSub != screen.baseRoot)
        {
            return;
        }
        MapRoomCamera drone = screen.FindCamera();
        if (drone)
        {
            screen.OnMapRoomCameraChanged(drone);
        }
    }

    /// <summary>The drone the screen would take control of when clicked, without changing the screen's state.</summary>
    public static MapRoomCamera PeekCamera(MapRoomScreen screen, int indexOffset, int direction)
    {
        int currentIndex = screen.currentIndex;
        screen.currentIndex = screen.NormalizeIndex(currentIndex + indexOffset);
        MapRoomCamera drone = screen.FindCamera(direction);
        screen.currentIndex = currentIndex;
        return drone;
    }

    public static void ShowDroneInUse()
    {
        Log.Info("[MapRoomDrones] Another player is piloting this drone");
        ErrorMessage.AddMessage(Language.main.Get("Nitrox_DenyOwnershipHand"));
    }
}
