// SPDX-License-Identifier: BSD-3-Clause

using System;
using System.IO;
using System.Runtime.InteropServices;

namespace RadiusXtract.Helpers;

/// <summary>
/// Shows a native Windows Save As dialog that automatically appends " (1)", " (2)", etc.
/// when the target filename already exists in whichever folder the user opens or navigates to.
/// </summary>
public static class SaveFileDialogHelper
{
    private static readonly Guid ClsidFileSaveDialog = new("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B");

    private const uint FosOverwritePrompt = 0x00000002;
    private const uint FosForceFileSystem = 0x00000040;
    private const uint FosPathMustExist = 0x00000800;
    private const uint SigdnFileSysPath = 0x80058000;
    private const int ErrorCancelled = unchecked((int)0x800704C7);
    private const int SOk = 0;
    private const int ENotImpl = unchecked((int)0x80004001);

    /// <summary>
    /// Computes the first non-colliding filename in <paramref name="folderPath"/> using
    /// Windows-style numbering: <c>baseStem.ext</c>, <c>baseStem (1).ext</c>, <c>baseStem (2).ext</c>, etc.
    /// </summary>
    public static string GetUniqueFileName(string? folderPath, string baseStem, string extension)
    {
        string normalizedExt = NormalizeExtension(extension);
        string candidate = baseStem + normalizedExt;
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return candidate;
        }

        if (!File.Exists(Path.Combine(folderPath, candidate)))
        {
            return candidate;
        }

