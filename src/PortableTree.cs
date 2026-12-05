using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Native = CopieSure.PortableInterop;

namespace CopieSure
{
    internal sealed class PortableDeviceInfo
    {
        public readonly string Id, Name;
        public PortableDeviceInfo(string id, string name) { Id = id; Name = name; }
    }

    internal sealed class PortableFolder
    {
        public readonly PortableDeviceInfo Device;
        public readonly string[] Segments;

        public PortableFolder(PortableDeviceInfo device, params string[] segments)
        {
            Device = device;
            Segments = segments;
        }

        public string DisplayPath { get { return Device.Name + (Segments.Length == 0 ? "" : " › " + string.Join(" › ", Segments)); } }
    }

    internal sealed class PortableTree : FileTree
    {
        private readonly PortableFolder folder;
        private readonly PortableSession session;
        private readonly HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);

        public PortableTree(PortableFolder folder, bool readDates, CancellationToken cancellation)
        {
            this.folder = folder;
            session = new PortableSession(folder.Device.Id, readDates);
            try { Root = session.Resolve(folder.Segments, cancellation); }
            catch { session.Dispose(); throw; }
        }

        public override bool HasPortableDates { get { return true; } }

        public override IEnumerable<TreeEntry> ReadDirectory(string id, CancellationToken cancellation)
        {
            if (!visited.Add(id)) throw new IOException("Ce dossier USB a déjà été rencontré dans l’arborescence.");
            return session.ReadDirectory(id, cancellation);
        }

        public override Stream OpenRead(TreeEntry entry) { return session.OpenRead(entry.Id); }

        public override bool Overlaps(FileTree other)
        {
            var portable = other as PortableTree;
            if (portable == null || !string.Equals(folder.Device.Id, portable.folder.Device.Id, StringComparison.OrdinalIgnoreCase))
                return false;
            int shared = Math.Min(folder.Segments.Length, portable.folder.Segments.Length);
            for (int index = 0; index < shared; index++)
                if (!string.Equals(folder.Segments[index], portable.folder.Segments[index], StringComparison.Ordinal)) return false;
            return true;
        }

