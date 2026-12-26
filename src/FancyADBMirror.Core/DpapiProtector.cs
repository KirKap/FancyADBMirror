using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace FancyADBMirror.Core;

/// <summary>Защита данных Windows DPAPI в области текущего пользователя (CurrentUser), без UI-запроса.</summary>
public static class DpapiProtector
{
    private const int CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DataBlob dataIn, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr memory);

    public static byte[] Protect(byte[] plain)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("DPAPI is available on Windows only");
        return Transform(plain, protect: true);
    }

    public static byte[] Unprotect(byte[] protectedBytes)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("DPAPI is available on Windows only");
        return Transform(protectedBytes, protect: false);
    }

    private static byte[] Transform(byte[] input, bool protect)
    {
        var inPtr = IntPtr.Zero;
        var outBlob = new DataBlob();
        try
        {
            inPtr = Marshal.AllocHGlobal(Math.Max(1, input.Length));
            if (input.Length > 0) Marshal.Copy(input, 0, inPtr, input.Length);
            var inBlob = new DataBlob { Size = input.Length, Data = inPtr };
            var ok = protect
                ? CryptProtectData(ref inBlob, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob);
            if (!ok) throw new CryptographicException(Marshal.GetLastWin32Error());
            if (outBlob.Size < 0 || outBlob.Size > 64 * 1024 * 1024) throw new CryptographicException("Unexpected DPAPI payload size");
            var result = new byte[outBlob.Size];
            if (outBlob.Size > 0) Marshal.Copy(outBlob.Data, result, 0, outBlob.Size);
            return result;
        }
        catch (Win32Exception ex)
        {
            throw new CryptographicException(ex.Message, ex);
        }
        finally
        {
            if (outBlob.Data != IntPtr.Zero) LocalFree(outBlob.Data);
            if (inPtr != IntPtr.Zero) Marshal.FreeHGlobal(inPtr);
        }
    }
}
