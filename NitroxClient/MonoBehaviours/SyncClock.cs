using System;
using NitroxClient.GameLogic;
using Nitrox.Model.Core;
using UnityEngine;

namespace NitroxClient.MonoBehaviours;

/// <summary>
///     The shared clock (<see cref="TimeManager.RealTimeElapsed" />) read on the game's own time line.
/// </summary>
/// <remarks>
///     The shared clock follows the wall clock, while Unity runs its physics steps in a burst at the start of a frame: read directly, all
///     steps of a burst would get almost the same time. Instead we keep the offset between the shared clock and <see cref="Time.time" />,
///     sampled once per frame and smoothed, and add it to the game time each physics state stands for.
/// </remarks>
public static class SyncClock
{
    /// <summary>
    ///     Share of each new sample in the offset: smooths out where in the frame it was taken.
    /// </summary>
    private const double SMOOTHING = 0.05;

    /// <summary>
    ///     Beyond this difference with the offset, a sample replaces it: the game lost time in a long frame or the shared clock was reset.
    /// </summary>
    private const double RESYNC_GAP = 0.25;

    private static TimeManager timeManager;
    private static double offset;
    private static bool ready;
    private static int sampledFrame = -1;

    /// <summary>
    ///     Updates the offset, at most once per frame. Outside physics steps only, where <see cref="Time.time" /> is the frame's time.
    /// </summary>
    public static void Sample()
    {
        if (sampledFrame == Time.frameCount || Time.inFixedTimeStep)
        {
            return;
        }
        sampledFrame = Time.frameCount;
        timeManager ??= NitroxServiceLocator.LocateService<TimeManager>();
        double shared = timeManager.RealTimeElapsed;
        if (shared <= 0)
        {
            // The shared clock reads 0 until the server has sent the time
            ready = false;
            return;
        }
        double sample = shared - Time.time;
        offset = ready && Math.Abs(sample - offset) < RESYNC_GAP ? offset + (sample - offset) * SMOOTHING : sample;
        ready = true;
    }

    /// <summary>
    ///     Shared time of the state rigidbodies are in right now: before this step runs inside a physics step, after the latest step outside.
    /// </summary>
    public static bool TryGetBodyTime(out double time)
    {
        Sample();
        time = (Time.inFixedTimeStep ? Time.fixedTime : Time.fixedTime + Time.fixedDeltaTime) + offset;
        return ready;
    }

    /// <summary>
    ///     Shared time rigidbodies reach at the end of the physics step being run. Only meaningful inside a physics step.
    /// </summary>
    public static bool TryGetStepEndTime(out double time)
    {
        time = Time.fixedTime + Time.fixedDeltaTime + offset;
        return ready;
    }
}
