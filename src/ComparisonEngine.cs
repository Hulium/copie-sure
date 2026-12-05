using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;

namespace CopieSure
{
    internal enum Outcome { Different, Missing, Extra, Unverified, Identical }

    internal sealed class Finding
    {
        public Finding(string path, Outcome outcome, string detail, FileDates dates)
        {
            Path = path;
            Outcome = outcome;
            Detail = detail;
            Dates = dates;
        }

        public string Path { get; private set; }
        public Outcome Outcome { get; private set; }
        public string Detail { get; private set; }
        public FileDates Dates { get; private set; }
        public string DateStatus
        {
            get
            {
                if (Dates == null) return "—";
                if (Dates.Issue == (DateIssue.Different | DateIssue.Unavailable)) return "Écart et date indisponible";
                return Dates.Issue == DateIssue.Different ? "Dates différentes" : "Date indisponible";
            }
        }
        public string Status
        {
            get
            {
                switch (Outcome)
                {
                    case Outcome.Different: return "Différent";
                    case Outcome.Missing: return "Manquant";
                    case Outcome.Extra: return "En plus";
                    case Outcome.Identical: return "Identique";
                    default: return "Non vérifié";
                }
            }
        }
    }

    internal sealed class ScanProgress
    {
        public long Identical, Different, Missing, Extra, Unverified, BytesRead;
        public long DateIssues, DateDifferences, DatesUnavailable;
        public string Path;

        public long Processed { get { return Identical + Different + Missing + Extra + Unverified; } }
    }

    internal sealed class ScanResult
    {
        public List<Finding> Findings;
        public ScanProgress Progress;
        public TimeSpan Elapsed;
        public bool Cancelled;
    }

    internal sealed class ComparisonEngine
    {
        private const int BlockSize = 1024 * 1024;
        private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
        private readonly byte[] sourceBlock = new byte[BlockSize];
        private readonly byte[] copyBlock = new byte[BlockSize];
        private readonly List<Finding> findings = new List<Finding>();
        private readonly ScanProgress progress = new ScanProgress();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly CancellationToken cancellation;
        private readonly IProgress<ScanProgress> updates;
        private readonly bool compareDates;
        private long nextUpdate;

        private ComparisonEngine(bool compareDates, CancellationToken cancellation, IProgress<ScanProgress> updates)
        {
            this.compareDates = compareDates;
            this.cancellation = cancellation;
            this.updates = updates;
        }

        public static ScanResult Compare(string source, string copy, CancellationToken cancellation,
            IProgress<ScanProgress> updates)
        {
            return Compare(new FolderLocation(source), new FolderLocation(copy), false, cancellation, updates);
        }

        public static ScanResult Compare(FolderLocation source, FolderLocation copy, bool compareDates,
            CancellationToken cancellation, IProgress<ScanProgress> updates)
        {
            return new ComparisonEngine(compareDates, cancellation, updates).Run(
                () => Open(source, "source", compareDates, cancellation),
                () => Open(copy, "copié", compareDates, cancellation));
        }

        internal static ScanResult CompareTrees(FileTree source, FileTree copy, bool compareDates,
            CancellationToken cancellation)
        {
            return new ComparisonEngine(compareDates, cancellation, null).Run(() => source, () => copy);
        }

        private ScanResult Run(Func<FileTree> openSource, Func<FileTree> openCopy)
        {
            bool cancelled = false;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                using (var source = openSource())
                using (var copy = openCopy())
                {
                    if (source.Overlaps(copy))
                        throw new ArgumentException("Choisissez deux dossiers distincts qui ne sont pas imbriqués.");

                    var pending = new Stack<DirectoryPair>();
                    pending.Push(new DirectoryPair(source.Root, copy.Root, ""));
                    while (pending.Count != 0)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        CompareDirectory(source, copy, pending.Pop(), pending);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (!cancellation.IsCancellationRequested) throw;
                cancelled = true;
            }

            return new ScanResult
            {
                Findings = findings,
                Progress = Snapshot(),
                Elapsed = clock.Elapsed,
                Cancelled = cancelled
            };
        }

        private static FileTree Open(FolderLocation location, string role, bool readDates, CancellationToken cancellation)
        {
            try
            {
                cancellation.ThrowIfCancellationRequested();
                return location.Open(readDates, cancellation);
            }
            catch (Exception ex)
            {
                if (!IsFileError(ex) && !(ex is ArgumentException) && !(ex is NotSupportedException)) throw;
                string hint = location.Portable == null ? "" : " Vérifiez que le téléphone est connecté, déverrouillé et en mode Transfert de fichiers.";
                throw new IOException("Dossier " + role + " inaccessible." + hint + " " + ex.Message, ex);
            }
        }

