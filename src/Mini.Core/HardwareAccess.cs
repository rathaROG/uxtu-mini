namespace UxtuMini.Core;

public static class HardwareAccess
{
    // Serializes local sensor access with a complete tuning transaction.
    public static SemaphoreSlim Gate { get; } = new(1, 1);
}
