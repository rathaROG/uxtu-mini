using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml;
using System.Xml.Linq;

namespace UxtuMini.Platform;

internal sealed record SignInEvidence(string Boot, string Logon, bool Clean, string? PreviousBoot)
{
    private const int HistoryLimit = 64;
    private sealed record BootEnd(string Boot, bool? Clean, BootEnd? Next);
    private BootEnd? History { get; init; }

    // The sign-in claim still uses only the immediately preceding boot. Saved
    // voltages can refer to an older boot if Mini missed one or more sessions.
    internal bool? CleanEndOf(string boot)
    {
        if (string.IsNullOrEmpty(boot) || boot == Boot) return null;
        for (var end = History; end != null; end = end.Next)
            if (end.Boot == boot) return end.Clean;
        return boot == PreviousBoot ? Clean : null;
    }

    private const string Filter = """
        <QueryList>
          <Query Id="0">
            <Select Path="System">*[System[Provider[@Name='Microsoft-Windows-Kernel-General'] and (EventID=12 or EventID=13)]]</Select>
            <Select Path="System">*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=20]]</Select>
            <Select Path="System">*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41]]</Select>
            <Select Path="System">*[System[Provider[@Name='EventLog'] and EventID=6008]]</Select>
            <Select Path="System">*[System[Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001]]</Select>
            <Select Path="System">*[System[Provider[@Name='Microsoft-Windows-Eventlog'] and EventID=104]]</Select>
          </Query>
        </QueryList>
        """;

    private static volatile string? _lastReadFailure;
    internal static string? LastReadFailure => _lastReadFailure;

    internal static SignInEvidence? Read() => ReadFrom(WindowsLogon, static () => RecentEvents());

    internal static SignInEvidence? ReadFrom(Func<ulong> logon, Func<IEnumerable<Signal>> events)
    {
        bool readingLog = false;
        try
        {
            ulong id = logon();
            if (id == 0)
            {
                _lastReadFailure = "Windows did not provide a usable sign-in ID.";
                return null;
            }

            readingLog = true;
            var evidence = Evaluate(events(), id);
            _lastReadFailure = evidence switch
            {
                null => "The Windows System log has no usable startup history. It may be missing, cleared or malformed.",
                { PreviousBoot: null } => "The Windows System log has no previous startup record.",
                { PreviousBoot: { } boot } when evidence.CleanEndOf(boot) == null =>
                    "The previous shutdown or boot status is missing or malformed.",
                _ => null // A confirmed crash is a valid read, even though it blocks reapply.
            };
            return evidence;
        }
        catch (Exception ex)
        {
            // Never copy exception messages, paths, account IDs or event contents into diagnostics.
            _lastReadFailure = !readingLog ? "Windows could not identify the current sign-in." :
                ex.GetBaseException() switch
                {
                    UnauthorizedAccessException or System.Security.SecurityException =>
                        "Access to the Windows System log was denied.",
                    FileNotFoundException or FileLoadException or BadImageFormatException or
                        TypeLoadException or MissingMethodException =>
                        "The Windows event log component could not load. Check the .NET Desktop Runtime.",
                    XmlException => "Windows startup history contains malformed event data.",
                    var error => $"Windows could not read the System log (0x{error.HResult:X8})."
                };
            return null;
        }
    }

    private static ulong WindowsLogon()
    {
        // AuthenticationId identifies the Windows logon across process launches.
        using var identity = WindowsIdentity.GetCurrent();
        const int tokenStatistics = 10;
        int size = Marshal.SizeOf<TokenStatistics>();
        return GetTokenInformation(identity.AccessToken, tokenStatistics, out var token, size,
            out int returned) && returned == size ? token.AuthenticationId : 0;
    }

    internal readonly record struct Signal(long Record, int Id, DateTime? CreatedUtc, string? StatusXml = null);

    // Keep every System.Diagnostics.EventLog reference behind the guarded provider
    // invocation so even a missing assembly during JIT compilation is caught.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IEnumerable<Signal> RecentEvents()
    {
        var query = new EventLogQuery(null, PathType.LogName, Filter)
        {
            ReverseDirection = true,
            TolerateQueryErrors = false
        };
        using var reader = new EventLogReader(query) { BatchSize = 16 };
        while (true)
        {
            using var entry = reader.ReadEvent();
            if (entry == null) yield break;
            yield return new Signal(entry.RecordId ?? 0, entry.Id, entry.TimeCreated?.ToUniversalTime(),
                entry.Id == 20 ? entry.ToXml() : null);
        }
    }

