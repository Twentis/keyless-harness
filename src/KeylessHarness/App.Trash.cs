using System.Runtime.InteropServices;

namespace KeylessHarness;

/// <summary>
/// ID-2: an optional Recycle Bin for delete_path (trash: true). The file or folder goes where Windows keeps
/// its deleted items and can be restored by the user; without the flag a delete stays final, as before.
/// </summary>
public partial class App
{
    /// <summary>
    /// Moves a file or a folder to the Recycle Bin. Windows only: other systems have no such place.
    /// SHFileOperationW with FOF_NOERRORUI/FOF_SILENT never shows a window, so a failure comes back as an
    /// exception instead of a modal dialog that would hang the agent's tool call.
    /// </summary>
    public static void MoveToTrash(string path, bool isDirectory)
    {
        _ = isDirectory; // the shell tells a file from a folder by itself
        if (!OperatingSystem.IsWindows())
            throw new Exception("trash: true works only on Windows — the Recycle Bin does not exist on this system");
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = Path.GetFullPath(path) + "\0", // SHFileOperation wants a double-NUL-terminated list
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT,
        };
        var rc = SHFileOperationW(ref op);
        if (op.fAnyOperationsAborted) throw new Exception("The move to the Recycle Bin was cancelled");
        if (rc != 0) throw new Exception($"The Recycle Bin refused {path}: error 0x{rc:X}");
    }

    const uint FO_DELETE = 0x0003;
    const ushort FOF_SILENT = 0x0004, FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperationW(ref SHFILEOPSTRUCT lpFileOp);
}