        private void CompareDirectory(FileTree sourceTree, FileTree copyTree, DirectoryPair pair, Stack<DirectoryPair> pending)
        {
            string displayPath = pair.Path.Length == 0 ? "." : pair.Path;
            Report(displayPath);
            var source = ReadDirectory(sourceTree, pair.Source, displayPath, "Source");
            var copy = ReadDirectory(copyTree, pair.Copy, displayPath, "Copie");
            if (source == null || copy == null) return;

            // Match exact names first. A unique case-insensitive match follows Windows naming
            // behavior without conflating distinct names in case-sensitive directories.
            var unmatchedSource = new List<TreeEntry>();
            foreach (var item in source.Values)
            {
                cancellation.ThrowIfCancellationRequested();
                TreeEntry other;
                if (copy.TryGetValue(item.Name, out other))
                {
                    copy.Remove(item.Name);
                    CompareEntry(sourceTree, copyTree, item, other, pair.Path, pending);
                }
                else
                    unmatchedSource.Add(item);
            }

            if (unmatchedSource.Count != 0 && copy.Count != 0)
            {
                var copyByName = UniqueNames(copy.Values);
                var sourceByName = UniqueNames(unmatchedSource);
                foreach (var item in unmatchedSource)
                {
                    cancellation.ThrowIfCancellationRequested();
                    TreeEntry other;
                    if (sourceByName[item.Name] != null && copyByName.TryGetValue(item.Name, out other) && other != null)
                    {
                        copy.Remove(other.Name);
                        CompareEntry(sourceTree, copyTree, item, other, pair.Path, pending);
                    }
                    else
                        CompareEntry(sourceTree, copyTree, item, null, pair.Path, pending);
                }
            }
            else
            {
                foreach (var item in unmatchedSource) CompareEntry(sourceTree, copyTree, item, null, pair.Path, pending);
            }

            foreach (var item in copy.Values) CompareEntry(sourceTree, copyTree, null, item, pair.Path, pending);
        }

        private Dictionary<string, TreeEntry> ReadDirectory(FileTree tree, string path, string relative, string side)
        {
            var entries = new Dictionary<string, TreeEntry>(StringComparer.Ordinal);
            if (path == null) return entries;

            try
            {
                foreach (var item in tree.ReadDirectory(path, cancellation))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (entries.ContainsKey(item.Name))
                        throw new IOException("Plusieurs entrées portent le nom « " + item.Name + " ».");
                    entries.Add(item.Name, item);
                }

                return entries;
            }
            catch (Exception ex)
            {
                if (!IsFileError(ex)) throw;
                Add(relative, Outcome.Unverified, side + " — dossier illisible. " + ex.Message);
                return null;
            }
        }

        private Dictionary<string, TreeEntry> UniqueNames(IEnumerable<TreeEntry> items)
        {
            var unique = new Dictionary<string, TreeEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                cancellation.ThrowIfCancellationRequested();
                unique[item.Name] = unique.ContainsKey(item.Name) ? null : item;
            }