    internal static SignInEvidence? Evaluate(IEnumerable<Signal> newestFirst, ulong authenticationId)
    {
        if (authenticationId == 0) return null;
        long last = long.MaxValue;
        var records = new List<Signal>();
        var starts = new List<(int Index, string Boot)>();
        foreach (var signal in newestFirst.Take(HistoryLimit))
        {
            // Record order survives clock corrections. The recorded timestamp only
            // namespaces the record number in case the System log is recreated.
            if (signal.Record <= 0 || signal.Record >= last || signal.Id == 104 ||
                signal.Id == 12 && signal.CreatedUtc is not { Kind: DateTimeKind.Utc, Ticks: > 0 })
            {
                // A damaged or cleared older log cannot invalidate a complete
                // newer transition, but no lookup may cross that boundary.
                if (starts.Count < 2) return null;
                break;
            }
            last = signal.Record;
            if (signal.Id == 13 && starts.Count == 0) return null; // Already shutting down.
            if (signal.Id == 12 && signal.CreatedUtc is { } time)
            {
                string id = FormattableString.Invariant($"{signal.Record:X16}-{time.Ticks:X16}");
                starts.Add((records.Count, id));
            }
            records.Add(signal);
        }

        if (starts.Count == 0) return null;
        string boot = starts[0].Boot;
        string logon = FormattableString.Invariant($"{boot}-{authenticationId:X16}");
        BootEnd? history = null;
        bool clean = false;
        int from = 0;
        for (int i = 1; i < starts.Count; i++)
        {
            // In reverse order the next OS start reports how this boot ended.
            // Kernel-Boot 20 can be flushed on either side of Kernel-General 12.
            int start = starts[i - 1].Index, older = starts[i].Index;
            int shutdown = records.FindIndex(start + 1, older - start - 1, e => e.Id == 13);
            int lastShutdown = records.FindLastIndex(older - 1, older - start - 1, e => e.Id == 13);
            int until = shutdown;
            if (shutdown < 0)
            {
                // No shutdown boundary. Reserve the nearest status for this
                // startup so it cannot make an earlier boot look clean.
                int status = records.FindIndex(from, older - from, e => e.Id == 20);
                until = Math.Max(start, status) + 1;
            }
            bool? result = Assess(records, from, until, shutdown >= 0 && shutdown == lastShutdown);
            history = new(starts[i].Boot, result, history);
            if (i == 1) clean = result == true;
            from = lastShutdown >= 0 ? lastShutdown + 1 : until;
        }
        return new(boot, logon, clean, starts.Count > 1 ? starts[1].Boot : null) { History = history };
    }

    private static bool? Assess(List<Signal> records, int from, int until, bool shutdown)
    {
        bool? result = null;
        int reports = 0;
        for (int i = from; i < until; i++)
        {
            var signal = records[i];
            if (signal.Id == 12) continue;
            if (signal.Id is 41 or 6008 or 1001) return false;
            if (signal.Id != 20) return null;
            reports++;
            result = BootStatus(signal.StatusXml);
            if (result == false) return false;
        }
        return shutdown && reports == 1 ? result : null;
    }

    private static bool? BootStatus(string? xml)
    {
        if (string.IsNullOrEmpty(xml)) return null;
        try
        {
            XNamespace ns = "http://schemas.microsoft.com/win/2004/08/events/event";
            var data = XElement.Parse(xml).Elements(ns + "EventData").Elements(ns + "Data");
            bool? Field(string name) => data.Where(field => (string?)field.Attribute("Name") == name)
                .Select(field => field.Value).ToArray() switch
                {
                    ["true" or "1"] => true,
                    ["false" or "0"] => false,
                    _ => null
                };
            return Field("LastShutdownGood") & Field("LastBootGood");
        }
        catch (XmlException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenStatistics
    {
        public ulong TokenId, AuthenticationId;
        public long ExpirationTime;
        public int TokenType, ImpersonationLevel;
        public uint DynamicCharged, DynamicAvailable, GroupCount, PrivilegeCount;
        public ulong ModifiedId;
    }

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        out TokenStatistics buffer, int length, out int returned);
}
