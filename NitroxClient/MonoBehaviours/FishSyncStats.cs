using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace NitroxClient.MonoBehaviours;

/// <summary>
///     Measures how far our copies of creatures are from the owner's when the owner starts a new path, counts the states sent and received,
///     and logs a summary every <see cref="REPORT_INTERVAL" /> seconds.
/// </summary>
/// <remarks>
///     Environment variables, read once, to compare the ways of following a creature:
///     <list type="bullet">
///         <item>NITROX_FISH_PREDICT=0: no shared prediction, copies replay each new path with their own physics (catch-up).</item>
///         <item>NITROX_FISH_CATCHUP=0: copies start each new path from where they are (Nitrox's original following).</item>
///         <item>NITROX_FISH_VELOCITY=0: with catch-up only, copies keep their own speed when a path starts.</item>
///         <item>NITROX_FISH_THRESHOLD=0.3: drift in meters between a creature and its prediction past which its owner sends a correction.</item>
///     </list>
/// </remarks>
public static class FishSyncStats
{
    private const float REPORT_INTERVAL = 10f;

    public static readonly bool CatchUpEnabled = Environment.GetEnvironmentVariable("NITROX_FISH_CATCHUP") != "0";

    public static readonly bool PredictionEnabled = CatchUpEnabled && Environment.GetEnvironmentVariable("NITROX_FISH_PREDICT") != "0";

    public static readonly bool SyncBodyVelocity = Environment.GetEnvironmentVariable("NITROX_FISH_VELOCITY") != "0";

    public static readonly float DriftThreshold = ReadFloat("NITROX_FISH_THRESHOLD", 0.3f);

    private static readonly List<float> gaps = new();
    private static int updates;
    private static int unmeasured;
    private static double ageSum;
    private static double ageMax;
    private static double leftSum;
    private static int correctionsReceived;
    private static int pathsSent;
    private static int correctionsSent;
    private static int swimmers;
    private static float nextReportTime;
    private static bool announced;

    private static string Mode => PredictionEnabled ? "prediction" : CatchUpEnabled ? "catch-up" : "off";

    /// <summary>
    ///     A new path from the owner arrived.
    /// </summary>
    /// <param name="gap">Distance between the owner's creature and our copy at the instant the owner started the path.</param>
    /// <param name="age">Seconds between that instant and the update's arrival, on the shared clock.</param>
    /// <param name="measured">False when our position at that instant was unknown: the gap is then measured against our current position.</param>
    /// <param name="left">Part of the previous correction not applied yet when the update arrived.</param>
    public static void Record(float gap, float age, bool measured, float left)
    {
        updates++;
        ageSum += age;
        ageMax = Math.Max(ageMax, age);
        leftSum += left;
        if (measured)
        {
            gaps.Add(gap);
        }
        else
        {
            unmeasured++;
        }
    }

    public static void CorrectionReceived() => correctionsReceived++;

    public static void Sent(bool newPath)
    {
        if (newPath)
        {
            pathsSent++;
        }
        else
        {
            correctionsSent++;
        }
    }

    /// <summary>
    ///     Called every frame: logs the summary when due.
    /// </summary>
    /// <param name="ownedSwimmers">Swimming creatures we simulate and predict.</param>
    public static void Tick(int ownedSwimmers)
    {
        if (!announced)
        {
            announced = true;
            nextReportTime = Time.realtimeSinceStartup + REPORT_INTERVAL;
            Log.Info(string.Format(CultureInfo.InvariantCulture, "[FishSync] mode {0}, owner's velocity {1}, drift threshold {2:0.00} m", Mode, SyncBodyVelocity ? "on" : "off",
                                   DriftThreshold));
        }
        swimmers = Math.Max(swimmers, ownedSwimmers);
        if (Time.realtimeSinceStartup >= nextReportTime)
        {
            Report();
        }
    }

    private static void Report()
    {
        nextReportTime = Time.realtimeSinceStartup + REPORT_INTERVAL;
        if (updates + correctionsReceived + pathsSent + correctionsSent == 0)
        {
            return;
        }
        CultureInfo inv = CultureInfo.InvariantCulture;
        string received = "no path received";
        if (updates > 0)
        {
            gaps.Sort();
            float sum = 0;
            foreach (float gap in gaps)
            {
                sum += gap;
            }
            string gapSummary = gaps.Count == 0
                ? "none measured"
                : string.Format(inv, "avg {0:0.00} m, median {1:0.00} m, p90 {2:0.00} m, max {3:0.00} m", sum / gaps.Count, Percentile(0.5f), Percentile(0.9f), gaps[gaps.Count - 1]);
            received = string.Format(inv, "{0} updates, gap at send time {1} ({2} unmeasured), age avg {3:0} ms max {4:0} ms, correction left avg {5:0.00} m",
                                     updates, gapSummary, unmeasured, ageSum / updates * 1000, ageMax * 1000, leftSum / updates);
        }
        Log.Info(string.Format(inv, "[FishSync] {0}: {1}; {2} corrections received; sent {3} paths and {4} corrections for {5} fish", Mode, received, correctionsReceived, pathsSent,
                               correctionsSent, swimmers));
        gaps.Clear();
        updates = 0;
        unmeasured = 0;
        ageSum = 0;
        ageMax = 0;
        leftSum = 0;
        correctionsReceived = 0;
        pathsSent = 0;
        correctionsSent = 0;
        swimmers = 0;
    }

    private static float Percentile(float fraction)
    {
        return gaps[Mathf.Clamp(Mathf.CeilToInt(fraction * gaps.Count) - 1, 0, gaps.Count - 1)];
    }

    private static float ReadFloat(string name, float fallback)
    {
        string value = Environment.GetEnvironmentVariable(name);
        return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float result) && result > 0 ? result : fallback;
    }
}
