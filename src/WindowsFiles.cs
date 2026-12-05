using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CopieSure
{
    internal static class WindowsFiles
    {
        public static string ExtendedPath(string path)
        {
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            return path.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\UNC\" + path.Substring(2)
                : @"\\?\" + path;
        }

        public static string ResolveDirectory(string path)
        {
            const uint shareReadWriteDelete = 7;
            const uint openExisting = 3;
            const uint backupSemantics = 0x02000000;
            using (var handle = CreateFile(ExtendedPath(path), 0, shareReadWriteDelete, IntPtr.Zero,
                openExisting, backupSemantics, IntPtr.Zero))
            {
                if (handle.IsInvalid) ThrowLastFileError();
                var name = new StringBuilder(512);
                uint length = GetFinalPathNameByHandle(handle, name, (uint)name.Capacity, 0);
                if (length >= name.Capacity)
                {
                    name.EnsureCapacity(checked((int)length + 1));
                    length = GetFinalPathNameByHandle(handle, name, (uint)name.Capacity, 0);
                }

                // Some network providers cannot return an expanded path for every component.
                return length == 0 ? ExtendedPath(path) : name.ToString();
            }
        }

        public static FileStream OpenRead(string path)
        {
            // The comparison supplies its own buffers. Share-read also excludes concurrent writers.
            return new FileStream(ExtendedPath(path), FileMode.Open, FileAccess.Read, FileShare.Read,
                1, FileOptions.SequentialScan);
        }

        public static unsafe bool BlocksEqual(byte[] left, byte[] right, int count)
        {
            fixed (byte* leftBytes = left, rightBytes = right)
                return CompareMemory(leftBytes, rightBytes, (UIntPtr)count) == 0;
        }

        private static void ThrowLastFileError()
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            throw new IOException(error.Message, error);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode,
            IntPtr securityAttributes, uint creationDisposition, uint flags, IntPtr templateFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path,
            uint capacity, uint flags);

        [DllImport("ucrtbase.dll", EntryPoint = "memcmp", CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe int CompareMemory(byte* left, byte* right, UIntPtr count);
    }
}
