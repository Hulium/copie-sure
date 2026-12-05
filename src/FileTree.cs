using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace CopieSure
{
    internal sealed class TreeEntry
    {
        public string Id, Name;
        public bool IsDirectory, IsSkipped;
        public long? Size;
        public DateTime? Created, Modified;
    }

    internal sealed class FolderLocation
    {
        public readonly string Path;
        public readonly PortableFolder Portable;

        public FolderLocation(string path) { Path = path; }
        public FolderLocation(PortableFolder portable) { Portable = portable; }

        public FileTree Open(bool readDates, CancellationToken cancellation)
        {
            return Portable == null ? (FileTree)new LocalTree(Path, readDates) :
                new PortableTree(Portable, readDates, cancellation);
        }
    }

    internal abstract class FileTree : IDisposable
    {
        public string Root { get; protected set; }
        public abstract bool HasPortableDates { get; }
        public abstract IEnumerable<TreeEntry> ReadDirectory(string id, CancellationToken cancellation);
        public abstract Stream OpenRead(TreeEntry entry);
        public abstract bool Overlaps(FileTree other);
        public virtual void Dispose() { }
    }

    internal sealed class LocalTree : FileTree
    {
        private readonly bool readDates;

        public LocalTree(string path, bool readDates)
        {
            string full = Path.GetFullPath(path);
            if ((File.GetAttributes(WindowsFiles.ExtendedPath(full)) & FileAttributes.Directory) == 0)
                throw new IOException("Le chemin désigne un fichier.");
            Root = WindowsFiles.ResolveDirectory(full);
            this.readDates = readDates;
        }

        public override bool HasPortableDates { get { return false; } }

        public override IEnumerable<TreeEntry> ReadDirectory(string id, CancellationToken cancellation)
        {
            foreach (var item in new DirectoryInfo(id).EnumerateFileSystemInfos())
            {
                cancellation.ThrowIfCancellationRequested();
                var entry = new TreeEntry
                {
                    Id = item.FullName,
                    Name = item.Name,
                    IsDirectory = item is DirectoryInfo,
                    IsSkipped = (item.Attributes & FileAttributes.ReparsePoint) != 0
                };
                if (readDates && !entry.IsDirectory && !entry.IsSkipped)
                {
                    entry.Created = ValidFileDate(item.CreationTimeUtc);
                    entry.Modified = ValidFileDate(item.LastWriteTimeUtc);
                }
                yield return entry;
            }
        }

        private static DateTime? ValidFileDate(DateTime value)
        {
            return value == DateTime.FromFileTimeUtc(0) ? (DateTime?)null : value;
        }

        public override Stream OpenRead(TreeEntry entry) { return WindowsFiles.OpenRead(entry.Id); }

        public override bool Overlaps(FileTree other)
        {
            if (!(other is LocalTree)) return false;
            string left = Root.TrimEnd('\\') + "\\";
            string right = other.Root.TrimEnd('\\') + "\\";
            return left.StartsWith(right, StringComparison.OrdinalIgnoreCase) ||
                right.StartsWith(left, StringComparison.OrdinalIgnoreCase);
        }
    }
}
