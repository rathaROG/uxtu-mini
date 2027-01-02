using Microsoft.Win32.SafeHandles;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace UxtuMini.Platform;

// The authentication ID identifies this logon across process launches within a boot.
internal static class SignInIdentity
{
    internal static string Read()
    {
        using var identity = WindowsIdentity.GetCurrent();
        const int tokenStatistics = 10;
        int size = Marshal.SizeOf<TokenStatistics>();
        if (!GetTokenInformation(identity.AccessToken, tokenStatistics, out var token, size,
            out int returned) || returned != size || token.AuthenticationId == 0)
            return string.Empty;
        return token.AuthenticationId.ToString("X16", CultureInfo.InvariantCulture);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenStatistics
    {
        public ulong TokenId, AuthenticationId;
        public long ExpirationTime;
        public int TokenType, ImpersonationLevel;
        public uint DynamicCharged, DynamicAvailable, GroupCount, PrivilegeCount;
        public ulong ModifiedId;
    }

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        out TokenStatistics buffer, int length, out int returned);
}
