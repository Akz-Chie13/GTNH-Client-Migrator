using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace GtnhMigrator
{
    // Native Windows folder dialog with a path bar, pinned folders and search.
    internal static class FolderPicker
    {
        [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes();
            void SetFileTypeIndex();
            void GetFileTypeIndex();
            void Advise();
            void Unadvise();
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder();
            void GetCurrentSelection();
            void SetFileName();
            void GetFileName();
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetFileNameLabel();
            void GetResult(out IShellItem item);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler();
            void GetParent();
            void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string value);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItem item);

        public static string Select(Window owner, string title, string initial)
        {
            var dialog = (IFileDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(
                new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")));
            IShellItem folder = null, selected = null;
            try
            {
                uint flags;
                dialog.GetOptions(out flags);
                const uint PickFolders = 0x20, ForceFileSystem = 0x40, PathMustExist = 0x800, DontAddToRecent = 0x02000000;
                dialog.SetOptions(flags | PickFolders | ForceFileSystem | PathMustExist | DontAddToRecent);
                dialog.SetTitle(title);
                dialog.SetOkButtonLabel("选择文件夹");
                if (Directory.Exists(initial))
                {
                    var iid = typeof(IShellItem).GUID;
                    SHCreateItemFromParsingName(initial, IntPtr.Zero, ref iid, out folder);
                    dialog.SetFolder(folder);
                }
                int hr = dialog.Show(new WindowInteropHelper(owner).Handle);
                if (hr == unchecked((int)0x800704C7)) return null;
                Marshal.ThrowExceptionForHR(hr);
                dialog.GetResult(out selected);
                string path;
                selected.GetDisplayName(0x80058000, out path);
                return path;
            }
            finally
            {
                if (selected != null) Marshal.ReleaseComObject(selected);
                if (folder != null) Marshal.ReleaseComObject(folder);
                Marshal.ReleaseComObject(dialog);
            }
        }
    }
}
