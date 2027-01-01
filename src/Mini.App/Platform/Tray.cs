// Adapted 2026-12-30 from UXTU 555d9de, Services/TrayIcon.cs.
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;

namespace UxtuMini.Platform;

internal enum TrayReapplyStatus { Off, Enabled, Waiting, Applied, Accepted, UserSkipped, Skipped, Failed, Disabled, Check,
    RepeatRunning, RepeatWaiting, RepeatIdle, RepeatStopped }

// Keep the tooltip through Explorer restarts. A warning is transient and
// remains pending only until the shell accepts it or the user opens Mini.
internal sealed class TrayFeedback
{
    private enum WarningLevel { None, Normal, Urgent }
    internal string Tip { get; private set; } = "UXTU Mini";
    internal int Generation { get; private set; }
    private string? pending;
    private WarningLevel queued, published;

    internal bool Update(TrayReapplyStatus status, string? reason, bool hidden, bool notify = true)
    {
        var (label, warn) = status switch
        {
            TrayReapplyStatus.Off => ("Apply at sign-in is off", false),
            TrayReapplyStatus.Enabled => ("Apply at sign-in is on", false),
            TrayReapplyStatus.Waiting => ("Waiting for Windows desktop", false),
            TrayReapplyStatus.Applied => ("Applied at sign-in", false),
            TrayReapplyStatus.Accepted => ("Sent at sign-in · unverified", false),
            TrayReapplyStatus.UserSkipped => ("You skipped this sign-in request", false),
            TrayReapplyStatus.Skipped => ("Sign-in request skipped", true),
            TrayReapplyStatus.Failed => ("Sign-in request failed", true),
            TrayReapplyStatus.Disabled => ("Mini turned off Apply at sign-in", true),
            TrayReapplyStatus.Check => ("Check settings after resume", true),
            TrayReapplyStatus.RepeatRunning => ("Periodic reapply running", false),
            TrayReapplyStatus.RepeatWaiting => ("Waiting for the next reapply check", false),
            TrayReapplyStatus.RepeatIdle => ("Periodic reapply stopped for this sign-in", false),
            TrayReapplyStatus.RepeatStopped => ("Periodic reapply stopped", true),
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };
        string tip = "UXTU Mini · " + label;
        // A lost approval or required restart gets one balloon even if a
        // desktop popup appeared or Explorer already accepted a lesser warning.
        var level = WarningLevel.None;
        if (hidden && warn)
        {
            if (status is TrayReapplyStatus.Disabled or TrayReapplyStatus.Failed ||
                reason?.StartsWith(SignInPlan.DisabledMessage, StringComparison.Ordinal) == true ||
                reason?.Contains("Restart Windows", StringComparison.OrdinalIgnoreCase) == true)
                level = WarningLevel.Urgent;
            else if (queued == WarningLevel.Urgent) return false;
            else if (notify) level = WarningLevel.Normal;
        }
        if (level <= published) level = WarningLevel.None;
        string? warning = level == WarningLevel.None ? null : WarningText(reason);
        if (tip == Tip && warning == pending && queued == level) return false;
        // A normal balloon may already be in flight. Its completion cannot
        // acknowledge the urgent warning that replaced it.
        if (level == WarningLevel.Urgent && queued != level) Generation++;
        (Tip, pending, queued) = (tip, warning, level);
        return true;
    }

    internal string? Warning(bool hidden)
    {
        if (!hidden) ClearPending();
        return pending;
    }

    internal void Opened()
    {
        Generation++;
        published = WarningLevel.None;
        ClearPending();
    }

    internal void Published(int generation)
    {
        // A slow shell request from before the user opened Mini must not
        // consume the next warning when the window is hidden again.
        if (generation != Generation || pending == null) return;
        published = queued;
        ClearPending();
    }

    private void ClearPending()
    {
        queued = WarningLevel.None;
        pending = null;
    }

    private static string WarningText(string? reason)
    {
        var text = reason?.Replace('\0', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (string.IsNullOrEmpty(text)) return "Open UXTU Mini for details.";
        // NOTIFYICONDATAW.szInfo includes its terminator in the 256-character limit.
        if (text.Length <= 255) return text;
        int end = char.IsHighSurrogate(text[253]) ? 253 : 254;
        return text[..end] + "…";
    }
}

internal sealed class Tray : IDisposable
{
    private const uint Add = 0, Modify = 1, Delete = 2;
    private const int Callback = 0x8000 + 0x2D, LeftButtonUp = 0x202, RightButtonUp = 0x205;
    private const int BalloonClick = 0x405; // NIN_BALLOONUSERCLICK
    private readonly Window owner;
    private readonly TrayFeedback feedback = new();
    private readonly HwndSource source;
    private readonly uint taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private readonly DispatcherTimer timer;
    private readonly ContextMenu menu;
    private readonly MenuItem toggleOverlayItem;
    private readonly Action open;
    private readonly Func<bool>? simulatedRegistration;
    private Task<bool>? registration;
    private readonly nint ownedIcon;
    private NotifyIconData data;
    private bool disposed, statusChanged;

    internal bool IsRegistered { get; private set; }
    internal event Action? RegistrationChanged;

