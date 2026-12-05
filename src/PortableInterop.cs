using System;
using System.Runtime.InteropServices;
using System.Text;

namespace CopieSure
{
    // The interfaces retain the Windows SDK vtable order through the last member we use.
    internal static class PortableInterop
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Key
        {
            public Guid Format;
            public uint Id;

            public Key(string format, uint id) : this(new Guid(format), id) { }
            public Key(Guid format, uint id) { Format = format; Id = id; }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Variant
        {
            public ushort Type, Reserved1, Reserved2, Reserved3;
            public VariantData Data;
        }

        [StructLayout(LayoutKind.Explicit)]
        internal struct VariantData
        {
            [FieldOffset(0)] public IntPtr Pointer;
            [FieldOffset(0)] public uint UInt32;
            [FieldOffset(0)] public ulong UInt64;
            [FieldOffset(0)] public double OleDate;
            [FieldOffset(0)] public CountedPointer ArrayLayout;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct CountedPointer { public uint Count; public IntPtr Pointer; }

        [ComImport, Guid("0af10cec-2ecd-4b92-9581-34f6ae0637f3")]
        internal class DeviceManager { }

        [ComImport, Guid("f7c0039a-4762-488a-b4b3-760ef9a1ba9b")]
        internal class DeviceFreeThreaded { }

        [ComImport, Guid("0c15d503-d017-47ce-9016-7b3f978721cc")]
        internal class Values { }

        [ComImport, Guid("de2d022d-2480-43be-97f0-d1fa2cf98f4f")]
        internal class Keys { }

        [ComImport, Guid("a1567595-4c2f-4574-a6fa-ecef917b9a40"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IManager
        {
            [PreserveSig] int GetDevices(IntPtr ids, ref uint count);
            void RefreshDeviceList();
            [PreserveSig] int GetDeviceFriendlyName([MarshalAs(UnmanagedType.LPWStr)] string id,
                [MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, ref uint count);
        }

        [ComImport, Guid("625e2df8-6392-4cf0-9ad1-3cfa5f17775c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IDevice
        {
            void Open([MarshalAs(UnmanagedType.LPWStr)] string id, IValues options);
            void SendCommand(uint flags, IValues parameters, out IValues results);
            void Content(out IContent content);
            void Capabilities(out IntPtr capabilities);
            void Cancel();
            [PreserveSig] int Close();
        }

        [ComImport, Guid("6a96ed84-7c73-4480-9938-bf5af477d426"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IContent
        {
            void EnumObjects(uint flags, [MarshalAs(UnmanagedType.LPWStr)] string parent, IValues filter, out IObjectIds ids);
            void Properties(out IProperties properties);
            void Transfer(out IResources resources);
        }

        [ComImport, Guid("10ece955-cf41-4728-bfa0-41eedf1bbf19"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IObjectIds
        {
            [PreserveSig] int Next(uint count, IntPtr ids, out uint fetched);
        }

        [ComImport, Guid("7f6d695c-03df-4439-a809-59266beee3a6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IProperties
        {
            void GetSupportedProperties([MarshalAs(UnmanagedType.LPWStr)] string id, out IKeys keys);
            void GetPropertyAttributes([MarshalAs(UnmanagedType.LPWStr)] string id, ref Key key, out IValues attributes);
            void GetValues([MarshalAs(UnmanagedType.LPWStr)] string id, IKeys keys, out IValues values);
        }

        [ComImport, Guid("fd8878ac-d841-4d17-891c-e6829cdb6934"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IResources
        {
            void GetSupportedResources([MarshalAs(UnmanagedType.LPWStr)] string id, out IKeys keys);
            void GetResourceAttributes([MarshalAs(UnmanagedType.LPWStr)] string id, ref Key key, out IValues attributes);
            void GetStream([MarshalAs(UnmanagedType.LPWStr)] string id, ref Key key, uint mode, ref uint bufferSize,
                out IReadStream stream);
        }

        [ComImport, Guid("0000000c-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IReadStream
        {
            [PreserveSig] int Read(IntPtr buffer, uint count, out uint read);
        }

        [ComImport, Guid("6848f6f2-3155-4f86-b6f5-263eeeab3143"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IValues
        {
            void GetCount(out uint count);
            void GetAt(uint index, out Key key, out Variant value);
            void SetValue(ref Key key, ref Variant value);
            [PreserveSig] int GetValue(ref Key key, out Variant value);
            void SetStringValue(ref Key key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        }

        [ComImport, Guid("dada2357-e0ad-492e-98db-dd61c53ba353"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IKeys
        {
            void GetCount(out uint count);
            void GetAt(uint index, out Key key);
            void Add(ref Key key);
        }

        [DllImport("ole32.dll")]
        internal static extern int PropVariantClear(ref Variant value);

        internal static void Release(object value)
        {
            if (value != null) Marshal.ReleaseComObject(value);
        }
    }
}
