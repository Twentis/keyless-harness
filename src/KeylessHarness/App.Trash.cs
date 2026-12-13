using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace KeylessHarness;

/// <summary>
/// ID-2: an optional Recycle Bin for delete_path (trash: true). The file or folder goes where Windows keeps
/// its deleted items and can be restored by the user; without the flag a delete stays final, as before.
/// </summary>
public partial class App
{
    /// <summary>Test hook: replaces the actual OS Recycle Bin call so unit tests do not fill the user's real bin.</summary>
    internal Action<string, bool> MoveToTrashOverride;

    /// <summary>Test hook: overrides the Windows platform check so non-Windows behavior is testable on Windows.</summary>
    internal Func<bool> TrashPlatformOverride;

    bool IsTrashPlatformSupported() => TrashPlatformOverride != null ? TrashPlatformOverride() : OperatingSystem.IsWindows();

    /// <summary>
    /// Checks that trash: true can be used for this path before prompting the user or taking a snapshot.
    /// Rejects non-Windows systems, UNC/network paths, non-fixed drives and paths >= MAX_PATH (260) so the
    /// Recycle Bin is never asked to operate on a location that cannot recycle.
    /// </summary>
    internal string ValidateTrashPath(string path)
    {
        if (!IsTrashPlatformSupported())
            throw new Exception("trash: true works only on Windows — the Recycle Bin does not exist on this system");
        return NormalizeAndCheckTrashPath(path);
    }

    static string NormalizeAndCheckTrashPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new Exception("trash: true requires a file or folder path");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
            throw new Exception($"trash: true cannot move a network/UNC path to the Recycle Bin: {path}");
        if (full.Length >= 260)
            throw new Exception($"trash: true cannot move paths of 260+ characters to the Recycle Bin ({full.Length} chars): {path}");
        var root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && OperatingSystem.IsWindows())
        {
            DriveType dt;
            try { dt = new DriveInfo(root).DriveType; }
            catch { dt = DriveType.Unknown; }
            if (dt != DriveType.Fixed)
                throw new Exception($"trash: true works only on fixed local drives (drive {root.TrimEnd('\\')} is {dt})");
        }
        return full;
    }

    internal void RunMoveToTrash(string abs, bool isDirectory)
    {
        var full = ValidateTrashPath(abs);
        if (MoveToTrashOverride != null) { MoveToTrashOverride(full, isDirectory); return; }
        MoveToTrash(full, isDirectory);
    }

    /// <summary>Removes a just-recorded file snapshot when the subsequent delete/trash call fails.</summary>
    internal void DiscardFileSnapshot(string changeId)
    {
        if (string.IsNullOrEmpty(changeId)) return;
        var idx = fileChanges.FindLastIndex(c => c.Id == changeId);
        if (idx < 0) return;
        var entry = fileChanges[idx];
        fileChanges.RemoveAt(idx);
        try { if (entry.BackupFile != null && File.Exists(entry.BackupFile)) File.Delete(entry.BackupFile); } catch { }
    }

    /// <summary>
    /// Moves a file or a folder to the Recycle Bin using COM IFileOperation with a progress sink that aborts
    /// before deletion if Windows would fall back to permanent deletion (disabled Recycle Bin, file larger than
    /// Recycle Bin quota, etc.). FOF_NOERRORUI | FOF_SILENT | FOF_NOCONFIRMATION guarantee no modal dialog appears.
    /// </summary>
    public static void MoveToTrash(string path, bool isDirectory)
    {
        _ = isDirectory; // the shell tells a file from a folder by itself
        if (!OperatingSystem.IsWindows())
            throw new Exception("trash: true works only on Windows — the Recycle Bin does not exist on this system");
        var full = NormalizeAndCheckTrashPath(path);
        MoveToTrashSta(full);
    }

    [SupportedOSPlatform("windows")]
    internal static void MoveToTrashSta(string full)
    {
        Exception caught = null;
        void Run()
        {
            IFileOperation op = null;
            IShellItem item = null;
            uint cookie = 0;
            var sink = new RecycleOnlySink();
            try
            {
                var clsid = CLSID_FileOperation;
                var iidOp = IID_IFileOperation;
                var hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iidOp, out op);
                if (hr < 0 || op == null)
                    throw new Exception($"Could not open the Recycle Bin (HRESULT 0x{(uint)hr:X8})");

                hr = op.Advise(sink, out cookie);
                if (hr < 0)
                    throw new Exception($"Could not attach Recycle Bin safety check (HRESULT 0x{(uint)hr:X8})");

                const uint flags = FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI
                                 | FOFX_RECYCLEONDELETE | FOFX_ADDUNDORECORD | FOFX_EARLYFAILURE;
                hr = op.SetOperationFlags(flags);
                if (hr < 0)
                    throw new Exception($"Could not configure the Recycle Bin (HRESULT 0x{(uint)hr:X8})");

                var iidItem = IID_IShellItem;
                hr = SHCreateItemFromParsingName(full, IntPtr.Zero, ref iidItem, out item);
                if (hr < 0 || item == null)
                    throw new Exception($"The Recycle Bin could not open {full}: {DescribeTrashHr(hr)}");

                hr = op.DeleteItem(item, IntPtr.Zero);
                if (hr < 0)
                    throw new Exception($"The Recycle Bin refused {full}: {DescribeTrashHr(hr)}");

                hr = op.PerformOperations();
                var abortHr = op.GetAnyOperationsAborted(out var aborted);
                if (sink.RefusedPermanentDelete)
                    throw new Exception($"The Recycle Bin cannot hold {full} (would delete permanently; aborted to keep the file intact)");
                if (hr < 0)
                    throw new Exception($"The Recycle Bin refused {full}: {DescribeTrashHr(hr)}");
                if (abortHr >= 0 && aborted)
                    throw new Exception($"The move to the Recycle Bin was cancelled for {full}");
                if (File.Exists(full) || Directory.Exists(full))
                    throw new Exception($"The Recycle Bin did not move {full}");
            }
            catch (Exception ex) { caught = ex; }
            finally
            {
                if (op != null && cookie != 0) try { op.Unadvise(cookie); } catch { }
                if (item != null) try { Marshal.FinalReleaseComObject(item); } catch { }
                if (op != null) try { Marshal.FinalReleaseComObject(op); } catch { }
            }
        }

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            Run();
        }
        else
        {
            var t = new Thread(Run) { IsBackground = true, Name = "keyless-trash" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
        }
        if (caught != null) throw caught;
    }

    internal static string DescribeTrashHr(int hr) => unchecked((uint)hr) switch
    {
        0x80270003 => "file is too large for the Recycle Bin (0x80270003)",
        0x80270004 => "Recycle Bin is unavailable or disabled on this drive (0x80270004)",
        0x80270005 => "Recycle Bin rejected the item (0x80270005)",
        0x80070002 => "file or folder not found (0x80070002)",
        0x80070005 => "access denied (0x80070005)",
        0x80070020 => "file is in use by another process (0x80070020)",
        0x800700CE => "path is too long for the Recycle Bin (0x800700CE)",
        var code => $"error 0x{code:X8}",
    };

    /// <summary>Aborts before IFileOperation can fall back to permanent deletion.</summary>
    sealed class RecycleOnlySink : IFileOperationProgressSink
    {
        const uint TSF_DELETE_RECYCLE_IF_POSSIBLE = 0x00000080;
        const int E_ABORT = unchecked((int)0x80004004);
        public bool RefusedPermanentDelete;

        public int StartOperations() => 0;
        public int FinishOperations(int hrResult) => 0;
        public int PreRenameItem(uint dwFlags, IShellItem psiItem, string pszNewName) => 0;
        public int PostRenameItem(uint dwFlags, IShellItem psiItem, string pszNewName, int hrRename, IShellItem psiNewlyCreated) => 0;
        public int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string pszNewName) => 0;
        public int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string pszNewName, int hrMove, IShellItem psiNewlyCreated) => 0;
        public int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string pszNewName) => 0;
        public int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string pszNewName, int hrCopy, IShellItem psiNewlyCreated) => 0;
        public int PreDeleteItem(uint dwFlags, IShellItem psiItem)
        {
            if ((dwFlags & TSF_DELETE_RECYCLE_IF_POSSIBLE) == 0)
            {
                RefusedPermanentDelete = true;
                return E_ABORT;
            }
            return 0;
        }
        public int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem psiNewlyCreated) => 0;
        public int PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, string pszNewName) => 0;
        public int PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, string pszNewName, string pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem psiNewItem) => 0;
        public int UpdateProgress(uint iWorkTotal, uint iWorkSoFar) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    const uint CLSCTX_INPROC_SERVER = 0x1;
    const uint FOF_SILENT = 0x00000004;
    const uint FOF_NOCONFIRMATION = 0x00000010;
    const uint FOF_ALLOWUNDO = 0x00000040;
    const uint FOF_NOERRORUI = 0x00000400;
    const uint FOFX_RECYCLEONDELETE = 0x00080000;
    const uint FOFX_EARLYFAILURE = 0x00100000;
    const uint FOFX_ADDUNDORECORD = 0x20000000;

    static readonly Guid CLSID_FileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    static readonly Guid IID_IFileOperation = new("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8");
    static readonly Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem { }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hrResult);
        [PreserveSig] int PreRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        [PreserveSig] int PostRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, int hrRename, IShellItem psiNewlyCreated);
        [PreserveSig] int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        [PreserveSig] int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, int hrMove, IShellItem psiNewlyCreated);
        [PreserveSig] int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        [PreserveSig] int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, int hrCopy, IShellItem psiNewlyCreated);
        [PreserveSig] int PreDeleteItem(uint dwFlags, IShellItem psiItem);
        [PreserveSig] int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem psiNewlyCreated);
        [PreserveSig] int PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        [PreserveSig] int PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, [MarshalAs(UnmanagedType.LPWStr)] string pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem psiNewItem);
        [PreserveSig] int UpdateProgress(uint iWorkTotal, uint iWorkSoFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        [PreserveSig] int Advise(IFileOperationProgressSink pfops, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOperationFlags(uint dwOperationFlags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string pszMessage);
        [PreserveSig] int SetProgressDialog(IntPtr popd);
        [PreserveSig] int SetProperties(IntPtr pproparray);
        [PreserveSig] int SetOwnerWindow(IntPtr hwndOwner);
        [PreserveSig] int ApplyPropertiesToItem(IShellItem psiItem);
        [PreserveSig] int ApplyPropertiesToItems(IntPtr punkItems);
        [PreserveSig] int RenameItem(IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);
        [PreserveSig] int RenameItems(IntPtr pUnkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        [PreserveSig] int MoveItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);
        [PreserveSig] int MoveItems(IntPtr punkItems, IShellItem psiDestinationFolder);
        [PreserveSig] int CopyItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszCopyName, IntPtr pfopsItem);
        [PreserveSig] int CopyItems(IntPtr punkItems, IShellItem psiDestinationFolder);
        [PreserveSig] int DeleteItem(IShellItem psiItem, IntPtr pfopsItem);
        [PreserveSig] int DeleteItems(IntPtr punkItems);
        [PreserveSig] int NewItem(IShellItem psiDestinationFolder, uint dwFileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string pszName, [MarshalAs(UnmanagedType.LPWStr)] string pszTemplateName, IntPtr pfopsItem);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool pfAnyOperationsAborted);
    }

    [DllImport("ole32.dll")]
    static extern int CoCreateInstance(
        ref Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IFileOperation ppv);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);
}