    internal Tray(Window owner, Action open, Action toggleOverlay, Action exit, Func<bool>? simulatedRegistration = null)
    {
        this.owner = owner;
        this.open = open;
        this.simulatedRegistration = simulatedRegistration;
        source = HwndSource.FromHwnd(new WindowInteropHelper(owner).EnsureHandle());
        menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        AddCommand("_Open UXTU Mini", open);
        toggleOverlayItem = AddCommand("_Toggle overlay", toggleOverlay);
        menu.Items.Add(new Separator());
        AddCommand("E_xit", exit);

        if (simulatedRegistration == null && Environment.ProcessPath is string exe)
            ExtractIconExW(exe, 0, 0, out ownedIcon, 1);
        data = new NotifyIconData
        {
            Size = Marshal.SizeOf<NotifyIconData>(),
            Window = source.Handle,
            Id = 1,
            Flags = 1 | 2 | 4, // NIF_MESSAGE | NIF_ICON | NIF_TIP
            Message = Callback,
            Icon = ownedIcon != 0 || simulatedRegistration != null ? ownedIcon : LoadIconW(0, 32512),
            Tip = feedback.Tip,
            Info = "",
            InfoTitle = ""
        };

        source.AddHook(Receive);
        owner.IsVisibleChanged += OwnerVisibilityChanged;
        timer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += CheckRegistration;
        Refresh();
        timer.Start();
    }

    internal void SetOverlayEnabled(bool enabled) => toggleOverlayItem.IsEnabled = enabled;

    private MenuItem AddCommand(string title, Action run)
    {
        var item = new MenuItem { Header = title };
        item.Click += (_, _) => run();
        menu.Items.Add(item);
        return item;
    }

    private void CheckRegistration(object? sender, EventArgs e) => Refresh();

    private void OwnerVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (owner.IsVisible) feedback.Opened();
    }

    internal void SetReapplyStatus(TrayReapplyStatus status, string? reason = null, bool notify = true)
    {
        if (disposed || !feedback.Update(status, reason, !owner.IsVisible, notify)) return;
        if (simulatedRegistration != null) return;
        statusChanged = true;
        Refresh();
    }

    private async void Refresh()
    {
        if (disposed || source.IsDisposed || registration != null) return;
        // Explorer can still be starting. Keep the WPF message pump available
        // for explicit opens and never run two shell requests concurrently.
        statusChanged = false;
        var icon = data;
        icon.Tip = feedback.Tip;
        int generation = feedback.Generation;
        string? warning = feedback.Warning(!owner.IsVisible);
        if (warning != null)
        {
            icon.Flags |= 0x10; // NIF_INFO
            icon.InfoTitle = icon.Tip;
            icon.Info = warning;
            icon.InfoFlags = 0x02 | 0x80; // NIIF_WARNING | NIIF_RESPECT_QUIET_TIME
        }
        bool registered;
        try
        {
            registration = Task.Run(() => simulatedRegistration?.Invoke() ?? Register(icon));
            registered = await registration;
        }
        catch (Exception) { registered = false; }
        finally { registration = null; }
        if (disposed || source.IsDisposed) return;
        if (registered && warning != null) feedback.Published(generation);
        // An elevated window can miss Explorer's restart broadcast. Check periodically as well.
        timer.Interval = TimeSpan.FromSeconds(registered ? 30 : 2);
        if (registered != IsRegistered)
        {
            IsRegistered = registered;
            RegistrationChanged?.Invoke();
        }
        // A sign-in result may have arrived while Explorer was registering the icon.
        if (registered && statusChanged) Refresh();
    }

    private static bool Register(NotifyIconData icon) =>
        Shell_NotifyIconW(Modify, ref icon) || Shell_NotifyIconW(Add, ref icon);

    private nint Receive(nint hwnd, int message, nint id, nint detail, ref bool handled)
    {
        if (disposed) return 0;
        if (taskbarCreated != 0 && message == taskbarCreated)
            source.Dispatcher.InvokeAsync(Refresh, DispatcherPriority.Background);
        if (message != Callback || id != data.Id) return 0;

        handled = true;
        if (detail == LeftButtonUp || detail == BalloonClick) open();
        if (detail == RightButtonUp)
        {
            menu.IsOpen = true;
            if (PresentationSource.FromVisual(menu) is HwndSource popup)
                SetForegroundWindow(popup.Handle);
        }
        return 0;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        timer.Tick -= CheckRegistration;
        owner.IsVisibleChanged -= OwnerVisibilityChanged;
        menu.IsOpen = false;
        if (!source.IsDisposed) source.RemoveHook(Receive);
        IsRegistered = false;
        if (simulatedRegistration != null) return;
        if (registration is { IsCompleted: false } pending)
            _ = pending.ContinueWith(_ => RemoveIcon(), TaskScheduler.Default);
        else RemoveIcon();
    }

    private void RemoveIcon()
    {
        Shell_NotifyIconW(Delete, ref data);
        if (ownedIcon != 0) DestroyIcon(ownedIcon);
    }

    // Full NOTIFYICONDATAW layout. Keep the legacy callback payload (no NIM_SETVERSION).
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public nint Window;
        public int Id, Flags, Message;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid GuidItem;
        public nint BalloonIcon;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern bool Shell_NotifyIconW(uint action, ref NotifyIconData data);

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string file, int index, nint large, out nint small, uint count);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string message);

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint LoadIconW(nint instance, nint resource);
}