        int index = 1;
        while (true)
        {
            string numbered = $"{baseStem} ({index}){normalizedExt}";
            if (!File.Exists(Path.Combine(folderPath, numbered)))
            {
                return numbered;
            }
            index++;
        }
    }

    /// <summary>
    /// Opens the Windows Save As dialog pre-populated with a non-colliding filename for the
    /// active folder (and updated dynamically whenever the user switches folders).
    /// Returns the chosen full path, or <c>null</c> if cancelled.
    /// </summary>
    public static string? ShowSaveDialog(
        IntPtr hwndOwner,
        string baseStem,
        string extension,
        string filterDescription,
        string? defaultFolderPath = null)
    {
        string normalizedExt = NormalizeExtension(extension);
        string bareExt = normalizedExt.TrimStart('.');

        Type? dialogType = Type.GetTypeFromCLSID(ClsidFileSaveDialog, throwOnError: true);
        if (dialogType == null) return null;

        var dialog = (IFileSaveDialog)Activator.CreateInstance(dialogType)!;
        uint cookie = 0;
        bool advised = false;

        try
        {
            var filters = new[]
            {
                new COMDLG_FILTERSPEC
                {
                    pszName = filterDescription,
                    pszSpec = $"*{normalizedExt}"
                }
            };

            Marshal.ThrowExceptionForHR(dialog.SetFileTypes((uint)filters.Length, filters));
            Marshal.ThrowExceptionForHR(dialog.SetFileTypeIndex(1));
            Marshal.ThrowExceptionForHR(dialog.SetDefaultExtension(bareExt));

            Marshal.ThrowExceptionForHR(dialog.GetOptions(out uint options));
            Marshal.ThrowExceptionForHR(dialog.SetOptions(options | FosOverwritePrompt | FosForceFileSystem | FosPathMustExist));

            if (!string.IsNullOrWhiteSpace(defaultFolderPath) && Directory.Exists(defaultFolderPath))
            {
                Guid shellItemIid = typeof(IShellItem).GUID;
                if (SHCreateItemFromParsingName(defaultFolderPath, IntPtr.Zero, ref shellItemIid, out IShellItem? defaultFolderItem) == SOk
                    && defaultFolderItem != null)
                {
                    dialog.SetDefaultFolder(defaultFolderItem);
                }
            }

            // Fallback suggestion before OnFolderChange fires with the dialog's actual initial folder.
            Marshal.ThrowExceptionForHR(dialog.SetFileName(GetUniqueFileName(defaultFolderPath, baseStem, normalizedExt)));

            var events = new UniqueNameDialogEvents(baseStem, normalizedExt);
            if (dialog.Advise(events, out cookie) == SOk)
            {
                advised = true;
            }

            int showHr = dialog.Show(hwndOwner);
            if (showHr == ErrorCancelled)
            {
                return null;
            }
            Marshal.ThrowExceptionForHR(showHr);

            Marshal.ThrowExceptionForHR(dialog.GetResult(out IShellItem? resultItem));
            if (resultItem == null) return null;

            Marshal.ThrowExceptionForHR(resultItem.GetDisplayName(SigdnFileSysPath, out IntPtr pszPath));
            try
            {
                return Marshal.PtrToStringUni(pszPath);
            }
            finally
            {
                if (pszPath != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(pszPath);
                }
            }
        }
        finally
        {
            if (advised && cookie != 0)
            {
                dialog.Unadvise(cookie);
            }
        }
    }

    private static string NormalizeExtension(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension)) return string.Empty;
        return extension.StartsWith('.') ? extension : "." + extension;
    }

    internal static string StripExtension(string fileName, string normalizedExt)
    {
        return !string.IsNullOrEmpty(normalizedExt) && fileName.EndsWith(normalizedExt, StringComparison.OrdinalIgnoreCase)
            ? fileName[..^normalizedExt.Length]
            : fileName;
    }

    internal static bool IsAutoGeneratedStem(string stem, string baseStem)
    {
        if (string.IsNullOrEmpty(stem) || string.Equals(stem, baseStem, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string numberedPrefix = baseStem + " (";
        if (!stem.StartsWith(numberedPrefix, StringComparison.OrdinalIgnoreCase) || !stem.EndsWith(")"))
        {
            return false;
        }

        string numberPart = stem.Substring(numberedPrefix.Length, stem.Length - numberedPrefix.Length - 1);
        return int.TryParse(numberPart, out int index) && index > 0;
    }

    private sealed class UniqueNameDialogEvents : IFileDialogEvents
    {
        private readonly string _baseStem;
        private readonly string _normalizedExt;

        public UniqueNameDialogEvents(string baseStem, string normalizedExt)
        {
            _baseStem = baseStem;
            _normalizedExt = normalizedExt;
        }

        public int OnFileOk(IFileDialog pfd) => ENotImpl;

        public int OnFolderChanging(IFileDialog pfd, IShellItem psiFolder) => ENotImpl;

        public int OnFolderChange(IFileDialog pfd)
        {
            try
            {
                if (pfd.GetFolder(out IShellItem? folder) != SOk || folder == null)
                {
                    return SOk;
                }

                string? folderPath = null;
                if (folder.GetDisplayName(SigdnFileSysPath, out IntPtr pszFolderPath) == SOk && pszFolderPath != IntPtr.Zero)
                {
                    try
                    {
                        folderPath = Marshal.PtrToStringUni(pszFolderPath);
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(pszFolderPath);
                    }
                }

                if (string.IsNullOrWhiteSpace(folderPath))
                {
                    return SOk;
                }

                string currentName = string.Empty;
                if (pfd.GetFileName(out IntPtr pszFileName) == SOk && pszFileName != IntPtr.Zero)
                {
                    try
                    {
                        currentName = Marshal.PtrToStringUni(pszFileName) ?? string.Empty;
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(pszFileName);
                    }
                }

                string currentStem = StripExtension(currentName.Trim(), _normalizedExt);
                if (!IsAutoGeneratedStem(currentStem, _baseStem))
                {
                    // Preserve any custom name the user manually typed.
                    return SOk;
                }

                string uniqueName = GetUniqueFileName(folderPath, _baseStem, _normalizedExt);
                string uniqueStem = StripExtension(uniqueName, _normalizedExt);
                if (!string.Equals(currentStem, uniqueStem, StringComparison.OrdinalIgnoreCase))
                {
                    pfd.SetFileName(uniqueName);
                }
            }
            catch
            {
                // Never block folder navigation if querying folder contents fails.
            }

            return SOk;
        }

        public int OnSelectionChange(IFileDialog pfd) => ENotImpl;

        public int OnShareViolation(IFileDialog pfd, IShellItem psi, out uint pResponse)
        {
            pResponse = 0;
            return ENotImpl;
        }

        public int OnTypeChange(IFileDialog pfd) => ENotImpl;

        public int OnOverwrite(IFileDialog pfd, IShellItem psi, out uint pResponse)
        {
            pResponse = 0;
            return ENotImpl;
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct COMDLG_FILTERSPEC
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pszName;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string pszSpec;
    }

    [ComImport]
    [Guid("42f85136-db7e-439c-85f1-e4075d135fc8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr hwndOwner);
        [PreserveSig] int SetFileTypes(uint cFileTypes, [In, MarshalAs(UnmanagedType.LPArray)] COMDLG_FILTERSPEC[] rgFilterSpec);
        [PreserveSig] int SetFileTypeIndex(uint iFileType);
        [PreserveSig] int GetFileTypeIndex(out uint piFileType);
        [PreserveSig] int Advise([In, MarshalAs(UnmanagedType.Interface)] IFileDialogEvents pfde, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOptions(uint fos);
        [PreserveSig] int GetOptions(out uint pfos);
        [PreserveSig] int SetDefaultFolder([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi);
        [PreserveSig] int SetFolder([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi);
        [PreserveSig] int GetFolder([MarshalAs(UnmanagedType.Interface)] out IShellItem? ppsi);
        [PreserveSig] int GetCurrentSelection([MarshalAs(UnmanagedType.Interface)] out IShellItem? ppsi);
        [PreserveSig] int SetFileName([In, MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int GetFileName(out IntPtr pszName);
        [PreserveSig] int SetTitle([In, MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        [PreserveSig] int SetOkButtonLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszText);
        [PreserveSig] int SetFileNameLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        [PreserveSig] int GetResult([MarshalAs(UnmanagedType.Interface)] out IShellItem? ppsi);
        [PreserveSig] int AddPlace([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi, uint fdap);
        [PreserveSig] int SetDefaultExtension([In, MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        [PreserveSig] int Close(int hr);
        [PreserveSig] int SetClientGuid(ref Guid guid);
        [PreserveSig] int ClearClientData();
        [PreserveSig] int SetFilter(IntPtr pFilter);
    }

    [ComImport]
    [Guid("84bccd23-5fde-4cdb-aea4-af64b83d78ab")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileSaveDialog
    {
        [PreserveSig] int Show(IntPtr hwndOwner);
        [PreserveSig] int SetFileTypes(uint cFileTypes, [In, MarshalAs(UnmanagedType.LPArray)] COMDLG_FILTERSPEC[] rgFilterSpec);
        [PreserveSig] int SetFileTypeIndex(uint iFileType);
        [PreserveSig] int GetFileTypeIndex(out uint piFileType);
        [PreserveSig] int Advise([In, MarshalAs(UnmanagedType.Interface)] IFileDialogEvents pfde, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOptions(uint fos);
        [PreserveSig] int GetOptions(out uint pfos);
        [PreserveSig] int SetDefaultFolder([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi);
        [PreserveSig] int SetFolder([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi);
        [PreserveSig] int GetFolder([MarshalAs(UnmanagedType.Interface)] out IShellItem? ppsi);
        [PreserveSig] int GetCurrentSelection([MarshalAs(UnmanagedType.Interface)] out IShellItem? ppsi);
        [PreserveSig] int SetFileName([In, MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int GetFileName(out IntPtr pszName);
        [PreserveSig] int SetTitle([In, MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        [PreserveSig] int SetOkButtonLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszText);
        [PreserveSig] int SetFileNameLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        [PreserveSig] int GetResult([MarshalAs(UnmanagedType.Interface)] out IShellItem? ppsi);
        [PreserveSig] int AddPlace([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi, uint fdap);
        [PreserveSig] int SetDefaultExtension([In, MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        [PreserveSig] int Close(int hr);
        [PreserveSig] int SetClientGuid(ref Guid guid);
        [PreserveSig] int ClearClientData();
        [PreserveSig] int SetFilter(IntPtr pFilter);
        [PreserveSig] int SetSaveAsItem([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi);
        [PreserveSig] int SetProperties(IntPtr pStore);
        [PreserveSig] int SetCollectedProperties(IntPtr pList, [MarshalAs(UnmanagedType.Bool)] bool fAppendDefault);
        [PreserveSig] int GetProperties(out IntPtr ppStore);
        [PreserveSig] int ApplyProperties([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi, IntPtr pStore, IntPtr hwnd, IntPtr pSink);
    }

    [ComImport]
    [Guid("973510db-7d7f-452b-8975-74a85828d354")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialogEvents
    {
        [PreserveSig] int OnFileOk([In, MarshalAs(UnmanagedType.Interface)] IFileDialog pfd);
        [PreserveSig] int OnFolderChanging([In, MarshalAs(UnmanagedType.Interface)] IFileDialog pfd, [In, MarshalAs(UnmanagedType.Interface)] IShellItem psiFolder);
        [PreserveSig] int OnFolderChange([In, MarshalAs(UnmanagedType.Interface)] IFileDialog pfd);
        [PreserveSig] int OnSelectionChange([In, MarshalAs(UnmanagedType.Interface)] IFileDialog pfd);
        [PreserveSig] int OnShareViolation([In, MarshalAs(UnmanagedType.Interface)] IFileDialog pfd, [In, MarshalAs(UnmanagedType.Interface)] IShellItem psi, out uint pResponse);
        [PreserveSig] int OnTypeChange([In, MarshalAs(UnmanagedType.Interface)] IFileDialog pfd);
        [PreserveSig] int OnOverwrite([In, MarshalAs(UnmanagedType.Interface)] IFileDialog pfd, [In, MarshalAs(UnmanagedType.Interface)] IShellItem psi, out uint pResponse);
    }

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi, uint hint, out int piOrder);
    }
}
