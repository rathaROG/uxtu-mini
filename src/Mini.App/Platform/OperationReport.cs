using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using UxtuMini.Core;

namespace UxtuMini.Platform;

// The journal has no request-time build or system diagnostics. Do not label
// an earlier dispatch with the version or driver detected on this launch.
internal sealed record PreviousIntelRequest(DateTimeOffset Time, TuneRequest Request,
    IReadOnlyList<OperationResult> Results, bool AtSignIn)
{
    internal string Heading => $"Previous request  ·  {Time.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC";

    internal string FormatRequestDetails() => OperationReport.AppendRequest(
        new StringBuilder().AppendLine(Heading), Request, Results, AtSignIn, intel: true).TrimEnd('\r', '\n');
}

internal sealed record OperationReport(DateTimeOffset Time, CpuIdentity Cpu, string Platform,
    PlatformDiagnostics SystemInfo, string Driver, TuneRequest? Request, IReadOnlyList<OperationResult> Results)
{
    internal static string Version => typeof(OperationReport).Assembly.GetName().Version!.ToString(3);
    internal const string SignInSource = "Apply at sign-in";

    public string Build { get; init; } = Version;
    public bool AtSignIn { get; init; }
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static string DescribeProbe(Capabilities caps)
    {
        var lines = new List<string>();
        void Add(string name, IntelMailboxSample? sample)
        {
            if (sample is { } s)
                lines.Add($"{name}   0x{s.BeforeQuery:X16} → 0x{s.Reply:X16}");
        }
        Add("Core", caps.Core.Mailbox);
        Add("Cache", caps.Cache.Mailbox);
        return lines.Count == 0 ? "" : "Latest Intel check  ·  before query → reply\n" + string.Join("\n", lines);
    }

    internal string Format() => FormatReport(includeDeviceDetails: true);

    // Settings already shows the CPU identity, BIOS, PawnIO package and current probe.
    internal string FormatRequestDetails() => FormatReport(includeDeviceDetails: false).TrimEnd('\r', '\n');

    private string FormatReport(bool includeDeviceDetails)
    {
        var text = new StringBuilder();
        if (includeDeviceDetails)
        {
            text.AppendLine($"UXTU Mini {Build} · {Time:O}")
                .AppendLine($"{Cpu.Name} · {Cpu.Vendor} · {Cpu.Family:X}h/{Cpu.Model:X2}h/{Cpu.Stepping} · {Platform}")
                .AppendLine($"BIOS {SystemInfo.Bios} · Windows {SystemInfo.Windows}")
                .AppendLine($"PawnIO package {SystemInfo.PawnIO} · {Driver}");
        }
        else
        {
            text.AppendLine($"Last request  ·  UXTU Mini {Build}  ·  {Time.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC")
                .AppendLine($"Windows {SystemInfo.Windows}  ·  {Platform}  ·  {Driver}");
        }
        return AppendRequest(text, Request, Results, AtSignIn, Cpu.Vendor == "GenuineIntel");
    }

    internal static string AppendRequest(StringBuilder text, TuneRequest? request,
        IReadOnlyList<OperationResult> results, bool atSignIn, bool intel)
    {
        if (atSignIn) text.AppendLine(SignInSource);
        if (request == null) text.AppendLine("Restore previous");
        if (request?.Temperature is int temperature) text.AppendLine($"Target {temperature} °C");
        if (request?.Core is int core) text.AppendLine($"Core {core} " + (intel ? "mV" : "steps"));
        if (request?.Cache is int cache) text.AppendLine($"Cache {cache} mV");
        foreach (var r in results)
        {
            text.AppendLine($"{r.Label} · {(r.Status == Outcome.Accepted ? "Accepted (unverified)" : r.Status.ToString())} · {r.Detail}");
            if (r.IntelOffset is { } v)
                text.AppendLine($"  {r.Label} mailbox · before 0x{v.Before:X8} · requested 0x{v.Requested:X8} · read back 0x{v.Observed:X8}");
        }
        return text.ToString();
    }

    // One protected, bounded history per account. A log failure must never
    // change the result of dispatch or clear a pending machine-wide lock.
    internal void Save(string path)
    {
        OperationReport[] history;
        try { history = JsonSerializer.Deserialize<OperationReport[]>(File.ReadAllText(path), Options) ?? []; }
        catch (FileNotFoundException) { history = []; }
        catch (JsonException)
        {
            // This history is diagnostic only. Never apply recovery to the
            // machine write journal, which must keep blocking on corrupt data.
            File.Move(path, path + ".invalid-" + Guid.NewGuid().ToString("N"));
            history = [];
        }
        AtomicFile.Write(path, history.TakeLast(63).Append(this).ToArray(), Options);
    }
}
