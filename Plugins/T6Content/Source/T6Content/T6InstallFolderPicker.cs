using System.Runtime.InteropServices;

namespace T6.Content;

/// <summary>
/// Interactive OS folder picker and retry prompt used when no Black Ops II install is configured or auto-detected.
/// Uses Win32 COM <c>IFileOpenDialog</c> on a dedicated STA thread, falling back to <c>SHBrowseForFolderW</c> if COM
/// activation fails.
/// </summary>
internal static class T6InstallFolderPicker
{
    const uint FosNoChangeDir = 0x00000008;
    const uint FosPickFolders = 0x00000020;
    const uint FosForceFileSystem = 0x00000040;
    const uint SigdnFileSysPath = 0x80058000;
    const int HResultCancelled = unchecked((int)0x800704C7);

    const uint BifReturnOnlyFsDirs = 0x00000001;
    const uint BifNewDialogStyle = 0x00000040;

    const uint MbRetryCancel = 0x00000005;
    const uint MbIconWarning = 0x00000030;
    const uint MbSetForeground = 0x00010000;
    const int IdRetry = 4;

    /// <summary>Test seam overriding <see cref="TryPickInstallFolder"/> when non-null.</summary>
    internal static Func<string, string?, string?>? TestPickerOverride;

    /// <summary>Test seam overriding <see cref="ShowRetryInvalidFolderPrompt"/> when non-null.</summary>
    internal static Func<string, bool>? TestRetryOverride;

    /// <summary>
    /// Prompts the user to select the retail Call of Duty: Black Ops II installation folder.
    /// Returns true with the chosen directory in <paramref name="selectedPath"/>, or false if cancelled or unavailable.
    /// </summary>
    internal static bool TryPickInstallFolder(string title, string? initialDir, out string? selectedPath)
    {
        if (TestPickerOverride is { } testPicker)
        {
            string? picked = testPicker(title, initialDir);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                selectedPath = picked;
                return true;
            }
            selectedPath = null;
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            selectedPath = null;
            return false;
        }

        string? result = null;
        var thread = new Thread(() =>
        {
            result = PickFolderWindowsSta(title, initialDir);
        })
        {
            IsBackground = true,
            Name = "T6InstallFolderPicker",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (!string.IsNullOrWhiteSpace(result))
        {
            selectedPath = result;
            return true;
        }

        selectedPath = null;
        return false;
    }

