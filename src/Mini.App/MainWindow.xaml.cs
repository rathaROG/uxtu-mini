using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using UxtuMini.Core;
using UxtuMini.Core.Intel;
using UxtuMini.Overlay;
using UxtuMini.Platform;

namespace UxtuMini;

public partial class MainWindow : Window
{
    private readonly Preferences prefs;
    private readonly Action? savePreferences;
    private readonly OverlayController overlay;
    private readonly CpuIdentity cpu;
    private readonly ICpuAdapter device;
    private readonly SessionJournal journal;
    private readonly ResetServices resetServices;
    private OperationReport? report;
    private PreviousIntelRequest? previousRequest;
    private readonly TuningSession session;
    private readonly Func<DriverState> driverCheck;
    private readonly bool simulated;
    private readonly bool startInTray;
    private readonly Func<bool>? simulatedTray;
    private readonly Func<string>? simulatedDeviceDetails;
    private readonly bool intel;
    private Tray? tray;
    private Draft? draft;
    private string? resetToken, resetBlockedReason;
    private bool ready, busy, exiting, closed, suspended, recheckPending, started, checkingStartup;
    private volatile bool maintenanceRequested;
    private bool Stopping => closed || maintenanceRequested;
    private bool voltageNeedsReview, legacyVoltageReview;
    private volatile int powerGeneration;
    private TuneRequest sentSinceWake = new(), beforeSleep = new();
    private bool initialTrayStatus;
    private Capabilities? capabilities;

