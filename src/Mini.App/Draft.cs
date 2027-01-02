using System;
using System.ComponentModel;
using System.Globalization;
using UxtuMini.Core;
using UxtuMini.Platform;

namespace UxtuMini;

internal sealed class DraftField : INotifyPropertyChanged
{
    internal DraftField(string title, string unit, ControlRange range, bool temperature = false,
        int? saved = null, int? lastSent = null, bool cleared = false)
    {
        this.title = title;
        Unit = unit;
        Range = range;
        IsTemperature = temperature;
        if (saved is int stored && !range.Allows(stored)) saved = null;
        Saved = saved;
        if (saved is int previous)
        {
            // A rounded mV reading can hide a one-step change in Intel's offset.
            bool rounded = !temperature && previous < 0 && range.Current == previous && !range.ExactOffset;
            NeedsReplay = range.Current is int live ? live != previous || rounded : lastSent != previous;
            if (range.Current is null)
                history = lastSent == previous ? $"Last sent {Format(previous)} {unit} · Unverified" :
                    $"Saved {Format(previous)} {unit} · current setting unknown";
            else if (rounded)
                history = "Readback rounded · exact offset differs";
            else if (range.Current != previous)
                history = $"Saved {Format(previous)} {unit}";
        }

        // After Reset an unreadable target is unknown. A zero would imply a reading.
        startsBlank = (temperature || cleared) && range.Available && range.Current is null && saved is null;
        original = saved ?? (range.Current is int n && range.Allows(n) ? n : temperature ? range.Min : 0);
        value = original;
        text = startsBlank ? "" : value.ToString(CultureInfo.InvariantCulture);
        Valid = !startsBlank;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private readonly string title;
    public string Title => linkedCache != null ? "Voltage offset" : title;
    public string Unit { get; }
    public string Role => IsTemperature ? "Temperature" : "Voltage";
    public bool IsTemperature { get; }
    public int? Saved { get; }
    internal bool NeedsReplay { get; }
    public ControlRange Range { get; }
    public string MinText => Display(Range.Min);
    public string MaxText => Display(Range.Max);
    public string Display(int number) => Format(number) + (IsTemperature ? " °C" : "");
    public static string Format(int n) => n.ToString(CultureInfo.InvariantCulture).Replace("-", "−");
    public string Summary => Title + "   " + (Valid ? $"{Format(value)} {Unit}" : "—");
    public bool AwaitingInput => startsBlank && text.Length == 0;
    public bool HasError => !Valid && !AwaitingInput;
    private FieldResult? individual, combined;
    private string? resultInput;
    private DraftField? linkedCache;
    private bool partialThermal;
    internal void SetResult(FieldResult? result, FieldResult? pair = null, bool partial = false)
    {
        individual = result;
        combined = pair;
        partialThermal = partial;
        resultInput = Text;
    }

    internal void SetLinked(DraftField? cache)
    {
        if (linkedCache == cache) return;
        linkedCache = cache;
        Notify();
    }

    // A badge describes the completed request. Don't label a new edit as
    // verified, even if the last request happened to use the same domain.
    public FieldResult? Result => !HasError && Text == resultInput ? (linkedCache != null ? combined : individual) : null;
    public bool HasResult => Result != null;
    public string? CurrentText
    {
        get
        {
            if (!Range.Available || Range.Current is not int active || Result?.Status == Outcome.Failed ||
                Valid && active == value) return null;
            string label = IsTemperature ? "Current limit" : "Current";
            return $"{label} {Format(active)} {Unit}";
        }
    }
    public bool HasCurrentText => CurrentText != null;

    internal bool UnavailableExplained { private get; set; }
    public string? Note
    {
        get
        {
            string? hint = !Range.Available && !(UnavailableExplained && HasResult) ? Range.Unavailable :
                HasError ? $"Enter a whole number between {Range.Min} and {Range.Max}." : null;
            string? message = Result?.Note;
            if (partialThermal && !HasError && message == null)
                message = "Only part of the last limit was accepted. The effective target is unknown.";
            hint = Join(hint, message);
            if (linkedCache is { Range.Current: int cache } && cache != Range.Current)
                hint = Join(hint, $"Cache currently {Format(cache)} mV");
            else if (linkedCache is { Range.Current: < 0, Range.ExactOffset: false } && Range.ExactOffset)
                hint = Join(hint, "Cache readback rounded · exact offset differs");
            return Join(hint, history);
        }
    }

    private static string? Join(string? first, string? second) =>
        string.IsNullOrEmpty(first) ? second : string.IsNullOrEmpty(second) ? first : $"{first.TrimEnd('.')} · {second}";

    private readonly string? history;
    private readonly bool startsBlank;
    private readonly int original;
    private int value;
    private string text;
    public bool Valid { get; private set; }
    public bool HasNote => !string.IsNullOrEmpty(Note);
    public bool Edited => Range.Available && (startsBlank ? !AwaitingInput : original != value || !Valid);
    public int? Change => Edited && Valid ? value : null;
    public string Text
    {
        get => text;
        set
        {
            if (!Range.Available || value == text) return;
            text = value;
            Valid = int.TryParse(value.Replace('−','-'), NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out int n) && Range.Allows(n);
            if (Valid) this.value = n;
            else if (AwaitingInput) this.value = original;
            Notify();
        }
    }
    public double SliderValue
    {
        get => value;
        set
        {
            if (!Range.Available || value == this.value) return;
            Text = ((int)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
        }
    }
    public void Step(int delta) => Text = Math.Clamp(value + delta, Range.Min, Range.Max).ToString();
    public void Discard()
    {
        value = original;
        text = startsBlank ? "" : value.ToString(CultureInfo.InvariantCulture);
        Valid = !startsBlank;
        Notify();
    }
    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}

internal sealed class Draft
{
    public Draft(Capabilities caps, bool intel, TuneRequest? lastSent = null, TuneRequest? saved = null,
        bool offsetsCleared = false)
    {
        var core = caps.Core;
        var cache = caps.Cache;
        CanLink = intel && core.Available && cache.Available;
        CacheOnly = intel && !core.Available && cache.Available;
        string title = !intel ? "Curve Optimizer" : CacheOnly ? "Cache offset" :
            core.Available ? "Core offset" : "Voltage offset";
        Voltage = new(title, intel ? "mV" : "steps",
            CacheOnly ? cache : core, saved: CacheOnly ? saved?.Cache : saved?.Core,
            lastSent: CacheOnly ? lastSent?.Cache : lastSent?.Core,
            cleared: offsetsCleared);
        Cache = new("Cache offset", "mV", cache, saved: saved?.Cache, lastSent: lastSent?.Cache,
            cleared: offsetsCleared);
        Thermal = new("Temperature limit", "°C", caps.Temperature, temperature: true,
            saved: saved?.Temperature, lastSent: lastSent?.Temperature);
        Split = CanLink && (core.Current != cache.Current || Voltage.Text != Cache.Text);
    }
    public DraftField Voltage { get; }
    public DraftField Cache { get; }
    public DraftField Thermal { get; }
    public bool CanLink { get; }
    public bool CacheOnly { get; }
    private bool split;
    public bool Split
    {
        get => split;
        set
        {
            split = value;
            Voltage.SetLinked(CanLink && !split ? Cache : null);
        }
    }

    // Keep unsent text in memory even if a probe temporarily loses a control.
    // Bind offsets by domain so a Core edit cannot become a Cache edit on wake.
    private string? pendingTemperature, pendingCore, pendingCache;

    internal void ForgetUnavailableEdits() => pendingTemperature = pendingCore = pendingCache = null;

    internal void KeepEdits(Draft old)
    {
        static string? Restore(DraftField? field, string? text)
        {
            if (field?.Range.Available != true) return text;
            if (text != null) field.Text = text;
            return null;
        }
        var thermal = old.Thermal.Edited ? old.Thermal.Text : old.pendingTemperature;
        var core = !old.CacheOnly && old.Voltage.Edited ? old.Voltage.Text : old.pendingCore;
        var cache = old.CacheOnly && old.Voltage.Edited ? old.Voltage.Text :
            old.Split && old.Cache.Edited ? old.Cache.Text :
            old.CanLink && !old.Split && old.Voltage.Edited ? old.Voltage.Text : old.pendingCache;

        pendingTemperature = Restore(Thermal, thermal);
        if (CanLink)
            Split = old.CanLink ? old.Split : core != null || cache != null || Split;
        pendingCore = Restore(CacheOnly ? null : Voltage, core);
        if (!CanLink || Split) pendingCache = Restore(CacheOnly ? Voltage : Cache, cache);
    }

    internal void ShowResults(OperationReport? report, bool partialThermal, PreviousIntelRequest? previous)
    {
        FieldResult? ResultFor(VoltageDomain? domain, DraftField field) =>
            report != null ? FieldResult.For(report, domain, field) :
            previous != null ? FieldResult.FromPrevious(previous, domain, field) : null;

        Thermal.SetResult(ResultFor(null, Thermal), partial: partialThermal);
        var core = ResultFor(VoltageDomain.Core, Voltage);
        var cache = ResultFor(VoltageDomain.Cache, CacheOnly ? Voltage : Cache);
        Cache.SetResult(cache);
        var pair = FieldResult.Linked(core, cache);
        // Never promote a partial match to Verified for a linked pair. Keep
        // the matching result available if the user splits the two rows.
        if (previous != null && pair?.Status == Outcome.Verified && CanLink &&
            (previous.Request.Core != null && core == null || previous.Request.Cache != null && cache == null ||
             cache != null && Voltage.Text != Cache.Text)) pair = null;
        // An unknown write can temporarily disable both controls, leaving a
        // single voltage row. Keep both results accessible there as well.
        Voltage.SetResult(CacheOnly ? cache : !CanLink && cache != null ? pair : core, pair);
    }
    public bool IsValid => !Voltage.HasError && !Thermal.HasError && (!Split || !Cache.HasError);
    public int Count => (Voltage.Edited ? 1 : 0) + (Split && Cache.Edited ? 1 : 0) + (Thermal.Edited ? 1 : 0);
    public TuneRequest Build() => new(Thermal.Change, CacheOnly ? null : Voltage.Change,
        Split ? Cache.Change : CanLink || CacheOnly ? Voltage.Change : null);

    // This is a separate, explicitly confirmed action. Never merge saved inputs
    // into an edit, mirror a value into another domain or replay a hidden offset.
    public TuneRequest? SavedRequest(bool verifyLimit)
    {
        if (Count != 0 || !IsValid) return null;
        // A previous zero is not permission to replace a BIOS offset on the next boot.
        int? Offset(DraftField field) =>
            field.Saved < 0 && field.NeedsReplay ? field.Saved : null;
        int? core = CacheOnly ? null : Offset(Voltage);
        int? cache = CacheOnly || Split || Cache.Saved == Voltage.Saved ? Offset(Cache) : null;
        int? limit = Thermal.NeedsReplay || verifyLimit && core == null && cache == null ? Thermal.Saved : null;
        return core == null && cache == null && limit == null ? null : new(limit, core, cache);
    }
}
