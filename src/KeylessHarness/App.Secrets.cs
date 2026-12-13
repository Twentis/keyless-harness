using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace KeylessHarness;

/// <summary>
/// P-14: secrets at rest, such as the API keys of hosted agents. On Windows they are sealed with DPAPI for the
/// current user: only this Windows account on this PC can open them. config.json keeps "dpapi:&lt;base64&gt;".
/// Other systems refuse to store a secret for now (local models without a key still work there).
/// </summary>
public static class Secrets
{
    public const string PREFIX = "dpapi:";
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("keyless/hosted-agent/v1");

    public static bool Supported => OperatingSystem.IsWindows();

    /// <summary>The sealed form of a secret; null for an empty one.</summary>
    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return null;
        if (!Supported) throw new PlatformNotSupportedException("Saving an API key works only on Windows for now");
        return PREFIX + Convert.ToBase64String(Crypt(Encoding.UTF8.GetBytes(plain), protect: true));
    }

    /// <summary>The secret, or null when there is none or it cannot be opened (another user or PC, damaged).</summary>
    public static string Unprotect(string sealedValue)
    {
        if (string.IsNullOrEmpty(sealedValue) || !sealedValue.StartsWith(PREFIX, StringComparison.Ordinal) || !Supported) return null;
        try { return Encoding.UTF8.GetString(Crypt(Convert.FromBase64String(sealedValue[PREFIX.Length..]), protect: false)); }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DATA_BLOB { public int cbData; public IntPtr pbData; }

    const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string szDataDescr, ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr hMem);

    static byte[] Crypt(byte[] data, bool protect)
    {
        var inH = GCHandle.Alloc(data, GCHandleType.Pinned);
        var enH = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        try
        {
            var input = new DATA_BLOB { cbData = data.Length, pbData = inH.AddrOfPinnedObject() };
            var entropy = new DATA_BLOB { cbData = Entropy.Length, pbData = enH.AddrOfPinnedObject() };
            var output = new DATA_BLOB();
            var ok = protect
                ? CryptProtectData(ref input, "keyless", ref entropy, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref output)
                : CryptUnprotectData(ref input, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref output);
            if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                return result;
            }
            finally { LocalFree(output.pbData); }
        }
        finally { inH.Free(); enH.Free(); }
    }
}
