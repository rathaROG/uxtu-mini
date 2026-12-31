using System;
using System.Diagnostics;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using UxtuMini.Platform;

namespace UxtuMini;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? activate;
    private RegisteredWaitHandle? listener;
    private EventWaitHandle? maintenance;
    private RegisteredWaitHandle? maintenanceListener;

    internal static bool SupportsWindows(Version version) => version >= new Version(10, 0, 17763);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!SupportsWindows(Environment.OSVersion.Version))
        {
            MessageBox.Show("UXTU Mini requires Windows 10 build 17763 or later, or Windows 11.", "UXTU Mini");
            Shutdown(1);
            return;
        }
        bool startup = e.Args.SequenceEqual(new[] { "--startup" });
        string name = @"Local\UXTUMini." + PrivateStore.UserSid;
        activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Show");
        instance = new Mutex(true, name, out bool first);
        if (!first)
        {
            // A repeated logon trigger must not pop up an already hidden instance.
            if (!startup) activate.Set();
            instance.Dispose();
            instance = null;
            Shutdown();
            return;
        }

        try
        {
            var prefs = Preferences.Load();
            Theme.Apply(prefs.Theme, prefs.ColorVibe);
            var main = new MainWindow(prefs, startup);
            MainWindow = main;
            listener = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) =>
                Dispatcher.BeginInvoke(new Action(main.Open)), null, Timeout.Infinite, false);
            ListenForMaintenance(main);
            main.Start();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "UXTU Mini could not start", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    // The elevated installer can run as SYSTEM outside the desktop session.
    // Only the real first instance publishes an event, never a simulated window.
    private void ListenForMaintenance(MainWindow main)
    {
        try
        {
            var access = new EventWaitHandleSecurity();
            access.SetAccessRuleProtection(true, false);
            foreach (var sid in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
                access.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(sid, null),
                    EventWaitHandleRights.FullControl, AccessControlType.Allow));
            maintenance = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset,
                $@"Global\UXTUMini.Maintenance.{Environment.ProcessId}", out bool created, access);
            if (!created)
            {
                // A predictable PID is not proof of ownership. Never listen to
                // an existing event, whose ACL or initial state we don't control.
                maintenance.Dispose();
                maintenance = null;
                return;
            }
            maintenanceListener = ThreadPool.RegisterWaitForSingleObject(maintenance,
                (_, _) => main.CloseForMaintenance(), null, Timeout.Infinite, executeOnlyOnce: true);
        }
        catch (Exception ex)
        {
            // A name collision or unavailable global namespace must not stop Mini.
            maintenance?.Dispose();
            maintenance = null;
            Trace.TraceWarning("Installer exit notification unavailable: {0}", ex.Message);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        maintenanceListener?.Unregister(null);
        maintenance?.Dispose();
        listener?.Unregister(null);
        activate?.Dispose();
        instance?.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(e);
    }
}

internal static class Theme
{
    internal sealed record Palette(string Page, string Card, string Input, string Hover, string Accent, string OnAccent);
    internal sealed record Vibe(string Name, string Swatch, string Overlay, Palette Dark, Palette Light)
    {
        public override string ToString() => Name;
    }

    internal static readonly Vibe[] Vibes =
    [
        new("Mint Aura", "#27B59B", "#80F2D5",
            Dark:  new("#171C23", "#20262E", "#151A20", "#35424F", "#79E3CC", "#0D2826"),
            Light: new("#F6F8FA", "#FFFFFF", "#F9FAFC", "#EBF0F5", "#006C5D", "#FFFFFF")),
        new("Ice Cool", "#409EE6", "#92D7FF",
            Dark:  new("#141C26", "#1D2835", "#111923", "#2B435A", "#86CDFF", "#08263C"),
            Light: new("#F2F7FC", "#FFFFFF", "#F7FAFF", "#E3EFFB", "#0963A6", "#FFFFFF")),
        new("Frost Nova", "#AE7AE2", "#DBBCFF",
            Dark:  new("#1C1924", "#272331", "#17141F", "#40354F", "#D1AEFF", "#2C1743"),
            Light: new("#F8F5FC", "#FFFFFF", "#FBF9FE", "#EFE8F9", "#7343AA", "#FFFFFF"))
    ];

    internal static Vibe FindVibe(string? name) => Vibes.FirstOrDefault(v => v.Name == name) ?? Vibes[0];

    public static void Apply(string mode, string? vibeName = null)
    {
        bool high = SystemParameters.HighContrast;
        bool light = mode == "Light" || (mode == "System" &&
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 0) is 1);
        var vibe = FindVibe(vibeName);
        var palette = light ? vibe.Light : vibe.Dark;
        void Set(string key, string color, Color contrast)
        {
            var brush = new SolidColorBrush(high ? contrast : (Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            Application.Current.Resources[key+"Brush"] = brush;
        }
        Set("Page", palette.Page, SystemColors.WindowColor);
        Set("Card", palette.Card, SystemColors.WindowColor);
        Set("Input", palette.Input, SystemColors.WindowColor);
        Set("Foreground", light ? "#121C28" : "#F3F6FA", SystemColors.WindowTextColor);
        Set("Secondary", light ? "#475469" : "#B9C5D0", SystemColors.WindowTextColor);
        Set("Track", light ? "#BAC5CF" : "#4A5662", SystemColors.WindowTextColor);
        Set("Border", light ? "#D7DEE5" : "#35404A", SystemColors.WindowTextColor);
        Set("Accent", palette.Accent, SystemColors.HighlightColor);
        Set("OnAccent", palette.OnAccent, SystemColors.HighlightTextColor);
        Set("Hover", palette.Hover, SystemColors.ControlColor);
        Set("OverlayAccent", vibe.Overlay, SystemColors.HotTrackColor);
        Set("Warning", light ? "#8A4908" : "#F4C884", SystemColors.WindowTextColor);
        Set("Danger", light ? "#AC292B" : "#FFAAA6", SystemColors.WindowTextColor);
    }
}