    /// <summary>
    /// Displays a Retry/Cancel warning dialog when the chosen folder is not a valid Black Ops II install.
    /// Returns true if the user chose Retry, false if Cancel (or non-Windows).
    /// </summary>
    internal static bool ShowRetryInvalidFolderPrompt(string message)
    {
        if (TestRetryOverride is { } testRetry)
            return testRetry(message);

        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            int response = MessageBoxW(
                nint.Zero,
                message,
                "Call of Duty: Black Ops II",
                MbRetryCancel | MbIconWarning | MbSetForeground);
            return response == IdRetry;
        }
        catch
        {
            return false;
        }
    }

    static string? PickFolderWindowsSta(string title, string? initialDir)
    {
        if (TryPickFolderComDialog(title, initialDir, out string? comPath, out bool cancelled))
            return comPath;
        if (cancelled)
            return null;
        return TryPickFolderBrowseFallback(title);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static bool TryPickFolderComDialog(string title, string? initialDir, out string? selectedPath, out bool cancelled)
    {
        selectedPath = null;
        cancelled = false;
        IFileOpenDialog? dialog = null;
        IShellItem? initialItem = null;
        IShellItem? resultItem = null;
        nint pathPtr = nint.Zero;
        try
        {
            dialog = (IFileOpenDialog)(object)new FileOpenDialogCoClass();
            dialog.GetOptions(out uint options);
            dialog.SetOptions(options | FosPickFolders | FosForceFileSystem | FosNoChangeDir);
            if (!string.IsNullOrWhiteSpace(title))
                dialog.SetTitle(title);

            if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
            {
                Guid shellItemGuid = typeof(IShellItem).GUID;
                if (SHCreateItemFromParsingName(initialDir, nint.Zero, ref shellItemGuid, out initialItem) == 0 &&
                    initialItem is not null)
                {
                    dialog.SetFolder(initialItem);
                }
            }

            int hr = dialog.Show(nint.Zero);
            if (hr == HResultCancelled)
            {
                cancelled = true;
                return false;
            }
            if (hr < 0)
                return false;

            dialog.GetResult(out resultItem);
            if (resultItem is null)
                return false;

            resultItem.GetDisplayName(SigdnFileSysPath, out pathPtr);
            selectedPath = Marshal.PtrToStringUni(pathPtr);
            return !string.IsNullOrWhiteSpace(selectedPath);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (pathPtr != nint.Zero)
                Marshal.FreeCoTaskMem(pathPtr);
            if (resultItem is not null)
                Marshal.FinalReleaseComObject(resultItem);
            if (initialItem is not null)
                Marshal.FinalReleaseComObject(initialItem);
            if (dialog is not null)
                Marshal.FinalReleaseComObject(dialog);
        }
    }

    static string? TryPickFolderBrowseFallback(string title)
    {
        nint pidl = nint.Zero;
        try
        {
            var bi = new BrowseInfoW
            {
                hwndOwner = nint.Zero,
                pidlRoot = nint.Zero,
                pszDisplayName = nint.Zero,
                lpszTitle = title,
                ulFlags = BifReturnOnlyFsDirs | BifNewDialogStyle,
                lpfn = nint.Zero,
                lParam = nint.Zero,
                iImage = 0,
            };

            pidl = SHBrowseForFolderW(ref bi);
            if (pidl == nint.Zero)
                return null;

            char[] buffer = new char[1024];
            if (!SHGetPathFromIDListW(pidl, buffer))
                return null;

            int nul = Array.IndexOf(buffer, '\0');
            int len = nul >= 0 ? nul : buffer.Length;
            return len == 0 ? null : new string(buffer, 0, len);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (pidl != nint.Zero)
                Marshal.FreeCoTaskMem(pidl);
        }
    }

    [ComImport]
    [Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    sealed class FileOpenDialogCoClass { }

    [ComImport]
    [Guid("d57c7288-d4ad-4768-be02-9d969532d960")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOpenDialog
    {
        [PreserveSig]
        int Show(nint hwndOwner);
        void SetFileTypes(uint cFileTypes, nint rgFilterSpec);
        void SetFileTypeIndex(uint iFileType);
        void GetFileTypeIndex(out uint piFileType);
        void Advise(nint pfde, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOptions(uint fos);
        void GetOptions(out uint pfos);
        void SetDefaultFolder(IShellItem psi);
        void SetFolder(IShellItem psi);
        void GetFolder(out IShellItem ppsi);
        void GetCurrentSelection(out IShellItem ppsi);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        void GetResult(out IShellItem ppsi);
        void AddPlace(IShellItem psi, int alignment);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        void Close(int hr);
        void SetClientGuid(ref Guid guid);
        void ClearClientData();
        void SetFilter(nint pFilter);
        void GetResults(out nint ppenum);
        void GetSelectedItems(out nint ppsai);
    }

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(nint pbc, ref Guid bhid, ref Guid riid, out nint ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, out nint ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct BrowseInfoW
    {
        public nint hwndOwner;
        public nint pidlRoot;
        public nint pszDisplayName;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszTitle;
        public uint ulFlags;
        public nint lpfn;
        public nint lParam;
        public int iImage;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        nint pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint SHBrowseForFolderW(ref BrowseInfoW lpbi);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SHGetPathFromIDListW(nint pidl, [Out] char[] pszPath);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int MessageBoxW(nint hWnd, string lpText, string lpCaption, uint uType);
}