        public override void Dispose() { session.Dispose(); }
    }

    internal sealed class PortableSession : IDisposable
    {
        private const string DeviceRoot = "DEVICE";
        private static readonly Guid ObjectProperties = new Guid("ef6b490d-5cd8-437a-affc-da8b60ee4a3c");
        private static readonly Native.Key Name = new Native.Key(ObjectProperties, 4);
        private static readonly Native.Key ContentType = new Native.Key(ObjectProperties, 7);
        private static readonly Native.Key Size = new Native.Key(ObjectProperties, 11);
        private static readonly Native.Key OriginalName = new Native.Key(ObjectProperties, 12);
        private static readonly Native.Key Created = new Native.Key(ObjectProperties, 18);
        private static readonly Native.Key Modified = new Native.Key(ObjectProperties, 19);
        private static readonly Native.Key Category = new Native.Key("8f052d93-abca-4fc5-a5ac-b01df4dbe598", 2);
        private static readonly Guid FolderContent = new Guid("27e2e392-a111-48e0-ab0c-e17705a05f85");
        private static readonly Guid Functional = new Guid("99ed0160-17ff-4c44-9d98-1d7a6f941921");
        private static readonly Guid Storage = new Guid("23f05bbc-15de-4c2a-a55b-a9af5ce412ef");
        private static readonly char[] Separators = { '\\', '/' };
        private Native.IDevice device;
        private Native.IContent content;
        private Native.IProperties properties;
        private Native.IResources resources;
        private Native.IKeys browseKeys, entryKeys;
        private readonly bool readDates;

        public PortableSession(string deviceId, bool readDates)
        {
            this.readDates = readDates;
            try
            {
                device = (Native.IDevice)new Native.DeviceFreeThreaded();
                OpenDevice(device, deviceId);
                device.Content(out content);
                content.Properties(out properties);
                browseKeys = CreateKeys(false, false);
            }
            catch { Dispose(); throw; }
        }

        private static void OpenDevice(Native.IDevice device, string id)
        {
            var client = (Native.IValues)new Native.Values();
            try
            {
                var name = new Native.Key("204d9f0c-2292-4080-9f42-40664e70f859", 2);
                client.SetStringValue(ref name, "Copie Sûre");
                var access = new Native.Key(name.Format, 9);
                var readOnly = new Native.Variant { Type = 19, Data = new Native.VariantData { UInt32 = 0x80000000 } };
                client.SetValue(ref access, ref readOnly);
                device.Open(id, client);
            }
            finally { Native.Release(client); }
        }

        public static unsafe List<PortableDeviceInfo> ListDevices()
        {
            var manager = (Native.IManager)new Native.DeviceManager();
            try
            {
                manager.RefreshDeviceList();
                uint count = 0;
                Marshal.ThrowExceptionForHR(manager.GetDevices(IntPtr.Zero, ref count));
                var devices = new List<PortableDeviceInfo>();
                if (count == 0) return devices;
                var ids = new IntPtr[checked((int)count)];
                try
                {
                    int result;
                    fixed (IntPtr* buffer = ids) result = manager.GetDevices((IntPtr)buffer, ref count);
                    Marshal.ThrowExceptionForHR(result);
                    for (int index = 0; index < ids.Length && index < count; index++)
                    {
                        if (ids[index] == IntPtr.Zero) continue;
                        string id = Marshal.PtrToStringUni(ids[index]);
                        uint nameLength = 0;
                        manager.GetDeviceFriendlyName(id, null, ref nameLength);
                        string name = "Appareil portable " + (index + 1);
                        if (nameLength > 0 && nameLength <= 32768)
                        {
                            var buffer = new StringBuilder((int)nameLength);
                            if (manager.GetDeviceFriendlyName(id, buffer, ref nameLength) >= 0 && buffer.Length > 0)
                                name = buffer.ToString();
                        }
                        devices.Add(new PortableDeviceInfo(id, name));
                    }
                }
                finally { foreach (var id in ids) Marshal.FreeCoTaskMem(id); }
                return devices;
            }
            finally { Native.Release(manager); }
        }

        private static Native.IKeys CreateKeys(bool files, bool dates)
        {
            var collection = (Native.IKeys)new Native.Keys();
            try
            {
                var keys = new List<Native.Key> { Name, OriginalName, ContentType, Category };
                if (files) keys.Add(Size);
                if (dates) { keys.Add(Created); keys.Add(Modified); }
                foreach (var key in keys) { var value = key; collection.Add(ref value); }
                return collection;
            }
            catch { Native.Release(collection); throw; }
        }

        public string Resolve(string[] segments, CancellationToken cancellation)
        {
            string current = DeviceRoot;
            foreach (string segment in segments)
            {
                string match = null;
                foreach (var entry in ReadChildren(current, true, cancellation))
                {
                    if (!string.Equals(entry.Name, segment, StringComparison.Ordinal)) continue;
                    if (match != null) throw new IOException("Plusieurs dossiers USB portent le nom « " + segment + " ».");
                    match = entry.Id;
                }
                if (match == null) throw new IOException("Dossier USB introuvable : " + segment + ". Vérifiez que le téléphone est déverrouillé.");
                current = match;
            }
            return current;
        }

        public IEnumerable<TreeEntry> ReadDirectory(string id, CancellationToken cancellation)
        {
            return ReadChildren(id, false, cancellation);
        }

        public IEnumerable<TreeEntry> ReadFolders(string id, CancellationToken cancellation)
        {
            return ReadChildren(id, true, cancellation);
        }

        private IEnumerable<TreeEntry> ReadChildren(string id, bool foldersOnly, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!foldersOnly && entryKeys == null) entryKeys = CreateKeys(true, readDates);
            Native.IObjectIds enumeration;
            content.EnumObjects(0, id, null, out enumeration);
            var ids = new IntPtr[32];
            try
            {
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    uint fetched = ReadIds(enumeration, ids);
                    for (int index = 0; index < fetched; index++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        string child = Marshal.PtrToStringUni(ids[index]);
                        if (string.IsNullOrEmpty(child) || child == id)
                            throw new IOException("Le périphérique USB a renvoyé un identifiant de fichier invalide.");
                        var entry = ReadEntry(child, foldersOnly);
                        if (entry != null) yield return entry;
                    }
                    foreach (var pointer in ids) Marshal.FreeCoTaskMem(pointer);
                    Array.Clear(ids, 0, ids.Length);
                    if (fetched < ids.Length) break;
                }
            }
            finally
            {
                foreach (var pointer in ids) Marshal.FreeCoTaskMem(pointer);
                Native.Release(enumeration);
            }
        }

        private static unsafe uint ReadIds(Native.IObjectIds enumeration, IntPtr[] ids)
        {
            uint fetched;
            fixed (IntPtr* buffer = ids)
                Marshal.ThrowExceptionForHR(enumeration.Next((uint)ids.Length, (IntPtr)buffer, out fetched));
            if (fetched > ids.Length) throw new IOException("Réponse USB invalide.");
            return fetched;
        }

        private TreeEntry ReadEntry(string id, bool foldersOnly)
        {
            Native.IValues values;
            properties.GetValues(id, foldersOnly ? browseKeys : entryKeys, out values);
            try
            {
                Guid type = ReadGuid(values, ContentType);
                if (type == Guid.Empty) throw new IOException("Le type d’une entrée USB n’a pas pu être déterminé.");
                if (type == Functional && ReadGuid(values, Category) != Storage) return null;
                bool directory = type == FolderContent || type == Functional;
                if (foldersOnly && !directory) return null;
                string name = ReadText(values, OriginalName) ?? ReadText(values, Name);
                if (string.IsNullOrEmpty(name) || name == "." || name == ".." || name.IndexOfAny(Separators) >= 0)
                    throw new IOException("Le nom d’une entrée USB n’a pas pu être déterminé.");

                return new TreeEntry
                {
                    Id = id,
                    Name = name,
                    IsDirectory = directory,
                    Size = directory ? null : ReadSize(values),
                    Created = !directory && readDates ? ReadDate(values, Created) : null,
                    Modified = !directory && readDates ? ReadDate(values, Modified) : null
                };
            }
            finally { Native.Release(values); }
        }

        private static string ReadText(Native.IValues values, Native.Key key)
        {
            Native.Variant value;
            int result = values.GetValue(ref key, out value);
            try
            {
                if (result >= 0 && value.Type == 31 && value.Data.Pointer != IntPtr.Zero)
                {
                    string text = Marshal.PtrToStringUni(value.Data.Pointer);
                    return string.IsNullOrEmpty(text) ? null : text;
                }
                return null;
            }
            finally { Native.PropVariantClear(ref value); }
        }

        private static Guid ReadGuid(Native.IValues values, Native.Key key)
        {
            Native.Variant value;
            int result = values.GetValue(ref key, out value);
            try
            {
                return result >= 0 && value.Type == 72 && value.Data.Pointer != IntPtr.Zero
                    ? (Guid)Marshal.PtrToStructure(value.Data.Pointer, typeof(Guid)) : Guid.Empty;
            }
            finally { Native.PropVariantClear(ref value); }
        }

        private static long? ReadSize(Native.IValues values)
        {
            var key = Size;
            Native.Variant value;
            int result = values.GetValue(ref key, out value);
            try
            {
                if (result < 0) return null;
                if (value.Type == 21 && value.Data.UInt64 <= long.MaxValue) return (long)value.Data.UInt64;
                return value.Type == 19 ? (long?)value.Data.UInt32 : null;
            }
            finally { Native.PropVariantClear(ref value); }
        }

        private static DateTime? ReadDate(Native.IValues values, Native.Key key)
        {
            Native.Variant value;
            int result = values.GetValue(ref key, out value);
            try { return result >= 0 ? DecodeDate(value) : null; }
            finally { Native.PropVariantClear(ref value); }
        }

        internal static DateTime? DecodeDate(Native.Variant value)
        {
            try
            {
                if (value.Type == 7 && value.Data.OleDate != 0) return DateTime.FromOADate(value.Data.OleDate);
                if (value.Type == 64 && value.Data.UInt64 != 0)
                    return DateTime.FromFileTimeUtc(checked((long)value.Data.UInt64));
            }
            catch (ArgumentException) { }
            catch (OverflowException) { }
            return null;
        }

        public Stream OpenRead(string id)
        {
            if (resources == null) content.Transfer(out resources);
            Native.IReadStream stream;
            var key = new Native.Key("e81e79be-34f0-41bf-b53f-f1a06ae87842", 0);
            uint optimalSize = 0;
            resources.GetStream(id, ref key, 0, ref optimalSize, out stream);
            return new PortableReadStream(stream, optimalSize);
        }

        public void Dispose()
        {
            if (device == null) return;
            Native.Release(resources);
            Native.Release(entryKeys);
            Native.Release(browseKeys);
            Native.Release(properties);
            Native.Release(content);
            device.Close();
            Native.Release(device);
            device = null;
        }
    }

    internal sealed class PortableReadStream : Stream
    {
        private Native.IReadStream stream;
        private readonly int maxRead;

        public PortableReadStream(Native.IReadStream stream, uint preferredSize)
        {
            this.stream = stream;
            maxRead = preferredSize == 0 ? 65536 : (int)Math.Min(preferredSize, int.MaxValue);
        }

        public override bool CanRead { get { return stream != null; } }
        public override bool CanWrite { get { return false; } }
        public override bool CanSeek { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void Flush() { }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }

        public override unsafe int Read(byte[] buffer, int offset, int count)
        {
            if (stream == null) throw new ObjectDisposedException("PortableReadStream");
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (offset < 0 || count < 0 || offset > buffer.Length - count) throw new ArgumentOutOfRangeException();
            if (count == 0) return 0;
            uint read;
            uint request = (uint)Math.Min(count, maxRead);
            fixed (byte* pointer = &buffer[offset])
                Marshal.ThrowExceptionForHR(stream.Read((IntPtr)pointer, request, out read));
            if (read > request) throw new IOException("Taille inattendue de la réponse USB.");
            return (int)read;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Native.Release(stream); stream = null; }
            base.Dispose(disposing);
        }
    }
}
