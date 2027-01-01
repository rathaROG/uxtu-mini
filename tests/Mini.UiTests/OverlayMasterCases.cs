using System.Text.Json;
using System.Windows;
using UxtuMini.Overlay;
using UxtuMini.Platform;

internal static class OverlayMasterCases
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            checks++;
        }

        // Use the preferences JSON shape in memory. Never load or save the user's file.
        static OverlayOptions Read(string json) => JsonSerializer.Deserialize<Preferences>(json)!.Overlay.Normalize();
        static OverlayOptions Reload(OverlayOptions options) =>
            Read(JsonSerializer.Serialize(new Preferences { Overlay = options }));

        Check(Read("{}") is { Enabled: false, GlobalShortcuts: true, ShortcutsEnabled: false },
            "The default overlay reserves no shortcuts");
        var legacy = Read("""{"Overlay":{"Enabled":true,"ShowOnStartup":false,"VisibilityShortcut":"Ctrl+F8"}}""");
        Check(legacy is { Enabled: true, ShowOnStartup: false, GlobalShortcuts: true, ShortcutsEnabled: true,
            VisibilityShortcut: "Ctrl+F8" }, "Existing overlay users keep their shortcuts after upgrading");
        var off = Read("""{"Overlay":{"Enabled":false,"ShowOnStartup":true}}""");
        Check(!off.Enabled && off.ShowOnStartup && !off.ShortcutsEnabled,
            "An old startup preference cannot override a disabled overlay");

        var owner = new Window();
        try
        {
            // Simulated controllers only. The owner is never shown.
            foreach (bool enabled in new[] { false, true })
            foreach (bool startup in new[] { false, true })
            foreach (bool shortcuts in new[] { false, true })
            {
                var options = legacy with { Enabled = enabled, ShowOnStartup = startup, GlobalShortcuts = shortcuts };
                using var restarted = new OverlayController(owner, Reload(options), true, "Demo CPU");
                restarted.Start();
                Check(restarted.Options == options && restarted.IsVisible == (enabled && startup) &&
                    restarted.Options.ShortcutsEnabled == (enabled && shortcuts) && !restarted.IsCompactView,
                    $"Restart with overlay={enabled}, show on startup={startup}, global shortcuts={shortcuts}");
            }

            using var controller = new OverlayController(owner, off, true, "Demo CPU");
            int saves = 0;
            controller.SettingsChanged += () => saves++;
            controller.Start();
            controller.SetEnabled(false);
            controller.Toggle();
            controller.ToggleView();
            Check(!controller.IsVisible && !controller.IsCompactView && controller.Options == off && saves == 0,
                "The shortcuts and repeated disable cannot wake the disabled overlay");

            var custom = legacy with { Readings = Metric.GpuPower };
            controller.SetOptions(custom with { Enabled = false });
            Check(!controller.IsVisible && !controller.Options.Enabled && saves == 1,
                "Editing options while off does not activate the overlay");
            controller.SetEnabled(true);
            controller.SetEnabled(true);
            Check(controller.IsVisible && controller.Options == custom && saves == 2,
                "Explicit enable shows immediately without changing the startup preference or saving twice");
            controller.ToggleView();
            Check(controller.IsVisible && controller.IsCompactView && saves == 2,
                "Compact view leaves visibility and saved preferences alone");
            var quiet = custom with { GlobalShortcuts = false, Position = Corner.TopCenter };
            controller.SetOptions(quiet);
            controller.SetOptions(quiet);
            Check(controller.IsVisible && !controller.IsCompactView && !controller.Options.ShortcutsEnabled &&
                controller.DisplayOptions == quiet && saves == 3, "Disabling shortcuts restores the saved readings");
            controller.SetEnabled(false);
            Check(!controller.IsVisible && !controller.IsCompactView && saves == 4 &&
                Reload(controller.Options) == (quiet with { Enabled = false }),
                "Disable hides the overlay and resets only transient state");
            controller.SetEnabled(true);
            Check(controller.IsVisible && !controller.IsCompactView && controller.Options == quiet && saves == 5,
                "Enabling again does not restore disabled global shortcuts");
            controller.Toggle();
            controller.ToggleView();
            Check(!controller.IsVisible && !controller.IsCompactView && controller.Options == quiet && saves == 5,
                "Hiding the overlay is temporary and does not change the master switch");
            controller.SetOptions(quiet with { GlobalShortcuts = true, ShowOnStartup = true });
            Check(!controller.IsVisible && controller.Options.ShortcutsEnabled && saves == 6,
                "Enabling shortcuts and startup visibility does not open a hidden overlay");
            using var next = new OverlayController(owner, Reload(controller.Options), true, "Demo CPU");
            next.Start();
            Check(next.IsVisible && !next.IsCompactView && next.Options.Position == Corner.TopCenter,
                "The next launch follows saved startup visibility and position");
        }
        finally { owner.Close(); }
        return checks;
    }
}