            return unique;
        }

        private void CompareEntry(FileTree sourceTree, FileTree copyTree, TreeEntry source, TreeEntry copy, string parent,
            Stack<DirectoryPair> pending)
        {
            cancellation.ThrowIfCancellationRequested();
            string name = (source ?? copy).Name;
            string relative = parent.Length == 0 ? name : parent + "\\" + name;
            Report(relative);

            if ((source != null && source.IsSkipped) || (copy != null && copy.IsSkipped))
            {
                Add(relative, Outcome.Unverified, "Lien, jonction ou fichier spécial Windows ignoré.");
                return;
            }

            bool sourceDirectory = source != null && source.IsDirectory;
            bool copyDirectory = copy != null && copy.IsDirectory;
            if (sourceDirectory || copyDirectory)
            {
                if (source != null && copy != null && sourceDirectory != copyDirectory)
                    Add(relative, Outcome.Different, "Un fichier occupe la place d’un dossier.");

                pending.Push(new DirectoryPair(sourceDirectory ? source.Id : null,
                    copyDirectory ? copy.Id : null, relative));
                return;
            }

            if (copy == null)
                Add(relative, Outcome.Missing, "Présent dans le dossier source uniquement.");
            else if (source == null)
                Add(relative, Outcome.Extra, "Présent dans le dossier copié uniquement.");
            else
                CompareFiles(sourceTree, copyTree, source, copy, relative);
        }

        private void CompareFiles(FileTree sourceTree, FileTree copyTree, TreeEntry source, TreeEntry copy, string relative)
        {
            string side = "Source";
            var dates = compareDates ? FileDates.Compare(source, copy, sourceTree.HasPortableDates || copyTree.HasPortableDates) : null;
            string difference;
            Stream left = null, right = null;
            try
            {
                long? sourceSize = source.Size;
                if (!sourceSize.HasValue)
                {
                    left = sourceTree.OpenRead(source);
                    if (left.CanSeek) sourceSize = left.Length;
                }
                side = "Copie";
                long? copySize = copy.Size;
                if (!copySize.HasValue)
                {
                    right = copyTree.OpenRead(copy);
                    if (right.CanSeek) copySize = right.Length;
                }

                // Skip opening a USB data stream when the directory already reported a different size.
                if (sourceSize.HasValue && copySize.HasValue && sourceSize != copySize)
                    difference = SizeDifference(sourceSize.Value, copySize.Value);
                else
                {
                    cancellation.ThrowIfCancellationRequested();
                    side = "Source";
                    if (left == null) left = sourceTree.OpenRead(source);
                    side = "Copie";
                    if (right == null) right = copyTree.OpenRead(copy);
                    difference = CompareContents(left, right, sourceSize, copySize, relative, ref side);
                }
            }
            catch (Exception ex)
            {
                if (!IsFileError(ex)) throw;
                Add(relative, Outcome.Unverified, side + " — " + ex.Message, dates);
                return;
            }
            finally
            {
                try { if (right != null) right.Dispose(); }
                finally { if (left != null) left.Dispose(); }
            }

            Add(relative, difference == null ? Outcome.Identical : Outcome.Different,
                difference ?? "Octets et métadonnées intégrées identiques.", dates);
        }

        private string CompareContents(Stream left, Stream right, long? sourceSize, long? copySize, string path, ref string side)
        {
            long offset = 0;
            long? expected = sourceSize ?? copySize;
            while (!expected.HasValue || offset < expected.Value)
            {
                int count = expected.HasValue ? (int)Math.Min(BlockSize, expected.Value - offset) : BlockSize;
                side = "Source";
                int sourceCount = ReadBlock(left, sourceBlock, count, sourceSize.HasValue);
                side = "Copie";
                int copyCount = ReadBlock(right, copyBlock, count, copySize.HasValue);
                int shared = Math.Min(sourceCount, copyCount);
                if (shared != 0 && !WindowsFiles.BlocksEqual(sourceBlock, copyBlock, shared))
                {
                    int index = 0;
                    while (sourceBlock[index] == copyBlock[index]) index++;
                    return "Premier écart à l’octet " + Number(offset + index + 1) + ".";
                }
                if (sourceCount != copyCount) return "Un fichier se termine après " + Number(offset + shared) + " octets.";
                if (shared < count) return null;
                offset += shared;
                Report(path);
            }

            side = "Source";
            bool sourceHasMore = HasMoreBytes(left, sourceBlock, sourceSize);
            side = "Copie";
            bool copyHasMore = HasMoreBytes(right, copyBlock, copySize);
            if (sourceHasMore || copyHasMore)
                return "Un fichier se termine après " + Number(offset) + " octets.";
            return null;
        }

        private bool HasMoreBytes(Stream stream, byte[] buffer, long? size)
        {
            if (stream.CanSeek) return false;
            bool more = ReadBlock(stream, buffer, 1, false) != 0;
            if (more && size.HasValue) throw new IOException("Le flux contient plus d’octets que la taille annoncée.");
            return more;
        }

        private int ReadBlock(Stream stream, byte[] block, int count, bool requireFull)
        {
            int position = 0;
            while (position < count)
            {
                cancellation.ThrowIfCancellationRequested();
                int read = stream.Read(block, position, count - position);
                if (read == 0)
                {
                    if (requireFull) throw new EndOfStreamException("La lecture s’est terminée avant la taille annoncée.");
                    break;
                }
                position += read;
                progress.BytesRead += read;
            }
            return position;
        }

        private void Add(string path, Outcome outcome, string detail, FileDates dates = null)
        {
            if (outcome != Outcome.Identical || dates != null) findings.Add(new Finding(path, outcome, detail, dates));
            if (dates != null)
            {
                progress.DateIssues++;
                if ((dates.Issue & DateIssue.Different) != 0) progress.DateDifferences++;
                if ((dates.Issue & DateIssue.Unavailable) != 0) progress.DatesUnavailable++;
            }
            switch (outcome)
            {
                case Outcome.Different: progress.Different++; break;
                case Outcome.Missing: progress.Missing++; break;
                case Outcome.Extra: progress.Extra++; break;
                case Outcome.Unverified: progress.Unverified++; break;
                case Outcome.Identical: progress.Identical++; break;
            }
        }

        private void Report(string path)
        {
            progress.Path = path;
            if (updates == null || clock.ElapsedMilliseconds < nextUpdate) return;
            nextUpdate = clock.ElapsedMilliseconds + 120;
            updates.Report(Snapshot());
        }

        private ScanProgress Snapshot()
        {
            return new ScanProgress
            {
                Identical = progress.Identical,
                Different = progress.Different,
                Missing = progress.Missing,
                Extra = progress.Extra,
                Unverified = progress.Unverified,
                BytesRead = progress.BytesRead,
                DateIssues = progress.DateIssues,
                DateDifferences = progress.DateDifferences,
                DatesUnavailable = progress.DatesUnavailable,
                Path = progress.Path
            };
        }

        private static bool IsFileError(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException || ex is COMException;
        }

        public static string Number(long value) { return value.ToString("N0", French); }

        private static string FormatBytes(long value) { return Number(value) + (value == 1 ? " octet" : " octets"); }

        private static string SizeDifference(long source, long copy)
        {
            return "Taille différente · " + FormatBytes(source) + " (source), " + FormatBytes(copy) + " (copie).";
        }

        private struct DirectoryPair
        {
            public readonly string Source, Copy, Path;

            public DirectoryPair(string source, string copy, string path)
            {
                Source = source;
                Copy = copy;
                Path = path;
            }
        }
    }
}
