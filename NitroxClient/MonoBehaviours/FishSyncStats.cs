using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace NitroxClient.MonoBehaviours;

/// <summary>
///     Measures how far our copies of creatures are from the owner's when a path update arrives, and logs a summary every
///     <see cref="REPORT_INTERVAL" /> seconds. Diagnostic for <see cref="RemotelyControlled.UpdateKnownSplineUser(Vector3, Quaternion, Vector3, Vector3, float, double, float)" />.
/// </summary>
/// <remarks>
///     Environment variables, read once: NITROX_FISH_CATCHUP=0 restores the old following to compare both.
/// </remarks>
public static class FishSyncStats
{
    private const float REPORT_INTERVAL = 10f;

    public static readonly bool CatchUpEnabled = Environment.GetEnvironmentVariable("NITROX_FISH_CATCHUP") != "0";

    /// <summary>
    ///     NITROX_FISH_VELOCITY=0 keeps our copy's own speed when a path starts, to measure what giving it the owner's speed brings.
    /// </summary>
    public static readonly bool SyncBodyVelocity = Environment.GetEnvironmentVariable("NITROX_FISH_VELOCITY") != "0";

    private static readonly List<float> gaps = new();
    private static int updates;
    private static int unmeasured;
    private static double ageSum;
    private static double ageMax;
    private static double pendingSum;
    private static float nextReportTime;
    private static bool announced;

    /// <param name="gap">Distance between the owner's creature and our copy at the instant the owner computed the path.</param>
    /// <param name="age">Seconds between that instant and the update's arrival, on the shared clock.</param>
    /// <param name="measured">False when our position at that instant was unknown: the gap is then measured against our current position.</param>
    /// <param name="pending">Part of the previous correction not applied yet when the update arrived.</param>
    public static void Record(float gap, float age, bool measured, float pending)
    {
        if (!announced)
        {
            announced = true;
            nextReportTime = Time.realtimeSinceStartup + REPORT_INTERVAL;
            Log.Info($"[FishSync] catch-up {(CatchUpEnabled ? "on" : "off")}, owner's velocity {(SyncBodyVelocity ? "on" : "off")}");
        }
        updates++;
        ageSum += age;
        ageMax = Math.Max(ageMax, age);
        pendingSum += pending;
        if (measured)
        {
            gaps.Add(gap);
        }
        else
        {
            unmeasured++;
        }
        if (Time.realtimeSinceStartup >= nextReportTime)
        {
            Report();
        }
    }

    private static void Report()
    {
        nextReportTime = Time.realtimeSinceStartup + REPORT_INTERVAL;
        if (updates == 0)
        {
            return;
        }
        gaps.Sort();
        float sum = 0;
        foreach (float gap in gaps)
        {
            sum += gap;
        }
        CultureInfo inv = CultureInfo.InvariantCulture;
        string gapSummary = gaps.Count == 0
            ? "none measured"
            : string.Format(inv, "avg {0:0.00} m, median {1:0.00} m, p90 {2:0.00} m, max {3:0.00} m", sum / gaps.Count, Percentile(0.5f), Percentile(0.9f), gaps[gaps.Count - 1]);
        Log.Info(string.Format(inv, "[FishSync] catch-up {0}: {1} updates, gap at send time {2} ({3} unmeasured), age avg {4:0} ms max {5:0} ms, correction left avg {6:0.00} m",
                               CatchUpEnabled ? "on" : "off", updates, gapSummary, unmeasured, ageSum / updates * 1000, ageMax * 1000, pendingSum / updates));
        gaps.Clear();
        updates = 0;
        unmeasured = 0;
        ageSum = 0;
        ageMax = 0;
        pendingSum = 0;
    }

    private static float Percentile(float fraction)
    {
        return gaps[Mathf.Clamp(Mathf.CeilToInt(fraction * gaps.Count) - 1, 0, gaps.Count - 1)];
    }
}