    internal MainWindow(Preferences preferences, bool startup, CpuIdentity? testCpu = null,
        ICpuAdapter? simulation = null, Func<DriverState>? simulatedDriver = null, Func<bool>? simulatedTray = null,
        SessionJournal? simulatedJournal = null, SignInServices? simulatedSignIn = null,
        Func<string>? simulatedDeviceDetails = null, ResetServices? simulatedReset = null, Action? simulatedSave = null)
    {
        simulated = simulation != null;
        ScreenWorkArea = simulated ? null : MonitorBounds.WorkArea;
        resetServices = simulated ? simulatedReset ?? ResetServices.Simulated : ResetServices.Windows;
        startupLaunch = startup;
        signInServices = simulated ? simulatedSignIn : SignInServices.Windows;
        this.simulatedTray = simulated ? simulatedTray ?? (() => true) : null;
        this.simulatedDeviceDetails = simulatedDeviceDetails;
        startInTray = startup && preferences.StartInTray;
        cpu = simulated ? testCpu ?? throw new ArgumentNullException(nameof(testCpu)) : CpuDetection.Read();
        intel = cpu.Vendor == "GenuineIntel";
        device = simulation ?? SystemInfo.Create(cpu);
        driverCheck = simulated ? simulatedDriver ?? (() => DriverState.Ready) : PawnStatus.Check;
        journal = simulated ? simulatedJournal ?? SessionJournal.Simulated() : new SessionJournal();
        if (signInServices != null) journal.Evidence = signInServices.Evidence;
        session = new(device, cpu, journal, simulated ? () => null : SystemInfo.Conflict);
        prefs = preferences;
        savePreferences = simulated ? simulatedSave : prefs.Save;
        InitializeComponent();
        InitializeWindowPlacement();
        InitializeReapplyOptions();
        BuildLabel.Text = OperationReport.Version;
        CpuName.Text = Regex.Replace(cpu.Name.Replace("(R)", "").Replace("(TM)", "").Replace("(tm)", ""),
            @"(\s+\d+-Core Processor|\s+CPU\b|\s+@|\s+(?:with|w/)\s+Radeon).*", "", RegexOptions.IgnoreCase).Trim();
        overlay = new(this, prefs.Overlay, simulated, CpuName.Text);
        overlay.Changed += DisplayOverlay;
        overlay.SettingsChanged += () => { prefs.Overlay = overlay.Options; Save(); };

        CpuName.ToolTip = cpu.Name;
        DriverStatus.Text = "Checking PawnIO…";
        EditPanel.IsEnabled = false;
        SetDraft(new Draft(new MonitorOnly("").Probe(), intel));
        VoltageRow.SwitchMode += SwitchVoltage;
        StartTray.IsChecked = prefs.StartInTray;
        CloseChoice.SelectedIndex = prefs.CloseMode == "Exit" ? 1 : 0;
        ThemeChoice.SelectedIndex = prefs.Theme switch { "Dark" => 1, "Light" => 2, _ => 0 };
        ColorChoice.ItemsSource = Theme.Vibes;
        ColorChoice.SelectedItem = Theme.FindVibe(prefs.ColorVibe);
        ready = true;
        ShowReapply();

        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Normal) awaitingRestore = true;
            else Dispatcher.InvokeAsync(FinishRestore, DispatcherPriority.Loaded);
            MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
            if (WindowState == WindowState.Minimized && TrayAvailable) Hide();
            overlay.SetMainVisible(IsVisible && WindowState != WindowState.Minimized);
        };
        IsVisibleChanged += (_, _) => overlay.SetMainVisible(IsVisible && WindowState != WindowState.Minimized);
        LocationChanged += (_, _) => FitWindowToScreen(moving: true);
        DpiChanged += (_, _) => FitWindowToScreen();
        Closing += HandleClose;
        Closed += (_, _) =>
        {
            closed = true;
            if (!maintenanceRequested) ExitingNormally?.Invoke();
            CancelCountdown("Mini exited.");
            reapplyNotification.Close();
            if (!simulated && tray != null)
            {
                SystemEvents.PowerModeChanged -= PowerChanged;
                SystemEvents.SessionEnding -= SessionEnding;
                SystemEvents.UserPreferenceChanged -= AppearanceChanged;
            }
            tray?.Dispose();
            overlay.Dispose();
            device.Dispose();
        };
    }

    internal bool TrayAvailable => tray?.IsRegistered == true;
    internal event Action? ExitingNormally;

    // The installer listener runs on a worker. Veto new work immediately,
    // including an OK click returning from a nested confirmation message loop.
    internal void CloseForMaintenance()
    {
        maintenanceRequested = true;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(CloseForMaintenance, DispatcherPriority.Send);
            return;
        }
        if (closed) return;
        StopRepeating();
        var pending = countdown;
        countdown = null;
        pending?.Cancel();
        foreach (var dialog in OwnedWindows.OfType<ResetDialog>().ToArray()) dialog.Close();
        IsEnabled = false;
        FinishMaintenance();
    }

    // A dispatched operation owns the adapter through journal completion.
    // Exit through normal WPF cleanup as soon as the active work releases it.
    private void FinishMaintenance()
    {
        if (maintenanceRequested && !closed && !busy && !checkingStartup) Exit();
    }

    internal void Start()
    {
        if (started || Stopping) return;
        started = true;
        ContentRendered += OnFirstFrame;
        if (startInTray)
        {
            // Tray callbacks and global shortcuts need an HWND, not a visible
            // window. Show followed by Hide in Loaded races WPF's first paint.
            new WindowInteropHelper(this).EnsureHandle();
            StartServices();
            _ = CheckTrayAccessAsync(RunSignInAsync());
        }
        else ShowAndFit();
    }

    private void StartServices()
    {
        if (tray != null || Stopping) return;
        tray = new(this, Open, overlay.Toggle, Exit, simulatedTray);
        tray.RegistrationChanged += () =>
        {
            if (!TrayAvailable && !IsVisible) _ = CheckTrayAccessAsync();
        };
        if (!simulated)
        {
            SystemEvents.PowerModeChanged += PowerChanged;
            SystemEvents.SessionEnding += SessionEnding;
            SystemEvents.UserPreferenceChanged += AppearanceChanged;
        }
        overlay.SetMainVisible(IsVisible && WindowState != WindowState.Minimized);
        overlay.Start();
    }

    private async Task CheckTrayAccessAsync(Task? startup = null)
    {
        // Give Explorer time to start or restart. Never leave Mini inaccessible
        // if registration keeps failing, and never hide a manually opened window.
        await Task.Delay(TimeSpan.FromSeconds(15));
        // A slow Welcome screen can also delay Explorer. Don't race the
        // sign-in prompt with a fallback Open and its first sensor refresh.
        if (startup != null && !closed && !TrayAvailable && !IsVisible) await startup;
        if (!closed && !TrayAvailable && !IsVisible) Open();
    }

    private void OnFirstFrame(object? sender, EventArgs e)
    {
        ContentRendered -= OnFirstFrame;
        Dispatcher.InvokeAsync(async () =>
        {
            if (Stopping) return;
            StartServices();
            // The reapply controls are visible on Home. Read startup state
            // there too, without waiting on Task Scheduler to reserve a logon.
            var load = startupLaunch && !signInChecked && signInServices != null
                ? RunSignInAsync(loadControls: true) : RefreshAsync();
            if (!simulated) _ = UpdateStartupAsync();
            await load;
        }, DispatcherPriority.Background);
    }

    private bool controlsUnavailable, readingDeviceDetails;
    private string mailboxDetails = "";
    private const string CheckingSystemDetails = "Checking system details…";
    private string systemDetails = CheckingSystemDetails;

    private void ShowDeviceDetails()
    {
        CopyDetailsButton.IsEnabled = systemDetails != CheckingSystemDetails;
        string identity = $"{cpu.Name} · Family {cpu.Family:X}h · Model {cpu.Model:X2}h";
        string text = identity + "\n" + systemDetails;
        if (currentDriver is not (null or DriverState.Ready)) text += "\n" + DriverStatus.Text;
        if (currentDriver == DriverState.Ready && controlsUnavailable && DriverAdvice.Text.Length > 0)
            text += "\n" + DriverAdvice.Text;
        string? issue = signInServices == null ? null : SignInEvidence.LastReadFailure;
        if (issue != null) text += "\n" + issue;
        if (mailboxDetails.Length > 0) text += "\n\n" + mailboxDetails;
        if (report != null) text += "\n\n" + report.FormatRequestDetails();
        else if (previousRequest != null) text += "\n\n" + previousRequest.FormatRequestDetails();
        if (DeviceInfo.Text != text)
        {
            DeviceInfo.Text = text;
            CopyFeedback.Text = "";
        }
        ShowDeviceSummary(issue);
    }

    private async Task LoadDeviceDetailsAsync()
    {
        // Navigation only reads system metadata. CPU samples come from the
        // latest controls refresh and can change while the Windows query runs.
        ShowDeviceDetails();
        if (readingDeviceDetails) return;
        readingDeviceDetails = true;
        try
        {
            systemDetails = simulated
                ? simulatedDeviceDetails?.Invoke() ?? "System details unavailable"
                : await Task.Run(() =>
                {
                    var info = SystemInfo.Diagnostics();
                    return $"PawnIO package {info.PawnIO}  ·  BIOS {info.Bios}\n" + SystemInfo.SecurityStatus();
                });
        }
        catch (Exception) when (!simulated) { systemDetails = "System details unavailable"; }
        finally { readingDeviceDetails = false; }
        if (!closed && SettingsPane.Visibility == Visibility.Visible) ShowDeviceDetails();
    }

    private void AppearanceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color
            or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Accessibility)
            Dispatcher.InvokeAsync(() => { if (!closed) Theme.Apply(prefs.Theme, prefs.ColorVibe); });
    }

    private async Task<T> RunExclusive<T>(Func<T> work)
    {
        if (simulated) return work();
        if (!await HardwareAccess.Gate.WaitAsync(TimeSpan.FromSeconds(5)))
            throw new HardwareBusyException("The sensor reader is busy. Check again in Settings.");
        try { return await Task.Run(() => SystemInfo.Exclusive(work)); }
        finally { HardwareAccess.Gate.Release(); }
    }

    private void SessionEnding(object sender, Microsoft.Win32.SessionEndingEventArgs e) =>
        Dispatcher.InvokeAsync(() => CancelCountdown("Windows is signing out."), DispatcherPriority.Send);

    private void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.StatusChange) return;
        Dispatcher.InvokeAsync(() => HandlePowerChangeAsync(e.Mode));
    }

    internal async Task HandlePowerChangeAsync(PowerModes mode)
    {
        if (Stopping || mode == PowerModes.StatusChange) return;
        CancelCountdown("The power state changed.");
        if (!recheckPending) beforeSleep = sentSinceWake;
        sentSinceWake = new();
        powerGeneration++;
        suspended = mode == PowerModes.Suspend;
        recheckPending = true;
        EditPanel.IsEnabled = ApplyButton.IsEnabled = ResetButton.IsEnabled = false;
        if (!busy && !suspended) await RefreshAsync();
    }

    internal async Task RefreshAsync(bool keepEdits = false, bool repeating = false)
    {
        if (busy || Stopping || suspended) return;
        if (simulated && !started) overlay.Start();
        bool resumed = recheckPending;
        if (resumed)
        {
            recheckPending = false;
            session.Invalidate();
            report = null;
            resetToken = null;
        }
        Busy(true, repeating ? null : "Checking controls…", keepEditor: repeating && !resumed);
        DriverState state = DriverState.Unavailable;
        Capabilities caps;
        TuneRequest? last = null, saved = null;
        PreviousIntelRequest? history = null;
        ReapplyChoices choices = new(new());
        bool reviewCore = false, reviewCache = false, legacyReview = false;
        string? resetBlock = null;
        string? approvalProblem = null;
        TuneRequest? interrupted = null, paused = null;
        SignInPlan? approved = null;
        string? resetCandidate = null;
        bool partial = false, offsetsCleared = false;
        Func<int?>? packageTemperature = null;
        bool readHistory = false;
        string? ReadHistory()
        {
            readHistory = true;
            string? reason = resetBlock = journal.BlockReason();
            if (reason == null)
            {
                if (signInServices != null) journal.CheckShutdown(cpu, signInServices.Evidence);
                legacyReview = journal.NeedsUpgradeReview(cpu);
                reviewCore = journal.ReviewFor(cpu, VoltageDomain.Core);
                reviewCache = journal.ReviewFor(cpu, VoltageDomain.Cache);
                interrupted = journal.InterruptedVoltage(cpu);
                saved = journal.SavedFor(cpu);
                approved = journal.ApprovedFor(cpu);
                paused = journal.PausedFor(cpu);
                // A manual launch can precede the scheduled sign-in instance.
                // Validate existing consent without authorizing any saved inputs.
                approvalProblem = approved?.ApprovalProblem(journal, cpu);
                if (approvalProblem != null)
                {
                    journal.SetApproval(cpu, null);
                    approved = null;
                }
                resetCandidate = journal.ResetToken(cpu);
                offsetsCleared = journal.OffsetsCleared(cpu);
                if (report == null) history = journal.PreviousIntelRequestFor(cpu);
            }
            return reason;
        }
        try
        {
            caps = await RunExclusive(() =>
            {
                state = driverCheck();
                string? reason = ReadHistory();
                if (state != DriverState.Ready) reason = state.Describe();
                if (reason == null && !simulated) reason = SystemInfo.Conflict();
                if (reason != null) return new MonitorOnly(reason).Probe();
                var controls = device.Probe();
                if (!simulated && device is IntelAdapter adapter)
                    packageTemperature = adapter.ReadPackageTemperature;
                last = journal.LastFor(cpu);
                choices = SignInPlan.Choices(journal, cpu, controls);
                partial = journal.PartialFor(cpu);
                return controls;
            });
        }
        catch (Exception ex)
        {
            caps = new MonitorOnly(ex.Message).Probe();
            if (!readHistory && !closed)
            {
                // A busy reader can block probing but should not make a
                // still-approved plan disappear from Home or the tray.
                try { await WithJournal(ReadHistory); }
                catch (Exception) { /* The journal itself is unavailable. Leave controls disabled. */ }
            }
        }
        if (closed) return;
        overlay.SetPackageTemperature(packageTemperature);
        ShowAvailability(state, caps);
        // The recovery panel explains the driver gate once.
        if (state != DriverState.Ready) caps = new MonitorOnly("").Probe();
        capabilities = caps;
        resetToken = resetCandidate;
        resetBlockedReason = resetBlock;
        // A recheck after wake must not resurrect the results cleared on resume.
        previousRequest = powerGeneration == 0 ? history : null;
        mailboxDetails = OperationReport.DescribeProbe(caps);
        if (SettingsPane.Visibility == Visibility.Visible) _ = LoadDeviceDetailsAsync();
        approval = approved;
        if (approved != null && approved.ReapplySeconds != prefs.ReapplySeconds)
        {
            prefs.ReapplySeconds = approved.ReapplySeconds;
            RefreshReapplySeconds();
        }
        pausedReapply = paused;
        eligible = choices;
        if (approval != null || paused != null || resumed || controlsUnavailable || choices.Targets == new TuneRequest())
            choosingReapply = false;
        if (approvalProblem != null) ReapplyOff(SignInPlan.DisabledMessage + " " + approvalProblem);
        else if (!startupLaunch && !initialTrayStatus && tray != null)
            tray.SetReapplyStatus(approved == null ? TrayReapplyStatus.Off : TrayReapplyStatus.Enabled);
        if (tray != null) initialTrayStatus = true;
        voltageNeedsReview = reviewCore && caps.Core.Available || reviewCache && caps.Cache.Available;
        legacyVoltageReview = legacyReview && voltageNeedsReview;
        VoltageWarning.Visibility = ShowIf(voltageNeedsReview);
        VoltageWarning.Text = interrupted != null
            ? $"Mini couldn’t confirm the request for {SignInPlan.Describe(interrupted, intel)}. Review voltage before trying again."
            : legacyVoltageReview
                ? "The older version didn’t record which Windows session applied the offset. Enter and test voltage again after the upgrade."
                : "Mini couldn’t verify the shutdown after an undervolt. Enter the affected offsets manually and test them before selecting them for sign-in.";

        // AMD has no readback. Only this instance knows what it sent since wake.
        var recent = intel ? last : new TuneRequest(
            Temperature: last?.Temperature == sentSinceWake.Temperature ? last?.Temperature : null,
            Core: last?.Core == sentSinceWake.Core ? last?.Core : null);
        var next = new Draft(caps, intel, recent, saved, reviewVoltage: reviewCore, reviewCache: reviewCache,
            offsetsCleared: offsetsCleared);
        // A manual NotSent belongs to the edited text. A repeat belongs to
        // the approved values, before any text typed while it was in flight.
        if (repeating) next.ShowResults(report, partial, previousRequest);
        // Switching Link cache alone changes the editor without editing an offset.
        if ((keepEdits || repeating) && !resumed && draft is { } old &&
            (old.Count > 0 || repeating && linkChangedDuringRepeat) &&
            old.CacheOnly == next.CacheOnly && old.CanLink == next.CanLink && !voltageNeedsReview)
        {
            next.Split = old.Split;
            if (old.Thermal.Edited) next.Thermal.Text = old.Thermal.Text;
            if (old.Voltage.Edited) next.Voltage.Text = old.Voltage.Text;
            if (old.Split && old.Cache.Edited) next.Cache.Text = old.Cache.Text;
        }
        if (!repeating) next.ShowResults(report, partial, previousRequest);
        SetDraft(next);
        Busy(false);
        if (recheckPending && !suspended) await RefreshAsync();
        else if (resumed && !suspended && beforeSleep != new TuneRequest()) ReportResume(caps, beforeSleep);
    }

    private void SetDraft(Draft next)
    {
        if (draft != null)
            foreach (var old in new[] { draft.Voltage, draft.Thermal, draft.Cache }) old.PropertyChanged -= Edited;
        draft = next;
        // The recovery panel already lists the reasons for disabled controls.
        // Keep any field-specific outcome, including partial AMD acceptance.
        if (controlsUnavailable && DriverAdvice.Visibility == Visibility.Visible)
            next.Voltage.UnavailableExplained = next.Thermal.UnavailableExplained = true;
        VoltageRow.DataContext = next.Voltage;
        CacheRow.DataContext = next.Cache;
        ThermalRow.DataContext = next.Thermal;
        ShowFields(next);
        DisplayMode();
        foreach (var field in new[] { next.Voltage, next.Thermal, next.Cache }) field.PropertyChanged += Edited;
    }

    private void DisplayMode()
    {
        if (draft == null) return;
        CachePanel.Visibility = ShowIf(draft.Split);
        VoltageRow.ModeLabel.Text = draft.CanLink ? "Link cache" : "All cores";
        VoltageRow.ModeLabel.Visibility = ShowIf(draft.CanLink ||
            cpu.Vendor == "AuthenticAMD" && draft.Voltage.Range.Available);
        VoltageRow.LinkSwitch.Visibility = ShowIf(draft.CanLink);
        VoltageRow.LinkSwitch.IsChecked = draft.CanLink && !draft.Split;
    }

    private void SwitchVoltage()
    {
        // A refresh also sets IsChecked. Mirroring the draft must never select or discard edits.
        if (draft?.CanLink != true || VoltageRow.LinkSwitch.IsChecked == !draft.Split) return;
        CancelCountdown("The voltage controls changed.");
        if (busy && !checkingRepeat || suspended) { DisplayMode(); return; }
        if (checkingRepeat) linkChangedDuringRepeat = true;
        if (!draft.Split && draft.Voltage.Edited) draft.Cache.Text = draft.Voltage.Text;
        else draft.Cache.Discard();
        draft.Split = VoltageRow.LinkSwitch.IsChecked != true;
        DisplayMode();
        UpdateActions();
    }

    private void Edited(object? sender, PropertyChangedEventArgs e)
    {
        CancelCountdown("A CPU value was edited.");
        UpdateActions();
    }
    private void Busy(bool value, string? message = null, bool keepEditor = false)
    {
        busy = value;
        // Editing cancels the timer and vetoes a pending dispatch. Keep the
        // editor focused while still serializing Apply, Reset and consent.
        EditPanel.IsEnabled = (!busy || keepEditor) && !suspended;
        ExitButton.IsEnabled = !busy;
        if (message != null) Status.Text = message;
        UpdateActions();
        FinishMaintenance();
    }

    private TuneRequest? SavedAction =>
        draft?.SavedRequest(intel && eligible.Targets.Temperature == null);

    // Never suggest a temperature-only action in the reapply hint when
    // the confirmation would also include voltage.
    private int? SavedLimitAction => SavedAction is { Core: null, Cache: null } action ? action.Temperature : null;

    private void UpdateActions()
    {
        if (draft == null) return;
        bool active = !busy && !suspended;
        var saved = SavedAction;
        bool voltage = saved?.Core != null || saved?.Cache != null;
        int? limit = saved?.Temperature;
        ApplyButton.Content = voltage ? "Apply saved" : limit.HasValue ? $"Apply {limit} °C" : "Apply";
        ApplyButton.ToolTip = saved == null ? null : SignInPlan.Describe(saved, intel);
        ApplyButton.IsEnabled = active && (saved != null || draft.Count > 0 && draft.IsValid);
        DiscardButton.IsEnabled = active && draft.Count > 0;
        DiscardButton.Visibility = ShowIf(draft.Count > 0);
        ShowReapply();
        if (!active) return;
        bool any = draft.Voltage.Range.Available || draft.Thermal.Range.Available;
        Status.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, !draft.IsValid ? "WarningBrush" :
            draft.Count == 0 && saved == null ? "SecondaryBrush" : "ForegroundBrush");
        Status.Text = !any ? "Monitoring only" : !draft.IsValid ? "Check your values" : draft.Count switch
        {
            0 when voltage && limit.HasValue => $"Voltage + {limit} °C",
            0 when voltage => saved is { Core: not null, Cache: not null }
                ? "Core + cache voltage" : SignInPlan.Describe(saved!, intel),
            0 when limit.HasValue && !intel => "Saved temperature",
            0 when limit.HasValue => limit == draft.Thermal.Range.Current
                ? "Confirm saved limit" : $"Current limit {draft.Thermal.Range.Current} °C",
            0 => "No pending changes",
            1 => "1 change",
            _ => $"{draft.Count} changes"
        };
    }

    private void Discard(object sender, RoutedEventArgs e)
    {
        draft?.Voltage.Discard();
        draft?.Cache.Discard();
        draft?.Thermal.Discard();
    }

    internal Task ApplyDraftAsync()
    {
        if (draft is { IsValid: true, Count: > 0 }) return SubmitAsync(draft.Build());
        return SavedAction is { } saved ? SubmitAsync(saved) : Task.CompletedTask;
    }
    private async void ApplyClick(object sender, RoutedEventArgs e) => await ApplyDraftAsync();

    private async void ResetClick(object sender, RoutedEventArgs e) => await ResetAsync();

    private bool confirmingReset;

    internal async Task ResetAsync()
    {
        if (Stopping || busy || confirmingReset || suspended || checkingStartup || resetToken is not { } token ||
            capabilities is not { } caps) return;
        int generation = powerGeneration;
        if (countdown != null) CancelCountdown("Reset was opened.");
        // A modal dialog pumps dispatcher events. Skip ticks while it's open
        // without reviving a schedule cancelled by a power change or exit.
        confirmingReset = true;
        try { if (!resetServices.Confirm(this)) return; }
        finally { confirmingReset = false; }
        if (Stopping || busy || suspended || generation != powerGeneration || token != resetToken) return;

        StopRepeating();
        Busy(true, "Clearing saved settings…");
        try
        {
            await WithJournal(() =>
            {
                if (maintenanceRequested) throw new OperationCanceledException();
                journal.Reset(cpu, token);
                return true;
            });
            if (closed) return;
            // Keep the latest Intel readback. A reset never probes or writes the CPU.
            session.Invalidate();
            // The cancelled sign-in task can resume after the reset. Its stale
            // approval and "skipped" notification no longer describe this session.
            countdown = null;
            resetToken = resetBlockedReason = null;
            voltageNeedsReview = legacyVoltageReview = false;
            VoltageWarning.Text = "";
            VoltageWarning.Visibility = Visibility.Collapsed;
            approval = null;
            repeatStoppedReason = null;
            pausedReapply = null;
            choosingReapply = false;
            eligible = new(new());
            sentSinceWake = beforeSleep = new();
            report = null;
            previousRequest = null;
            SetDraft(new Draft(caps, intel, offsetsCleared: true));
            tray?.SetReapplyStatus(TrayReapplyStatus.Off);
            // Commit the reset before requesting a reboot. Even if another app
            // cancels Windows shutdown, no sign-in plan should be armed again.
            Notice("Saved CPU settings cleared. If Windows doesn’t restart, restart it manually.");
            if (!maintenanceRequested && !suspended && generation == powerGeneration)
            {
                try { await resetServices.RequestRestart(); }
                catch (Exception ex)
                {
                    Notice("Saved CPU settings cleared. Restart Windows manually. " + ex.Message);
                }
            }
        }
        catch (OperationCanceledException) when (maintenanceRequested) { }
        catch (Exception ex) { Notice("Couldn’t reset CPU settings. " + ex.Message); }
        finally
        {
            Busy(false);
            if (SettingsPane.Visibility == Visibility.Visible) ShowDeviceDetails();
        }
        if (recheckPending && !suspended) await RefreshAsync();
    }

    private bool Confirm(TuneRequest request)
    {
        if (simulated) return true;
        var lines = new List<string> { cpu.Name, $"{capabilities?.Platform}   ·   No physical validation in this release", "" };
        if (request.Temperature is int temperature)
        {
            lines.Add($"Temperature target   {temperature} °C");
            if (!intel) lines.Add("This may be higher than your laptop’s own limit.");
        }
        if (request.Core is int voltage) lines.Add(intel ? $"Core   {voltage} mV" : $"All cores   {voltage} steps");
        if (request.Cache is int cache) lines.Add($"Cache   {cache} mV");
        if (voltageNeedsReview && (request.Core < 0 || request.Cache < 0)) lines.Add(VoltageWarning.Text);
        if (request.Core == 0 || request.Cache == 0) lines.Add("Zero may differ from your BIOS settings.");
        if (approval != null && !approval.CoversManual(request))
            lines.Add("This change turns off Apply at sign-in.");
        lines.Add("\nSave your work first. CPU changes can cause crashes or data loss. Exiting Mini leaves applied values in place.");
        lines.Add("\nContinue with this request?");
        return MessageBox.Show(this, string.Join("\n", lines), "Confirm CPU changes",
            MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;
    }

    private async Task<bool> SubmitAsync(TuneRequest request, SignInPlan? plan = null,
        CancellationToken token = default, bool repeating = false)
    {
        int generation = powerGeneration;
        if (plan == null) CancelCountdown("A manual request was started.");
        if (busy || Stopping || suspended || (plan == null && !Confirm(request))) return false;
        if (Stopping || generation != powerGeneration || token.IsCancellationRequested) return false;
        if (!repeating) Notice(null);
        Busy(true, repeating ? null : "Applying…", keepEditor: repeating);
        IReadOnlyList<OperationResult>? results;
        bool lostDesktop = false, cancelledBeforeDispatch = false;
        string? deferred = null;
        var driver = DriverStatus.Text;
        var route = capabilities?.Platform ?? (intel ? "Intel" : "AMD");
        var timestamp = DateTimeOffset.UtcNow;
        PlatformDiagnostics diagnostics = new("unknown", "unknown", "unknown");
        try
        {
            results = await RunExclusive(() =>
            {
                bool Allowed()
                {
                    if (token.IsCancellationRequested)
                    {
                        cancelledBeforeDispatch = true;
                        return false;
                    }
                    if (maintenanceRequested || generation != powerGeneration) return false;
                    if (plan == null || signInServices!.DesktopReady()) return true;
                    lostDesktop = true;
                    return false;
                }
                if (plan != null)
                {
                    diagnostics = SignInServices.ReadSystemInfo(signInServices!.Diagnostics);
                    var startupDriver = SignInServices.ReadSystemInfo(driverCheck);
                    driver = startupDriver.Describe();
                    var outcome = ApplyAtSignIn(plan, diagnostics, startupDriver, Allowed, repeating);
                    // A busy command is deferrable only if the protected journal
                    // still holds this approval after completion, under the lock.
                    if (repeating && outcome != null && journal.ApprovedFor(cpu) == plan &&
                        outcome.FirstOrDefault(r => r.TransientBusy && r.Status is Outcome.Failed or Outcome.NotSent) is { } step)
                        deferred = step.Message ?? step.Detail;
                    return outcome;
                }
                if (signInServices != null) diagnostics = signInServices.Diagnostics();
                journal.ManualBios = signInServices == null ? null : diagnostics.Bios;
                return session.Execute(request, Allowed);
            });
        }
        catch (Exception ex) when (repeating && ex is HardwareBusyException or SignInInfoUnavailableException)
        {
            deferred = ex.Message;
            results = null;
        }
        catch (Exception ex) { results = [new("CPU", Outcome.NotSent, ex.Message)]; }
        if (repeating && results != null && SignInPlan.NothingSent(results))
        {
            if (lostDesktop) deferred = DesktopUnavailable;
            // Only discard the cancelled check if the dispatch guard vetoed it.
            // An edit after a write must never hide the actual result.
            if (cancelledBeforeDispatch) results = null;
        }
        if (results == null || deferred != null)
        {
            // Exact matches, deferred checks and cancelled repeats leave the
            // previous report, field badges and approval intact.
            Busy(false);
            if (recheckPending && !suspended) await RefreshAsync();
            if (Stopping || generation != powerGeneration || token.IsCancellationRequested) return false;
            SetRepeatProgress(deferred);
            return true;
        }
        previousRequest = null;
        report = new(timestamp, cpu, route, diagnostics, driver, request, results) { AtSignIn = plan != null };
        string? warning = null;
        // Avoid filling the bounded diagnostic log with identical successful
        // repeats. Every actual dispatch still uses the protected write journal.
        if (!simulated && (!repeating || !plan!.MatchesResults(request, results)))
        {
            try
            {
                await Task.Run(() => report.Save(Path.Combine(PrivateStore.DirectoryPath, "results.json")));
            }
            catch (Exception) { warning = "Could not save this report. Open Settings → Device → Show details."; }
        }
        if (closed) return false;
        if (plan != null && !Stopping && (!token.IsCancellationRequested || !SignInPlan.NothingSent(results)))
            ReportSignIn(plan, results, repeating);
        if (!SignInPlan.NothingSent(results)) choosingReapply = false;
        if (generation == powerGeneration)
        {
            bool Sent(VoltageDomain? domain) => results.Any(r => r.Domain == domain &&
                r.Status is Outcome.Accepted or Outcome.Verified);
            sentSinceWake = new(
                Sent(null) ? request.Temperature : sentSinceWake.Temperature,
                Sent(VoltageDomain.Core) ? request.Core : sentSinceWake.Core,
                Sent(VoltageDomain.Cache) ? request.Cache : sentSinceWake.Cache);
        }
        // Errors outside a field (such as saving the journal) must remain
        // visible even when there is no corresponding slider.
        var general = results.FirstOrDefault(r => FieldResult.IsGeneral(r) && r.Label == "Recovery");
        if (general != null && plan == null) Notice(general.Detail);
        if (warning != null) Notice(string.Join(" ", new[] { StartupNotice.Text, warning }
            .Where(s => !string.IsNullOrEmpty(s))));
        Busy(false);
        await RefreshAsync(keepEdits: plan == null && SignInPlan.NothingSent(results), repeating: repeating);
        if (plan == null && !closed && !suspended && generation == powerGeneration)
            tray?.SetReapplyStatus(approval == null ? TrayReapplyStatus.Off : TrayReapplyStatus.Enabled);
        return plan != null && !Stopping && !suspended && generation == powerGeneration &&
            !token.IsCancellationRequested && approval == plan && plan.MatchesResults(request, results);
    }


    private void SetOverlayEnabled(object sender, RoutedEventArgs e) =>
        overlay.SetEnabled(OverlayMaster.IsChecked == true);

    private void DisplayOverlay()
    {
        OverlayMaster.IsChecked = EditorHost.IsEnabled = overlay.Options.Enabled;
        tray?.SetOverlayEnabled(overlay.Options.Enabled);
        LiveTemperature.ToolTip = overlay.TemperatureLabel;
        Temperature.Text = overlay.TemperatureText;
        System.Windows.Automation.AutomationProperties.SetName(Temperature,
            $"Current CPU temperature, {LiveTemperature.ToolTip}, {Temperature.Text}");
        bool shown = overlay.IsVisible;
        OverlayButton.SetResourceReference(ForegroundProperty, overlay.Error != null ? "WarningBrush" :
            shown || EditorHost.Visibility == Visibility.Visible ? "AccentBrush" : "SecondaryBrush");
        string state = shown ? "On" : "Off";
        OverlayButton.ToolTip = "Game overlay  ·  " + (overlay.Error ?? state);
        System.Windows.Automation.AutomationProperties.SetItemStatus(OverlayButton, overlay.Error ?? state);
    }

    private void Homepage(object sender, RoutedEventArgs e)
    {
        if (simulated) return;
        if (PawnStatus.OpenHomepage() is string fallback) MessageBox.Show(this, fallback, "PawnIO");
    }

    private async void Recheck(object sender, RoutedEventArgs e)
    {
        if (busy || Stopping) return;
        CancelCountdown("You chose Check again.");
        if (DiscardButton.IsEnabled && !simulated && MessageBox.Show(this, "Discard your pending edits and check again?",
            "Check CPU controls", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        await RefreshAsync();
        overlay.RecheckSensors();
    }

    private static Visibility ShowIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private void OpenEditor(object sender, RoutedEventArgs e) => Navigate(EditorHost.Visibility == Visibility.Visible ? null : "Game overlay");
    private void SettingsClick(object sender, RoutedEventArgs e) => Navigate(Detail.Visibility == Visibility.Visible &&
        SettingsPane.Visibility == Visibility.Visible ? null : "Settings");
    private void Back(object sender, RoutedEventArgs e) => Navigate(null);
    internal void Navigate(string? page)
    {
        if (page == null) ShowReapply();
        if (page == "Game overlay") EditorHost.Content ??= overlay.CreateEditor();
        DetailTitle.Text = page;
        Home.Visibility = ShowIf(page == null);
        Footer.Visibility = ShowIf(page == null && !controlsUnavailable);
        ExitButton.Visibility = SettingsPane.Visibility = ShowIf(page == "Settings");
        OverlayMaster.Visibility = EditorHost.Visibility = ShowIf(page == "Game overlay");
        Detail.Visibility = ShowIf(page != null);
        Gear.SetResourceReference(ForegroundProperty, page == "Settings" ? "AccentBrush" : "SecondaryBrush");
        DisplayOverlay();
        DetailScroll.ScrollToHome();
        if (page == "Settings")
        {
            if (!simulated && pendingReapplyChange == null) _ = UpdateStartupAsync();
            _ = LoadDeviceDetailsAsync();
        }
    }

    private void KeyInput(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Detail.IsVisible && !e.Handled)
        {
            Navigate(null);
            e.Handled = true;
        }
    }

    private void SetStartup(object sender, RoutedEventArgs e)
    {
        if (signInServices == null || !SignIn.IsEnabled) return;
        bool enabled = SignIn.IsChecked == true;
        SaveWhenReady(() =>
        {
            CancelCountdown("The Windows startup setting changed.");
            _ = UpdateStartupAsync(enabled);
        }, changingStartup: true);
    }

    private async Task<string?> UpdateStartupAsync(bool? requested = null)
    {
        if (checkingStartup || Stopping || signInServices == null) return "Windows startup is unavailable.";
        string? failure = null;
        checkingStartup = true;
        schedulerAvailable = false;
        ShowReapply();
        SignIn.IsEnabled = false;
        StartupError.Text = "";
        try
        {
            if (requested is bool enabled)
            {
                try
                {
                    if (!enabled) await DisableReapplyAsync();
                    if (simulated) signInServices.SetTaskEnabled(enabled);
                    else await Task.Run(() => signInServices.SetTaskEnabled(enabled));
                }
                catch (Exception ex) { failure = ex.Message; }
            }
            if (closed) return failure;
            bool actual = simulated ? signInServices.TaskEnabled() :
                await Task.Run(signInServices.TaskEnabled).WaitAsync(TimeSpan.FromSeconds(5));
            SignIn.IsChecked = actual;
            schedulerAvailable = true;
            if (requested.HasValue && requested.Value != actual)
                failure ??= "Windows did not save the sign-in setting. Try again.";
        }
        catch (TimeoutException)
        {
            failure = "Task Scheduler did not respond. Reopen Settings to check again.";
        }
        catch (Exception ex)
        {
            failure = "Could not check the sign-in task. " + ex.Message;
        }
        finally
        {
            if (!schedulerAvailable) SignIn.IsChecked = false;
            StartupError.Text = failure ?? "";
            checkingStartup = false;
            ShowReapply();
            FinishMaintenance();
        }
        return failure;
    }

    private void ChangeSettings(object sender, RoutedEventArgs e)
    {
        if (!ready || Stopping) return;
        prefs.StartInTray = StartTray.IsChecked == true;
        prefs.CloseMode = CloseChoice.SelectedIndex == 1 ? "Exit" : "Tray";
        prefs.Theme = ThemeChoice.SelectedIndex switch { 1 => "Dark", 2 => "Light", _ => "System" };
        if (ColorChoice.SelectedItem is Theme.Vibe vibe) prefs.ColorVibe = vibe.Name;
        Theme.Apply(prefs.Theme, prefs.ColorVibe);
        Save();
    }

    private void Save()
    {
        try { savePreferences?.Invoke(); }
        catch (Exception ex) when (!simulated) { MessageBox.Show(this, ex.Message, "Could not save preferences"); }
    }

    internal void Open()
    {
        if (Stopping) return;
        ShowAndFit();
        if (ShowActivated) Activate();
    }

    private void ShowAndFit()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        // On first launch IsVisibleChanged can precede native position restoration.
        FitWindowToScreen();
    }

    private void HandleClose(object? sender, CancelEventArgs e)
    {
        // Hiding in the tray keeps sign-in work alive. Closed handles actual exits.
        if (busy) { e.Cancel = true; return; }
        // A keyboard move can reposition the window outside the native drag loop.
        SaveWindowPlacement();
        if (!exiting && !maintenanceRequested && TrayAvailable && prefs.CloseMode == "Tray")
        {
            e.Cancel = true;
            Hide();
        }
    }
    internal void Exit() { if (busy) return; exiting = true; Close(); }
    private void ExitClick(object sender, RoutedEventArgs e) => Exit();
    private void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized
        ? WindowState.Normal : WindowState.Maximized;
    private void Dismiss(object sender, RoutedEventArgs e) => Close();
}
