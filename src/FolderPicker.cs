using System;
using System.IO;
using System.Runtime.InteropServices;

namespace CopieSure
{
    internal static class FolderPicker
    {
        public static string Select(IntPtr owner, string title, string existingPath)
        {
            var dialog = (IFileDialog)new FileOpenDialog();
            try
            {
                const uint pickFolders = 0x20;
                const uint forceFileSystem = 0x40;
                const uint pathMustExist = 0x800;
                uint options;
                dialog.GetOptions(out options);
                dialog.SetOptions(options | pickFolders | forceFileSystem | pathMustExist);
                dialog.SetTitle(title);
                dialog.SetOkButtonLabel("Sélectionner");
                if (Directory.Exists(existingPath)) SetInitialFolder(dialog, existingPath);

                int result = dialog.Show(owner);
                if (result == unchecked((int)0x800704C7)) return null;
                Marshal.ThrowExceptionForHR(result);

                IShellItem item;
                dialog.GetResult(out item);
                try
                {
                    IntPtr path;
                    item.GetDisplayName(0x80058000, out path); // SIGDN_FILESYSPATH
                    try { return Marshal.PtrToStringUni(path); }
                    finally { Marshal.FreeCoTaskMem(path); }
                }
                finally { Marshal.ReleaseComObject(item); }
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }

        private static void SetInitialFolder(IFileDialog dialog, string path)
        {
            var id = typeof(IShellItem).GUID;
            IShellItem item;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref id, out item) != 0) return;
            try { dialog.SetFolder(item); }
            finally { Marshal.ReleaseComObject(item); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext,
            ref Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        private class FileOpenDialog { }

        // The declarations preserve the native vtable order, including unused slots.
        [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr filters);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr handler, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem folder);
            void SetFolder(IShellItem folder);
            void GetFolder(out IShellItem folder);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName(out IntPtr name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr bindContext, ref Guid handlerId, ref Guid interfaceId, out IntPtr item);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint displayName, out IntPtr name);
        }
    }
}
