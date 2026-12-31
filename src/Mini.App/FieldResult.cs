using System;
using System.Linq;
using UxtuMini.Core;
using UxtuMini.Platform;

namespace UxtuMini;

// A report can contain two AMD temperature commands or two linked Intel
// offsets. Keep every operation in the report, summarize only for display.
internal sealed record FieldResult(Outcome Status, string? Message, string Details)
{
    public string Badge => Status == Outcome.NotSent ? "Not sent" : Status.ToString();
    public string Tooltip => Details;
    private string? PreviousTarget { get; init; }

    private static int Severity(Outcome value) => value switch
    {
        Outcome.Unknown => 5,
        Outcome.Failed => 4,
        Outcome.NotSent => 3,
        Outcome.Skipped => 2,
        Outcome.Accepted => 1,
        _ => 0
    };

    internal static bool IsGeneral(OperationResult result) =>
        result.Domain == null && result.Label is "CPU" or "Recovery" or "Restore";

    private static int? Target(TuneRequest? request, VoltageDomain? domain) => domain switch
    {
        VoltageDomain.Core => request?.Core,
        VoltageDomain.Cache => request?.Cache,
        _ => request?.Temperature
    };

    private static bool MatchesReadback(DraftField field, int? target) =>
        field.Range.Current is int current &&
        (target == null || target == current && (current >= 0 || field.Range.ExactOffset));

    internal static FieldResult? FromPrevious(PreviousIntelRequest previous, VoltageDomain? domain, DraftField field)
    {
        if (Target(previous.Request, domain) is not int target ||
            !field.Range.Allows(target) || field.AwaitingInput) return null;
        var result = previous.Results.FirstOrDefault(r => r.Domain == domain && !IsGeneral(r));
        if (result == null) return null;

        // A failure can leave an earlier saved value in the editor. Name the
        // attempted target, and never describe a historical success as a new apply.
        string value = $"{DraftField.Format(target)} {field.Unit}";
        string? note = result.Status switch
        {
            Outcome.Verified when field.Saved == target && MatchesReadback(field, target) => "Matches previous request",
            Outcome.Failed => $"Previous request for {value} failed",
            Outcome.Skipped => $"Previous request for {value} skipped",
            _ => null
        };
        if (note == null) return null;
        var details = previous.Heading + Environment.NewLine +
            (previous.AtSignIn ? OperationReport.SignInSource + Environment.NewLine : "") +
            $"{result.Label} · {value} · {result.Status} · {result.Detail}";
        return new(result.Status, note, details) { PreviousTarget = value };
    }

    internal static FieldResult? For(OperationReport report, VoltageDomain? domain, DraftField field)
    {
        int? target = Target(report.Request, domain);
        if (target == null && report.Request != null) return null;
        var operations = report.Results.Where(r => !IsGeneral(r) && r.Domain == domain).ToArray();
        // Preflight can fail for the whole request before the adapter returns
        // domain results. Never attach that failure to an unrelated slider.
        if (operations.Length == 0 && target != null)
            operations = report.Results.Where(IsGeneral).ToArray();
        if (operations.Length == 0) return null;

        var result = operations.MaxBy(r => Severity(r.Status))!;
        var details = string.Join(Environment.NewLine, operations.Select(r =>
            $"{r.Label} · {(r.Status == Outcome.NotSent ? "Not sent" : r.Status)} · {r.Detail}"));
        if (report.AtSignIn) details = OperationReport.SignInSource + Environment.NewLine + details;
        // A later probe can show that a previously verified value has drifted.
        if (result.Status == Outcome.Verified && !MatchesReadback(field, target)) return null;

        var message = result.Status switch
        {
            Outcome.Verified when report.Request == null => "Restored",
            Outcome.Verified => result.Message ?? "Applied",
            // Last sent and unverified are already part of the AMD field note.
            Outcome.Accepted => null,
            _ => result.Message ?? result.Detail
        };
        if (result.IntelOffset != null && message != null)
            message = message.Replace(" -", " −", StringComparison.Ordinal);
        if (operations.Any(r => r.Status == Outcome.Accepted) && result.Status != Outcome.Accepted)
            message = "Only part of the limit was accepted. " + message;
        if (result.Status == Outcome.Unknown && field.Range.Available)
            message += " Restart Windows before another change.";
        return new(result.Status, message, details);
    }

    internal static FieldResult? Linked(FieldResult? core, FieldResult? cache)
    {
        if (core == null && cache == null) return null;
        if (core == null || cache == null)
        {
            var single = (core ?? cache)!;
            string scope = core == null ? "Cache only" : "Core only";
            return single with { Message = single.Message == null ? scope : $"{scope} · {single.Message}" };
        }

        static string Describe(string name, FieldResult item)
        {
            if (item.PreviousTarget != null)
                return $"{name} {item.PreviousTarget} {item.Badge.ToLowerInvariant()}";
            if (item.Status == Outcome.Skipped) return $"{name} skipped";
            var text = string.IsNullOrEmpty(item.Message) ? item.Badge : item.Message;
            return $"{name} {char.ToLowerInvariant(text[0])}{text[1..].TrimEnd('.')}";
        }
        var worst = Severity(core.Status) >= Severity(cache.Status) ? core : cache;
        string? message = core.Message;
        if (core.Status != cache.Status || core.Message != cache.Message)
        {
            message = $"{Describe("Core", core)} · {Describe("Cache", cache)}";
            if (core.PreviousTarget != null) message = "Previous request · " + message;
        }
        return new(worst.Status, message, core.Details + Environment.NewLine + cache.Details);
    }
}
