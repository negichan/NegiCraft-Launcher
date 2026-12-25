using System;
using System.Runtime.InteropServices;
using System.Text;

namespace NegiCraftLauncher.Core.Auth;

/// <summary>
/// Encrypts sensitive account tokens at rest using Windows DPAPI (<c>crypt32.dll</c>) with zero
/// extra NuGet dependencies. Encrypted values are tagged with <see cref="Prefix"/> so legacy
/// plaintext <c>accounts.json</c> files remain readable and are transparently upgraded on save.
/// On non-Windows platforms this degrades gracefully to plaintext storage.
/// </summary>
public static class TokenProtector
{
    public const string Prefix = "dpapi:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NegiCraftLauncher.AccountToken.v1");

    public static bool IsProtected(string? value) =>
        !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext) || IsProtected(plaintext)) return plaintext;
        if (!OperatingSystem.IsWindows()) return plaintext;

        try
        {
            var data = Encoding.UTF8.GetBytes(plaintext);
            var protectedBytes = DpapiProtect(data, Entropy);
            return Prefix + Convert.ToBase64String(protectedBytes);
        }
        catch
        {
            return plaintext;
        }
    }

    public static string Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored) || !IsProtected(stored)) return stored;
        if (!OperatingSystem.IsWindows()) return "";

        try
        {
            var cipher = Convert.FromBase64String(stored[Prefix.Length..]);
            var plainBytes = DpapiUnprotect(cipher, Entropy);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch
        {
            // Different Windows user/machine or corrupted ciphertext: force graceful re-login.
            return "";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private const int CryptprotectUiForbidden = 0x1;

    private static byte[] DpapiProtect(byte[] data, byte[] entropy)
    {
        var inHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
        var entHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        DataBlob outBlob = default;
        try
        {
            var inBlob = new DataBlob { cbData = data.Length, pbData = inHandle.AddrOfPinnedObject() };
            var entBlob = new DataBlob { cbData = entropy.Length, pbData = entHandle.AddrOfPinnedObject() };
            if (!CryptProtectData(ref inBlob, null, ref entBlob, IntPtr.Zero, IntPtr.Zero, CryptprotectUiForbidden, out outBlob))
            {
                throw new InvalidOperationException($"CryptProtectData failed ({Marshal.GetLastWin32Error()}).");
            }

            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            inHandle.Free();
            entHandle.Free();
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }

    private static byte[] DpapiUnprotect(byte[] cipher, byte[] entropy)
    {
        var inHandle = GCHandle.Alloc(cipher, GCHandleType.Pinned);
        var entHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        DataBlob outBlob = default;
        try
        {
            var inBlob = new DataBlob { cbData = cipher.Length, pbData = inHandle.AddrOfPinnedObject() };
            var entBlob = new DataBlob { cbData = entropy.Length, pbData = entHandle.AddrOfPinnedObject() };
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, CryptprotectUiForbidden, out outBlob))
            {
                throw new InvalidOperationException($"CryptUnprotectData failed ({Marshal.GetLastWin32Error()}).");
            }

            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            inHandle.Free();
            entHandle.Free();
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }
}
