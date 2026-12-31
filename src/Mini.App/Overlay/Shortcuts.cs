using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace UxtuMini.Overlay;

internal readonly record struct Shortcut(ModifierKeys Modifiers, Key Key)
{
    internal static bool TryParse(string? text, out Shortcut shortcut)
    {
        shortcut = default;
        if (string.IsNullOrEmpty(text) || text.Length > 40) return false;
        var tokens = text.Split('+', StringSplitOptions.TrimEntries);
        ModifierKeys modifiers = ModifierKeys.None;
        foreach (string part in tokens.AsSpan(0, tokens.Length - 1))
        {
            ModifierKeys flag = part switch
            {
                "Ctrl" => ModifierKeys.Control,
                "Alt" => ModifierKeys.Alt,
                "Shift" => ModifierKeys.Shift,
                _ => ModifierKeys.None
            };
            if (flag == 0 || modifiers.HasFlag(flag)) return false;
            modifiers |= flag;
        }
        if (!Enum.TryParse<Key>(tokens[^1], out var key) || key.ToString() != tokens[^1]) return false;
        shortcut = new Shortcut(modifiers, key);
        return shortcut.IsAllowed;
    }

    internal bool IsAllowed =>
        !Modifiers.HasFlag(ModifierKeys.Windows) &&
        (Key is >= Key.F1 and <= Key.F24 ||
         (Modifiers & (ModifierKeys.Alt | ModifierKeys.Control)) != 0 &&
         Key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9);

    // Recording only. Previously saved shortcuts remain valid on startup.
    internal bool RequiresConfirmation => Key is >= Key.F1 and <= Key.F12 &&
        Modifiers is ModifierKeys.None or ModifierKeys.Shift;

    public override string ToString() =>
        (Modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") +
        (Modifiers.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") +
        (Modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + Key;
}

internal sealed class Shortcuts : IDisposable
{
    private const int WindowId = 0x4D01, ContentsId = 0x4D02;
    private readonly HwndSource _source;
    private readonly Action _toggle, _toggleContents;
    private bool _window, _contents;

    public Shortcuts(Window owner, Action toggle, Action toggleContents)
    {
        _toggle = toggle;
        _toggleContents = toggleContents;
        _source = HwndSource.FromHwnd(new WindowInteropHelper(owner).EnsureHandle());
        _source.AddHook(OnMessage);
    }

    public string? Register(OverlayOptions options, bool visible)
    {
        Clear();
        if (!options.ShortcutsEnabled) return null;
        _window = Register(WindowId, options.VisibilityShortcut);
        _contents = visible && Register(ContentsId, options.ContentsShortcut);
        string? failed = !_window ? options.VisibilityShortcut :
            visible && !_contents ? options.ContentsShortcut : null;
        return failed is null ? null : $"{failed} is unavailable. Choose a different overlay shortcut.";
    }

    private bool Register(int id, string text) =>
        Shortcut.TryParse(text, out var shortcut) &&
        RegisterHotKey(_source.Handle, id, (uint)shortcut.Modifiers | 0x4000 /* MOD_NOREPEAT */,
            (uint)KeyInterop.VirtualKeyFromKey(shortcut.Key));

    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr id, IntPtr data, ref bool handled)
    {
        if (message == 0x0312) // WM_HOTKEY
        {
            if (id == WindowId && _window) { handled = true; _toggle(); }
            if (id == ContentsId && _contents) { handled = true; _toggleContents(); }
        }
        return IntPtr.Zero;
    }

    public void Clear()
    {
        if (!_source.IsDisposed)
        {
            if (_window) UnregisterHotKey(_source.Handle, WindowId);
            if (_contents) UnregisterHotKey(_source.Handle, ContentsId);
        }
        _window = _contents = false;
    }

    public void Dispose()
    {
        Clear();
        if (!_source.IsDisposed) _source.RemoveHook(OnMessage);
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
