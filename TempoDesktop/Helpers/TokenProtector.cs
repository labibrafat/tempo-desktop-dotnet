using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace TempoDesktop.Helpers;

public static class TokenProtector
{
    private const string Prefix = "dpapi:";
    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static bool IsProtected(string? value)
    {
        return !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);
    }

    public static string Protect(string? plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
            return "";

        if (IsProtected(plaintext))
            return plaintext;

        byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext);
        DATA_BLOB inBlob = default;
        DATA_BLOB outBlob = default;

        try
        {
            inBlob.cbData = plainBytes.Length;
            inBlob.pbData = Marshal.AllocHGlobal(plainBytes.Length);
            Marshal.Copy(plainBytes, 0, inBlob.pbData, plainBytes.Length);

            if (!CryptProtectData(
                    ref inBlob,
                    "TempoDesktopAuthToken",
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CRYPTPROTECT_UI_FORBIDDEN,
                    out outBlob))
            {
                int err = Marshal.GetLastWin32Error();
                throw new CryptographicException($"DPAPI CryptProtectData failed with Win32 error {err}.");
            }

            byte[] encrypted = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, encrypted, 0, outBlob.cbData);
            return Prefix + Convert.ToBase64String(encrypted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
            if (inBlob.pbData != IntPtr.Zero)
            {
                ZeroAndFreeHGlobal(inBlob.pbData, inBlob.cbData);
            }
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }
        }
    }

    public static string Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored))
            return "";

        if (!IsProtected(stored))
            return stored;

        string b64 = stored[Prefix.Length..];
        byte[] encrypted = Convert.FromBase64String(b64);
        DATA_BLOB inBlob = default;
        DATA_BLOB outBlob = default;

        try
        {
            inBlob.cbData = encrypted.Length;
            inBlob.pbData = Marshal.AllocHGlobal(encrypted.Length);
            Marshal.Copy(encrypted, 0, inBlob.pbData, encrypted.Length);

            if (!CryptUnprotectData(
                    ref inBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CRYPTPROTECT_UI_FORBIDDEN,
                    out outBlob))
            {
                int err = Marshal.GetLastWin32Error();
                throw new CryptographicException($"DPAPI CryptUnprotectData failed with Win32 error {err}.");
            }

            byte[] plainBytes = new byte[outBlob.cbData];
            try
            {
                Marshal.Copy(outBlob.pbData, plainBytes, 0, outBlob.cbData);
                return Encoding.UTF8.GetString(plainBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }
        finally
        {
            if (inBlob.pbData != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(inBlob.pbData);
            }
            if (outBlob.pbData != IntPtr.Zero)
            {
                ZeroUnmanaged(outBlob.pbData, outBlob.cbData);
                LocalFree(outBlob.pbData);
            }
        }
    }

    private static void ZeroAndFreeHGlobal(IntPtr ptr, int length)
    {
        ZeroUnmanaged(ptr, length);
        Marshal.FreeHGlobal(ptr);
    }

    private static void ZeroUnmanaged(IntPtr ptr, int length)
    {
        if (ptr == IntPtr.Zero || length <= 0) return;
        byte[] zeros = new byte[Math.Min(length, 256)];
        int offset = 0;
        while (offset < length)
        {
            int count = Math.Min(zeros.Length, length - offset);
            Marshal.Copy(zeros, 0, IntPtr.Add(ptr, offset), count);
            offset += count;
        }
    }
}
