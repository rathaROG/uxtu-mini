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
    private volatile bool maintenanceRequested, exitRequested;
    private bool Stopping => closed || maintenanceRequested || exitRequested;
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
        session = new(device, cpu, journal, Conflict);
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
        if ((maintenanceRequested || exitRequested) && !closed && !busy && !checkingStartup && !exiting &&
            pendingReapplyChange == null)
        {
            exiting = true;
            Close();
        }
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
        if (mailboxDetails.Length > 0) text += "\n\n" + mailboxDetails;
        if (report != null) text += "\n\n" + report.FormatRequestDetails();
        else if (previousRequest != null) text += "\n\n" + previousRequest.FormatRequestDetails();
        if (DeviceInfo.Text != text)
        {
            DeviceInfo.Text = text;
            CopyFeedback.Text = "";
        }
        ShowDeviceSummary();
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
        if (repeatDelay != null) SetRepeatProgress(DesktopUnavailable);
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
        keepEdits |= resumed;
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
        string? resetBlock = null;
        string? approvalProblem = null;
        TuneRequest? paused = null;
        SignInPlan? approved = null;
        string? resetCandidate = null;
        bool partial = false, offsetsCleared = false;
        Func<int?>? packageTemperature = null;
        bool readHistory = false;
        string? ReadHistory()
        {
            string? reason = resetBlock = journal.BlockReason();
            readHistory = true;
            // A restart guard blocks writes, never the user's ability to pause a selection.
            approved = journal.ApprovedFor(cpu);
            paused = journal.PausedFor(cpu);
            if (reason == null)
            {
                saved = journal.SavedFor(cpu);
                // A manual launch can precede the scheduled sign-in instance.
                // Validate existing consent without authorizing any saved inputs.
                approvalProblem = approved?.ApprovalProblem(journal, cpu);
                if (approvalProblem != null) approved = null;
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
                if (reason == null && !repeating) reason = Conflict();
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
                catch (Exception error) when (SessionJournal.Busy(error))
                {
                    // Keep the displayed selection while the file is locked.
                    // Every actual dispatch still reads and validates it anew.
                    approved = approval;
                    paused = pausedReapply;
                    SetRepeatProgress(error.Message);
                }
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
        if (SettingsPane.Visibility == Visibility.Visible)
        {
            if (repeating) ShowDeviceDetails();
            else _ = LoadDeviceDetailsAsync();
        }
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

        // AMD has no readback. Only this instance knows what it sent since wake.
        var recent = intel ? last : new TuneRequest(
            Temperature: last?.Temperature == sentSinceWake.Temperature ? last?.Temperature : null,
            Core: last?.Core == sentSinceWake.Core ? last?.Core : null);
        var next = new Draft(caps, intel, recent, saved, offsetsCleared: offsetsCleared);
        // A manual NotSent belongs to the edited text. Sign-in and repeat
        // results belong to the saved targets, before restoring unsent edits.
        bool automatic = repeating || report?.AtSignIn == true;
        if (automatic) next.ShowResults(report, partial, previousRequest);
        if ((keepEdits || repeating) && draft != null) next.KeepEdits(draft);
        if (!automatic) next.ShowResults(report, partial, previousRequest);
        SetDraft(next);
        Busy(false);
        if (recheckPending && !suspended) await RefreshAsync();
        else if (resumed && repeatDelay == null && !suspended && beforeSleep != new TuneRequest()) ReportResume(caps, beforeSleep);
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
        if (busy && !checkingRepeat || suspended) { DisplayMode(); return; }
        if (!draft.Split && draft.Voltage.Edited) draft.Cache.Text = draft.Voltage.Text;
        else draft.Cache.Discard();
        draft.Split = VoltageRow.LinkSwitch.IsChecked != true;
        DisplayMode();
        UpdateActions();
    }

    private void Edited(object? sender, PropertyChangedEventArgs e)
    {
        UpdateActions();
    }
    private void Busy(bool value, string? message = null, bool keepEditor = false)
    {
        busy = value;
        // Keep focus while an automatic check runs against the saved targets.
        EditPanel.IsEnabled = (!busy || keepEditor) && !suspended;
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
        draft?.ForgetUnavailableEdits();
    }

    internal Task ApplyDraftAsync()
    {
        if (draft is { IsValid: true, Count: > 0 }) return SubmitAsync(draft.Build());
        return SavedAction is { } saved ? SubmitAsync(saved) : Task.CompletedTask;
    }
    private async void ApplyClick(object sender, RoutedEventArgs e) => await ApplyDraftAsync();

    private async void ResetClick(object sender, RoutedEventArgs e) => await ResetAsync();

    private bool confirmingReset, confirmingApply;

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
        if (request.Core == 0 || request.Cache == 0) lines.Add("Zero may differ from your BIOS settings.");
        if ((approval?.Targets ?? pausedReapply) is { } selected)
        {
            var updated = new TuneRequest(selected.Temperature != null ? request.Temperature : null,
                selected.Core != null ? request.Core : null, selected.Cache != null ? request.Cache : null);
            if (updated != new TuneRequest() && !SignInPlan.Matches(selected, updated))
                lines.Add($"Successful changes also update your {(approval == null ? "paused " : "")}sign-in selection: " +
                    SignInPlan.Describe(updated, intel));
        }
        lines.Add("\nSave your work first. CPU changes can cause crashes or data loss. Exiting Mini leaves applied values in place.");
        lines.Add("\nContinue with this request?");
        return MessageBox.Show(this, string.Join("\n", lines), "Confirm CPU changes",
            MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;
    }

    private async Task<bool> SubmitAsync(TuneRequest request, SignInPlan? plan = null,
        CancellationToken token = default, bool repeating = false)
    {
        int generation = powerGeneration;
        if (busy || Stopping || suspended) return false;
        bool reschedule = plan == null && appliedAtSignIn != null && appliedAtSignIn == approval;
        if (plan == null)
        {
            if (countdown != null) CancelCountdown("A manual request was started.");
            confirmingApply = true;
            try { if (!Confirm(request)) return false; }
            finally { confirmingApply = false; }
        }
        if (Stopping || generation != powerGeneration || token.IsCancellationRequested) return false;
        if (!repeating) Notice(null);
        Busy(true, repeating ? null : "Applying…", keepEditor: repeating);
        IReadOnlyList<OperationResult>? results;
        bool lostDesktop = false;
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
                    if (token.IsCancellationRequested || Stopping || generation != powerGeneration) return false;
                    if (plan == null || signInServices!.DesktopReady()) return true;
                    lostDesktop = true;
                    return false;
                }
                if (plan != null)
                {
                    signInServices!.BeforeAutomaticCheck?.Invoke();
                    if (journal.BlockReason() is string block) throw new InvalidOperationException(block);
                    if (journal.ApprovedFor(cpu) == null)
                        throw new InvalidOperationException(SignInPlan.DisabledMessage + " Sign-in settings changed.");
                    if (plan.ApprovalProblem(journal, cpu) is string problem) throw new InvalidOperationException(problem);
                    if (!Allowed()) return null;
                    var state = driverCheck();
                    driver = state.Describe();
                    if (state != DriverState.Ready)
                        return [new OperationResult("CPU", Outcome.NotSent, driver) { TransientBusy = true }];
                    if (repeating && intel)
                    {
                        request = ChangedIntelTargets(request);
                        if (request == new TuneRequest()) return null;
                    }
                    return journal.DispatchApproved(cpu, plan, () => session.ExecuteControls(request, Allowed), repeating);
                }
                if (signInServices != null)
                {
                    // Report metadata must never decide whether a CPU request is allowed.
                    try { diagnostics = signInServices.Diagnostics(); }
                    catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex.Message); }
                }
                return session.ExecuteControls(request, Allowed);
            });
        }
        catch (Exception ex) when (plan != null && SessionJournal.Busy(ex))
        {
            results = [new("CPU", Outcome.NotSent, ex.Message) { TransientBusy = true }];
        }
        catch (Exception ex) { results = [new("CPU", Outcome.NotSent, ex.Message)]; }

        string? deferred = null;
        if (plan != null && results?.Any(r => r.Status == Outcome.Unknown) != true)
        {
            bool interrupted = lostDesktop || generation != powerGeneration;
            if (interrupted && !token.IsCancellationRequested && !Stopping &&
                (results == null || SignInPlan.NothingSent(results)))
                results = [new("CPU", Outcome.NotSent, DesktopUnavailable) { TransientBusy = true }];
            if (token.IsCancellationRequested && results != null && SignInPlan.NothingSent(results))
                results = null;
            if (results != null && plan.ReapplySeconds > 0 && OnlyWaiting(results))
                deferred = results.First(r => r.TransientBusy).Detail;
            // Keep previous results for a delayed repeat. At sign-in an
            // independent control may just have succeeded for the first time.
            if (results == null || deferred != null &&
                (repeating || !results.Any(r => r.Status is Outcome.Verified or Outcome.Accepted)))
            {
                Busy(false);
                if (recheckPending && !suspended) await RefreshAsync();
                if (Stopping || token.IsCancellationRequested) return false;
                if (repeating) SetRepeatProgress(deferred);
                else repeatWaitingReason = deferred;
                return true;
            }
        }
        if (results == null) { Busy(false); return false; }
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
        if (deferred != null) repeatWaitingReason = deferred;
        else if (plan != null && !Stopping && (!token.IsCancellationRequested || !SignInPlan.NothingSent(results)))
            ReportSignIn(plan, request, results, repeating);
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
        await RefreshAsync(keepEdits: plan != null || SignInPlan.NothingSent(results), repeating: repeating);
        if (Stopping) return false;
        if (plan == null)
        {
            if (reschedule && (resetBlockedReason != null || results.Any(r => r.Status == Outcome.Unknown)))
                FailRepeat(resetBlockedReason ?? "Restart Windows before trying again.");
            else if (reschedule && approval != null)
            {
                ResumeCorrectedControls(approval.Targets, results);
                StartRepeating(approval);
            }
            else tray?.SetReapplyStatus(approval == null ? TrayReapplyStatus.Off : TrayReapplyStatus.Enabled);
            return false;
        }
        return !token.IsCancellationRequested && approval == plan && RepeatTargets(plan) != new TuneRequest() &&
            (plan.ReapplySeconds > 0 || plan.MatchesResults(request, results));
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
        await RefreshAsync(keepEdits: true);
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
            if (countdown != null) CancelCountdown("The Windows startup setting changed.");
            _ = UpdateStartupAsync(enabled);
        }, changingStartup: true);
    }

    private async Task<string?> UpdateStartupAsync(bool? requested = null)
    {
        if (checkingStartup || closed || maintenanceRequested || signInServices == null) return "Windows startup is unavailable.";
        string? failure = null;
        var interrupted = requested == false && repeatDelay?.IsCancellationRequested == true ? appliedAtSignIn : null;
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
            if (requested == false && !actual && failure == null)
                await DisableReapplyAsync();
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
            if (failure != null && interrupted != null && approval == interrupted) StartRepeating(interrupted);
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
        SaveWindowPlacement();
        if (exiting) return;
        if (!Stopping && TrayAvailable && prefs.CloseMode == "Tray")
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (!busy && !checkingStartup) return;
        e.Cancel = true;
        // Don't call Close recursively from Closing.
        RequestExit();
    }

    private void RequestExit()
    {
        exitRequested = true;
        CancelCountdown("Mini exited.");
    }

    internal void Exit()
    {
        if (closed || exiting) return;
        RequestExit();
        FinishMaintenance();
    }
    private void ExitClick(object sender, RoutedEventArgs e) => Exit();
    private void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized
        ? WindowState.Normal : WindowState.Maximized;
    private void Dismiss(object sender, RoutedEventArgs e) => Close();
}
