using System;
using System.ComponentModel;
using System.Globalization;
using UxtuMini.Core;
using UxtuMini.Platform;

namespace UxtuMini;

internal sealed class DraftField : INotifyPropertyChanged
{
    internal DraftField(string title, string unit, ControlRange range, bool temperature = false,
        int? saved = null, int? lastSent = null, bool review = false, bool cleared = false)
    {
        Title = title;
        Unit = unit;
        Range = range;
        IsTemperature = temperature;
        if (saved is int stored && !range.Allows(stored)) saved = null;
        Saved = saved;
        bool retest = review && range.Available && !temperature;
        if (retest)
            history = "Enter an offset to test";
        else if (saved is int previous)
        {
            // A rounded mV reading can hide a one-step change in Intel's offset.
            bool rounded = !temperature && previous < 0 && range.Current == previous && !range.ExactOffset;
            NeedsReplay = range.Current is int live ? live != previous || rounded : lastSent != previous;
            if (range.Current is null)
                history = lastSent == previous ? $"Last sent {Format(previous)} {unit} · unverified" :
                    $"Saved {Format(previous)} {unit} · current setting unknown";
            else if (rounded)
                history = "Readback rounded · exact offset differs";
            else if (range.Current != previous)
                history = $"Saved {Format(previous)} {unit}";
        }

        // A flagged voltage needs explicit input even when the CPU still
        // reports the previous value. Keep the blank slider at zero.
        // After Reset an unreadable target is unknown. A zero would imply a reading.
        startsBlank = retest || (temperature || cleared) && range.Available && range.Current is null && saved is null;
        original = retest ? 0 : saved ?? (range.Current is int n && range.Allows(n) ? n : temperature ? range.Min : 0);
        value = original;
        text = startsBlank ? "" : value.ToString(CultureInfo.InvariantCulture);
        Valid = !startsBlank;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Title { get; }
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
    private bool linked, partialThermal;
    internal void SetResult(FieldResult? result, FieldResult? pair = null, bool partial = false)
    {
        individual = result;
        combined = pair;
        partialThermal = partial;
        resultInput = Text;
    }

    internal void SetLinked(bool value)
    {
        if (linked == value) return;
        linked = value;
        if (combined != null) Notify();
    }

    // A badge describes the completed request. Don't label a new edit as
    // verified, even if the last request happened to use the same domain.
    public FieldResult? Result => !HasError && Text == resultInput ? (linked ? combined : individual) : null;
    public bool HasResult => Result != null;
    public string? Note
    {
        get
        {
            string? hint = !Range.Available ? Range.Unavailable :
                HasError ? $"Enter a whole number between {Range.Min} and {Range.Max}." :
                Range.Current is int active ? $"Read back {Format(active)} {Unit}" : null;
            string? message = Result?.Message;
            if (partialThermal && !HasError && message == null)
                message = "Only part of the last limit was accepted. The effective target is unknown.";
            if (!string.IsNullOrEmpty(message))
                hint = string.IsNullOrEmpty(hint) ? message : $"{hint.TrimEnd('.')} · {message}";
            if (string.IsNullOrEmpty(hint)) return history;
            return history is null ? hint : $"{hint.TrimEnd('.')} · {history}";
        }
    }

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
    private readonly bool voltageNeedsReview;

    public Draft(Capabilities caps, bool intel, TuneRequest? lastSent = null, TuneRequest? saved = null,
        bool reviewVoltage = false, bool? reviewCache = null, bool offsetsCleared = false)
    {
        var core = caps.Core;
        var cache = caps.Cache;
        CanLink = intel && core.Available && cache.Available;
        CacheOnly = intel && !core.Available && cache.Available;
        bool cacheFlagged = intel && (reviewCache ?? reviewVoltage);
        voltageNeedsReview = reviewVoltage || cacheFlagged;
        Voltage = new(CacheOnly ? "Cache" : intel ? "Core" : "All cores", intel ? "mV" : "steps",
            CacheOnly ? cache : core, saved: CacheOnly ? saved?.Cache : saved?.Core,
            lastSent: CacheOnly ? lastSent?.Cache : lastSent?.Core,
            review: CacheOnly ? cacheFlagged : reviewVoltage, cleared: offsetsCleared);
        Cache = new("Cache", "mV", cache, saved: saved?.Cache, lastSent: lastSent?.Cache,
            review: cacheFlagged, cleared: offsetsCleared);
        Thermal = new("Max CPU temperature", "°C", caps.Temperature, temperature: true,
            saved: saved?.Temperature, lastSent: lastSent?.Temperature);
        // Do not infer consent for Cache from a Core retest. The user can
        // still explicitly link the pair before entering an offset.
        Split = CanLink && (voltageNeedsReview || core.Current != cache.Current || Voltage.Text != Cache.Text);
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
            Voltage.SetLinked(CanLink && !split);
        }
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
            !voltageNeedsReview && field.Saved < 0 && field.NeedsReplay ? field.Saved : null;
        int? core = CacheOnly ? null : Offset(Voltage);
        int? cache = CacheOnly || Split || Cache.Saved == Voltage.Saved ? Offset(Cache) : null;
        int? limit = Thermal.NeedsReplay || verifyLimit && core == null && cache == null ? Thermal.Saved : null;
        return core == null && cache == null && limit == null ? null : new(limit, core, cache);
    }
}
