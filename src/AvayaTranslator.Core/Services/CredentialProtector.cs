using System.Runtime.InteropServices;
using System.Text;

namespace AvayaTranslator.Core.Services;

/// <summary>
/// 使用 Windows DPAPI (CurrentUser) 保护 API Key 和代理密码，不引入额外依赖。
/// </summary>
public static class CredentialProtector
{
    private const string Prefix = "dpapi:";
    private const int CryptProtectUiForbidden = 0x01;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AvayaTranslator.DPAPI.v1");

    public static string Protect(string? plainText)
    {
        if (string.IsNullOrEmpty(plainText))
        {
            return string.Empty;
        }

        if (!OperatingSystem.IsWindows())
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(plainText));
        }

        var inputBytes = Encoding.UTF8.GetBytes(plainText);
        var inBlob = CreateBlob(inputBytes, out var inHandle);
        var entropyBlob = CreateBlob(Entropy, out var entropyHandle);
        var outBlob = default(DataBlob);

        try
        {
            var ok = CryptProtectData(
                ref inBlob,
                "AvayaTranslator",
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectUiForbidden,
                out outBlob);

            if (!ok)
            {
                throw new InvalidOperationException($"DPAPI 加密失败，错误码: {Marshal.GetLastWin32Error()}");
            }

            var protectedBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, protectedBytes, 0, outBlob.cbData);
            return Prefix + Convert.ToBase64String(protectedBytes);
        }
        finally
        {
            if (inHandle.IsAllocated) inHandle.Free();
            if (entropyHandle.IsAllocated) entropyHandle.Free();
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }

    public static string Unprotect(string? protectedText)
    {
        if (string.IsNullOrWhiteSpace(protectedText))
        {
            return string.Empty;
        }

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(protectedText));
            }
            catch
            {
                return string.Empty;
            }
        }

        if (!protectedText.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        byte[] encryptedBytes;
        try
        {
            encryptedBytes = Convert.FromBase64String(protectedText[Prefix.Length..]);
        }
        catch
        {
            return string.Empty;
        }

        var inBlob = CreateBlob(encryptedBytes, out var inHandle);
        var entropyBlob = CreateBlob(Entropy, out var entropyHandle);
        var outBlob = default(DataBlob);

        try
        {
            var ok = CryptUnprotectData(
                ref inBlob,
                IntPtr.Zero,
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectUiForbidden,
                out outBlob);

            if (!ok)
            {
                return string.Empty;
            }

            var plainBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, plainBytes, 0, outBlob.cbData);
            return Encoding.UTF8.GetString(plainBytes);
        }
        finally
        {
            if (inHandle.IsAllocated) inHandle.Free();
            if (entropyHandle.IsAllocated) entropyHandle.Free();
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }

    private static DataBlob CreateBlob(byte[] bytes, out GCHandle handle)
    {
        handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        return new DataBlob
        {
            cbData = bytes.Length,
            pbData = handle.AddrOfPinnedObject()
        };
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
