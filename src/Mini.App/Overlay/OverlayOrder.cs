using System;

namespace UxtuMini.Overlay;

// A game can become topmost without changing either its bounds or its HWND.
// Never request focus, and avoid reordering unrelated topmost windows every frame.
internal sealed class OverlayOrder
{
    private nint foreground;
    private (int, int, int, int) bounds;
    private long nextCheck;
    private bool changed = true, settling;

    internal void Invalidate() => changed = true;

    internal bool NeedsPlacement(long now, nint game, (int, int, int, int) rect,
        bool moved, Func<nint, bool> obscured)
    {
        if (changed || foreground != game || bounds != rect)
        {
            changed = false;
            foreground = game;
            bounds = rect;
            settling = true;
            nextCheck = now + 750;
            return true;
        }
        if (moved) return true;
        if (now < nextCheck) return false;
        nextCheck = now + 750;
        if (!settling) return obscured(game);
        settling = false;
        return true;
    }

    internal static bool IsAbove(nint hud, nint game, Func<nint, nint> previous)
    {
        // Only inspect the handles above our own window. Bounds protect against
        // a racing destroy/reorder changing the list underneath the check.
        nint current = hud;
        for (int i = 0; i < 64; i++)
        {
            nint next = previous(current);
            if (next == 0 || next == hud || next == current) return false;
            if (next == game) return true;
            current = next;
        }
        return false;
    }
}
