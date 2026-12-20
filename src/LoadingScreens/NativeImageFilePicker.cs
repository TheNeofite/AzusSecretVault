using AzusSecretVault.Core;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace AzusSecretVault.LoadingScreens;

/// <summary>
/// Shows the standard Windows open-file dialog for choosing an image to add to the loading
/// screen list.
/// </summary>
/// <remarks>
/// The dialog runs on its own single-threaded apartment thread and hands its result back to the
/// framework thread through <see cref="TryDequeueResult"/>. This keeps the game's message pump
/// responsive and needs no additional UI framework reference.
/// </remarks>
internal sealed class NativeImageFilePicker
{
    private const uint FosForceFileSystem = 0x00000040;
    private const uint FosPathMustExist = 0x00000800;
    private const uint FosFileMustExist = 0x00001000;
    private const int SigdnFileSysPath = unchecked((int)0x80058000);
    private const int CancelledHResult = unchecked((int)0x800704C7);
    private static readonly Guid FileOpenDialogClsid = new("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7");

    private readonly ModuleContext _context;
    private readonly ConcurrentQueue<PickerResult> _results = new();
    private int _isOpen;

    public NativeImageFilePicker(ModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    /// <summary>Whether a native dialog is currently waiting for the user.</summary>
    public bool IsOpen => Volatile.Read(ref _isOpen) != 0;

    /// <summary>Opens the dialog unless one is already open.</summary>
    public void Open()
    {
        if (Interlocked.CompareExchange(ref _isOpen, 1, 0) != 0)
            return;

        var ownerWindow = IntPtr.Zero;
        using (var process = Process.GetCurrentProcess())
            ownerWindow = process.MainWindowHandle;

        var thread = new Thread(() => ShowDialog(ownerWindow))
        {
            IsBackground = true,
            Name = "AzusSecretVault image picker",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>Takes one finished dialog result, if any.</summary>
    public bool TryDequeueResult(out string? path, out string? error)
    {
        if (_results.TryDequeue(out var result))
        {
            path = result.Path;
            error = result.Error;
            return true;
        }

        path = null;
        error = null;
        return false;
    }

    private void ShowDialog(IntPtr ownerWindow)
    {
        string? path = null;
        string? error = null;
        IFileOpenDialog? dialog = null;
        try
        {
            var dialogType = Type.GetTypeFromCLSID(FileOpenDialogClsid)
                ?? throw new InvalidOperationException("The Windows file dialog is unavailable.");
            dialog = (IFileOpenDialog)Activator.CreateInstance(dialogType)!;

            dialog.GetOptions(out var options);
            dialog.SetOptions(options | FosFileMustExist | FosPathMustExist | FosForceFileSystem);
            dialog.SetTitle("Add loading screen image");

            var filter = new ComDlgFilterSpec("Image files", "*.png;*.jpg;*.jpeg;*.bmp");
            dialog.SetFileTypes(1, ref filter);
            dialog.SetFileTypeIndex(1);

            var result = dialog.Show(ownerWindow);
            if (result == 0)
            {
                dialog.GetResult(out var item);
                try
                {
                    item.GetDisplayName(SigdnFileSysPath, out var namePointer);
                    try
                    {
                        if (namePointer != IntPtr.Zero)
                            path = Marshal.PtrToStringUni(namePointer);
                    }
                    finally
                    {
                        if (namePointer != IntPtr.Zero)
                            Marshal.FreeCoTaskMem(namePointer);
                    }
                }
                finally
                {
                    Marshal.FinalReleaseComObject(item);
                }
            }
            else if (result != CancelledHResult)
            {
                error = $"The Windows file dialog failed (0x{result:X8}).";
            }
        }
#pragma warning disable CA1031 // A failed native dialog must not escape from its background thread.
        catch (Exception ex)
        {
            error = $"The Windows file dialog could not be opened: {ex.Message}";
            _context.PluginLog.Error(ex, "Custom Loading Screens could not open the Windows file dialog.");
        }
#pragma warning restore CA1031
        finally
        {
            if (dialog is not null)
            {
                try
                {
                    Marshal.FinalReleaseComObject(dialog);
                }
#pragma warning disable CA1031 // Releasing the dialog is best effort during shutdown.
                catch (Exception)
                {
                    // Ignore a failed COM release; the runtime finalizes the wrapper.
                }
#pragma warning restore CA1031
            }

            _results.Enqueue(new PickerResult(path, error));
            Volatile.Write(ref _isOpen, 0);
        }
    }

    private readonly record struct PickerResult(string? Path, string? Error);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ComDlgFilterSpec
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string Name;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string Specification;

        public ComDlgFilterSpec(string name, string specification)
        {
            Name = name;
            Specification = specification;
        }
    }

    // The members must stay in the exact vtable order of shobjidl.h's IFileOpenDialog
    // (IFileDialog's members first, then the two IFileOpenDialog additions).
    [ComImport]
    [Guid("d57c7288-d4ad-4768-be02-9d969532d960")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialog
    {
        [PreserveSig]
        int Show(IntPtr parent);

        void SetFileTypes(uint fileTypes, ref ComDlgFilterSpec filterSpec);
        void SetFileTypeIndex(uint fileType);
        void GetFileTypeIndex(out uint fileType);
        void Advise(IntPtr events, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder(IShellItem folder);
        void SetFolder(IShellItem folder);
        void GetFolder(out IShellItem folder);
        void GetCurrentSelection(out IShellItem selection);

        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void GetResult(out IShellItem item);
        void AddPlace(IShellItem place, int placement);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
        void Close(int result);
        void SetClientGuid(ref Guid clientGuid);
        void ClearClientData();
        void SetFilter(IntPtr filter);

        void GetResults(out IntPtr results);
        void GetSelectedItems(out IntPtr items);
    }

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr bindContext, ref Guid handler, ref Guid interfaceId, out IntPtr result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(int displayName, out IntPtr name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IShellItem item, uint hint, out int order);
    }
}
