using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Nitrox.Model.Helper;
using Nitrox.Model.Packets;

namespace Nitrox.Model.Networking;

/// <summary>
///     Diagnostic trace of every packet sent and received, one tab-separated file per process in the Nitrox logs folder
///     (<c>packets-&lt;side&gt;-&lt;start time&gt;-&lt;pid&gt;.tsv</c>). Lines are written by a background thread so the game
///     and server loops only pay for formatting. Off unless the environment variable <c>NITROX_PACKET_TRACE=1</c> is set: a play session
///     writes gigabytes.
/// </summary>
public static class PacketTrace
{
    public const string ENABLE_ENV_VAR = "NITROX_PACKET_TRACE";
    private const int MAX_SUMMARY_LENGTH = 16_000;
    private const int MAX_QUEUED_LINES = 200_000;

    private static readonly BlockingCollection<string> pendingLines = new(MAX_QUEUED_LINES);
    private static readonly Stopwatch clock = Stopwatch.StartNew();
    private static string side = "unknown";
    private static int initialized;
    private static long droppedLines;
    private static volatile bool enabled;

    public static string? FilePath { get; private set; }

    public static void Init(string sideName)
    {
        if (Interlocked.Exchange(ref initialized, 1) == 1)
        {
            return;
        }
        if (Environment.GetEnvironmentVariable(ENABLE_ENV_VAR) != "1")
        {
            return;
        }

        try
        {
            side = sideName;
            string directory = NitroxDirectory.LogsPath;
            Directory.CreateDirectory(directory);
            int processId = Process.GetCurrentProcess().Id;
            FilePath = Path.Combine(directory, $"packets-{sideName}-{DateTime.Now:yyyyMMdd-HHmmss}-{processId}.tsv");
            StreamWriter writer = new(new FileStream(FilePath, FileMode.Create, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
            writer.WriteLine("utc_time\tmono_ms\tside\tdirection\tpeer\tpacket\tbytes\tdelivery\tchannel\tsummary");
            writer.Flush();

            Thread thread = new(() => WriteLoop(writer)) { IsBackground = true, Name = "Nitrox packet trace" };
            enabled = true;
            thread.Start();
        }
        catch (Exception ex)
        {
            enabled = false;
            Console.WriteLine($"[Nitrox] [WARNING] Packet trace disabled: {ex.Message}");
        }
    }

    /// <param name="direction">SEND or RECV.</param>
    /// <param name="peer">Who the packet goes to or comes from, as seen by this process.</param>
    public static void Record(string direction, string peer, Packet packet, int bytes)
    {
        if (!enabled)
        {
            return;
        }

        string summary;
        try
        {
            summary = packet.ToString();
        }
        catch (Exception ex)
        {
            summary = $"<ToString failed: {ex.GetType().Name}>";
        }

        Enqueue(string.Join("\t",
                            DateTime.UtcNow.ToString("HH:mm:ss.fff"),
                            clock.ElapsedMilliseconds.ToString(),
                            side,
                            direction,
                            peer,
                            packet.GetType().Name,
                            bytes.ToString(),
                            packet.DeliveryMethod.ToString(),
                            packet.UdpChannel.ToString(),
                            Clean(summary)));
    }

    /// <summary>
    ///     Writes a free-form marker line, e.g. when a world snapshot is taken, so traces and snapshots can be lined up.
    /// </summary>
    public static void Note(string text)
    {
        if (!enabled)
        {
            return;
        }
        Enqueue(string.Join("\t", DateTime.UtcNow.ToString("HH:mm:ss.fff"), clock.ElapsedMilliseconds.ToString(), side, "NOTE", "-", "-", "0", "-", "-", Clean(text)));
    }

    private static void Enqueue(string line)
    {
        if (!pendingLines.TryAdd(line))
        {
            Interlocked.Increment(ref droppedLines);
        }
    }

    private static string Clean(string text)
    {
        StringBuilder builder = new(Math.Min(text.Length, MAX_SUMMARY_LENGTH + 3));
        foreach (char c in text)
        {
            if (builder.Length >= MAX_SUMMARY_LENGTH)
            {
                builder.Append("...");
                break;
            }
            builder.Append(c is '\t' or '\r' or '\n' ? ' ' : c);
        }
        return builder.ToString();
    }

    private static void WriteLoop(StreamWriter writer)
    {
        long reportedDrops = 0;
        try
        {
            foreach (string line in pendingLines.GetConsumingEnumerable())
            {
                writer.WriteLine(line);
                if (pendingLines.Count == 0)
                {
                    long drops = Interlocked.Read(ref droppedLines);
                    if (drops != reportedDrops)
                    {
                        writer.WriteLine($"{DateTime.UtcNow:HH:mm:ss.fff}\t{clock.ElapsedMilliseconds}\t{side}\tNOTE\t-\t-\t0\t-\t-\ttrace queue full, {drops - reportedDrops} lines dropped");
                        reportedDrops = drops;
                    }
                    writer.Flush();
                }
            }
        }
        catch (Exception ex)
        {
            enabled = false;
            Console.WriteLine($"[Nitrox] [WARNING] Packet trace stopped: {ex.Message}");
        }
    }
}
