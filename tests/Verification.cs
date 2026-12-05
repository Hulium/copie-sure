using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CopieSure
{
    internal static class Verification
    {
        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                string workspace = Path.GetFullPath(args[0]);
                VerifyEngine(workspace);
                VerifyPortableComparison(workspace);
                VerifyWindowsPortableApis();
                VerifyWindow(workspace);
                Console.WriteLine("Engine and WPF checks passed.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

        private static void VerifyPortableComparison(string workspace)
        {
            var phone = new MemoryTree();
            string path = Path.Combine(workspace, "metadata-copy");
            Directory.CreateDirectory(path);
            var date = new DateTime(2024, 6, 2, 15, 16, 17, DateTimeKind.Utc);
            var photo = new byte[] { 0xff, 0xd8, 0xff, 0xe1, 0, 8, 69, 120, 105, 102, 0, 0, 0xff, 0xd9 };
            phone.Put("dates.jpg", photo, photo.Length, null, date);
            Write(path, "dates.jpg", photo);
            File.SetLastWriteTimeUtc(Path.Combine(path, "dates.jpg"), date.AddMinutes(2));

            phone.Put("transfert-court.jpg", photo.Take(6).ToArray(), photo.Length, date, date);
            Write(path, "transfert-court.jpg", photo);
            phone.Put("taille-erronee.jpg", photo, photo.Length - 1, date, date);
            Write(path, "taille-erronee.jpg", photo.Take(photo.Length - 1).ToArray());

            phone.Put("taille-inconnue.jpg", photo.Concat(new byte[] { 1 }).ToArray(), null, date, date);
            Write(path, "taille-inconnue.jpg", photo);
            phone.Put("meta-modifiees.jpg", photo, photo.Length, date, date);
            var modified = (byte[])photo.Clone();
            modified[9] ^= 1;
            Write(path, "meta-modifiees.jpg", modified);
            phone.Put("non-sauvegardee.jpg", photo, photo.Length, date, date);

            phone.Put("complete.jpg", photo, null, date, date);
            Write(path, "complete.jpg", photo);
            File.SetCreationTimeUtc(Path.Combine(path, "complete.jpg"), date.AddMilliseconds(200));
            File.SetLastWriteTimeUtc(Path.Combine(path, "complete.jpg"), date.AddMilliseconds(400));

            var result = ComparisonEngine.CompareTrees(phone, new LocalTree(path, true), true, CancellationToken.None);
            Require(result.Progress.Identical == 2 && result.Progress.Different == 2 && result.Progress.Unverified == 2 &&
                result.Progress.Missing == 1, "local copy matches portable streams using content and validates declared lengths");
            var row = result.Findings.Single(item => item.Path == "dates.jpg");
            Require(row.Outcome == Outcome.Identical && row.Dates.Issue == (DateIssue.Different | DateIssue.Unavailable),
                "unchanged content can have a differing date and an unavailable date");
            Require(row.Dates.Detail.Contains("Création") && row.Dates.Detail.Contains("Modification"), "both date details are shown");
            Require(result.Findings.All(item => item.Path != "complete.jpg"), "MTP dates compare to the second");
            Require(result.Findings.Single(item => item.Path == "meta-modifiees.jpg").Detail.Contains("octet 10"),
                "a changed embedded metadata byte is detected");
            Require(result.Findings.Single(item => item.Path == "transfert-court.jpg").Detail.StartsWith("Source"),
                "a short device transfer is not presented as a damaged backup");
            var wallClock = new TreeEntry { Created = DateTime.SpecifyKind(date.ToLocalTime(), DateTimeKind.Unspecified), Modified = date };
            var utc = new TreeEntry { Created = date, Modified = date };
            Require(FileDates.Compare(wallClock, utc, true) == null, "unzoned device times compare as the PC's local clock");
        }

        private static void VerifyWindowsPortableApis()
        {
            Console.WriteLine("Windows Portable Devices detected: {0}.", PortableSession.ListDevices().Count);
            var values = (PortableInterop.IValues)new PortableInterop.Values();
            var keys = (PortableInterop.IKeys)new PortableInterop.Keys();
            var key = new PortableInterop.Key(Guid.NewGuid(), 3);
            try
            {
                keys.Add(ref key);
                uint count;
                keys.GetCount(out count);
                Require(count == 1, "WPD key collection COM binding");
                var testDate = new DateTime(2024, 4, 19, 12, 45, 50);
                var input = new PortableInterop.Variant { Type = 7, Data = new PortableInterop.VariantData { OleDate = testDate.ToOADate() } };
                values.SetValue(ref key, ref input);
                PortableInterop.Variant output;
                Marshal.ThrowExceptionForHR(values.GetValue(ref key, out output));
                try { Require(PortableSession.DecodeDate(output) == testDate, "WPD COM VARIANT read and OLE date conversion"); }
                finally { PortableInterop.PropVariantClear(ref output); }
            }
            finally { PortableInterop.Release(keys); PortableInterop.Release(values); }

            var payload = Enumerable.Range(1, 50).Select(value => (byte)value).ToArray();
            var buffer = new byte[55];
            using (var stream = new PortableReadStream(SHCreateMemStream(payload, (uint)payload.Length), 17))
            {
                Require(stream.Read(buffer, 5, 50) == 17 && buffer[4] == 0 && buffer[5] == 1 && buffer[21] == 17,
                    "native IStream reads into the correct offset and uses the preferred block size");
                Require(stream.Read(buffer, 22, 33) == 17 && stream.Read(buffer, 39, 16) == 16 && stream.Read(buffer, 0, 1) == 0,
                    "native IStream returns partial reads and EOF correctly");
            }
        }

        [DllImport("shlwapi.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Interface)]
        private static extern PortableInterop.IReadStream SHCreateMemStream(byte[] data, uint length);

        private static void VerifyEngine(string workspace)
        {
            string source = Path.Combine(workspace, "source");
            string copy = Path.Combine(workspace, "copy");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(copy);
            Write(source, "vide.txt", new byte[0]);
            Write(copy, "vide.txt", new byte[0]);
            Write(source, "Documents\\Récapitulatif.txt", new byte[] { 1, 2, 3 });
            Write(copy, "Documents\\récapitulatif.txt", new byte[] { 1, 2, 3 });
            Write(source, "Documents\\perdu.txt", new byte[] { 1 });
            Write(copy, "Annexes\\en-plus.txt", new byte[] { 3 });
            Write(source, "Photos\\tronqué.bin", new byte[] { 8, 8 });
            Write(copy, "Photos\\tronqué.bin", new byte[] { 8 });
            Write(source, "Conflit", new byte[] { 1 });
            Write(copy, "Conflit\\en-plus.txt", new byte[] { 1 });

            var data = new byte[1024 * 1024 + 17];
            new Random(23).NextBytes(data);
            Write(source, "Images\\endommagé.bin", data);
            data[data.Length - 1] ^= 1;
            Write(copy, "Images\\endommagé.bin", data);
            var timestamp = DateTime.UtcNow.AddMinutes(-2);
            File.SetLastWriteTimeUtc(Path.Combine(source, "Images\\endommagé.bin"), timestamp);
            File.SetLastWriteTimeUtc(Path.Combine(copy, "Images\\endommagé.bin"), timestamp);
            Write(source, "Archives\\verrouillé.txt", new byte[] { 5 });
            Write(copy, "Archives\\verrouillé.txt", new byte[] { 5 });

            string longDirectory = string.Join("\\", Enumerable.Repeat(new string('f', 45), 6));
            Write(source, longDirectory + "\\identique.txt", new byte[] { 6, 8 });
            Write(copy, longDirectory + "\\identique.txt", new byte[] { 6, 8 });

            ScanResult result;
            using (var locked = File.Open(Path.Combine(copy, "Archives\\verrouillé.txt"), FileMode.Open,
                FileAccess.ReadWrite, FileShare.None))
                result = ComparisonEngine.Compare(source, copy, CancellationToken.None, null);

            Require(result.Progress.Identical == 3, "three identical files, including long and case-insensitive paths");
            Require(result.Progress.Different == 3, "three differences: length, content, and type");
            Require(result.Progress.Missing == 1 && result.Progress.Extra == 2, "missing and extra files within subdirectories");
            Require(result.Progress.Unverified == 1, "locked file is unverifiable");
            Require(result.Findings.Single(item => item.Path.EndsWith("endommagé.bin")).Detail.Contains(
                ComparisonEngine.Number(data.Length)), "one-based byte offset past the first 1 MiB block");
            Require(result.Findings.Single(item => item.Outcome == Outcome.Unverified).Detail.StartsWith("Copie"),
                "the unreadable side is identified");
            Require(result.Progress.BytesRead == 2L * data.Length + 10, "only equal-length, readable files consume read buffers");
            Require(File.GetLastWriteTimeUtc(Path.Combine(copy, "Images\\endommagé.bin")) == timestamp, "read-only comparison");

            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                result = ComparisonEngine.Compare(source, copy, cancellation.Token, null);
                Require(result.Cancelled && result.Progress.Processed == 0, "cancellation yields a partial result");
            }

            try
            {
                ComparisonEngine.Compare(source, Path.Combine(source, "Documents"), CancellationToken.None, null);
                throw new InvalidOperationException("Nested folders were accepted.");
            }
            catch (ArgumentException) { }

            string links = Path.Combine(workspace, "link-source");
            string linkCopy = Path.Combine(workspace, "link-copy");
            if (Directory.Exists(Path.Combine(links, "alias")) && Directory.Exists(linkCopy))
            {
                result = ComparisonEngine.Compare(links, linkCopy, CancellationToken.None, null);
                Require(result.Progress.Unverified == 1 && result.Progress.Processed == 1, "junction is reported without traversal");
                try
                {
                    ComparisonEngine.Compare(links, Path.Combine(links, "alias"), CancellationToken.None, null);
                    throw new InvalidOperationException("A junction alias of the source was accepted.");
                }
                catch (ArgumentException) { }
            }

            string speedSource = Path.Combine(workspace, "speed-source");
            string speedCopy = Path.Combine(workspace, "speed-copy");
            Directory.CreateDirectory(speedSource);
            Directory.CreateDirectory(speedCopy);
            string speedPath = Path.Combine(speedSource, "large.bin");
            using (var stream = File.Create(speedPath))
                for (int index = 0; index < 256; index++) stream.Write(data, 0, 1024 * 1024);
            File.Copy(speedPath, Path.Combine(speedCopy, "large.bin"));
            var duration = Stopwatch.StartNew();
            result = ComparisonEngine.Compare(speedSource, speedCopy, CancellationToken.None, null);
            Require(result.Progress.Identical == 1 && result.Progress.BytesRead == 512L * 1024 * 1024, "512 MiB read");
            Console.WriteLine("Local warm-cache check: {0:0.00} s for 512 MiB of reads.", duration.Elapsed.TotalSeconds);
            VerifyInFlightCancellation(workspace);
        }

        private static void VerifyInFlightCancellation(string workspace)
        {
            string source = Path.Combine(workspace, "speed-source");
            string copy = Path.Combine(workspace, "speed-copy");
            using (var cancellation = new CancellationTokenSource())
            {
                var result = ComparisonEngine.Compare(source, copy, cancellation.Token,
                    new CancelOnProgress(cancellation));
                Require(result.Cancelled && result.Progress.Identical == 0, "active comparison stops without reporting a completed file");
            }
        }

        private static void VerifyWindow(string workspace)
        {
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var window = new MainWindow().Window;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -2000;
            window.Top = 0;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Loaded += async delegate
            {
                try
                {
                    await window.Dispatcher.InvokeAsync(delegate { }, DispatcherPriority.ApplicationIdle);
                    Button start = (Button)window.FindName("Start");
                    Require(!start.IsEnabled, "comparison stays disabled until paths are supplied");
                    Render(window, Path.Combine(workspace, "window-ready.png"));

                    ((TextBox)window.FindName("SourcePath")).Text = Path.Combine(workspace, "source");
                    ((TextBox)window.FindName("CopyPath")).Text = Path.Combine(workspace, "copy");
                    ((CheckBox)window.FindName("CompareDates")).IsChecked = false;
                    Require(start.IsEnabled, "normal comparison button activates");
                    var peer = new ButtonAutomationPeer(start);
                    var invoke = (IInvokeProvider)peer.GetPattern(PatternInterface.Invoke);
                    invoke.Invoke();
                    var timeout = Stopwatch.StartNew();
                    var grid = (DataGrid)window.FindName("FindingsGrid");
                    while (grid.Visibility != Visibility.Visible && timeout.Elapsed < TimeSpan.FromSeconds(10))
                        await Task.Delay(20);
                    Require(grid.Items.Count == 6, "six findings are bound to the grid after a real button invocation");
                    await window.Dispatcher.InvokeAsync(delegate { }, DispatcherPriority.ApplicationIdle);
                    Require(grid.Columns[0].ActualWidth == 124 && grid.Columns[2].ActualWidth > 200,
                        "all result columns are laid out across the available width");
                    Render(window, Path.Combine(workspace, "window-results.png"));

                    var filter = (ComboBox)window.FindName("Filter");
                    filter.SelectedIndex = 2;
                    Require(grid.Items.Count == 1, "missing filter shows one entry");
                    filter.SelectedIndex = 4;
                    Require(grid.Visibility == Visibility.Collapsed, "zero-result filter shows the empty state");
                    filter.SelectedIndex = 0;
                    Require(grid.Visibility == Visibility.Visible && grid.Items.Count == 6, "clearing the filter restores the list");

                    window.Width = window.MinWidth;
                    window.Height = window.MinHeight;
                    await window.Dispatcher.InvokeAsync(delegate { }, DispatcherPriority.ApplicationIdle);
                    Render(window, Path.Combine(workspace, "window-compact.png"));
                    ((TextBox)window.FindName("SourcePath")).AppendText("\\");
                    Require(grid.ItemsSource == null && !filter.IsEnabled, "editing a path clears old results");

                    ((CheckBox)window.FindName("CompareDates")).IsChecked = true;
                    var editedDate = new DateTime(2024, 7, 18, 19, 20, 21, DateTimeKind.Utc);
                    File.SetLastWriteTimeUtc(Path.Combine(workspace, "copy", "vide.txt"), editedDate);
                    invoke.Invoke();
                    timeout.Restart();
                    while (grid.Visibility != Visibility.Visible && timeout.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(20);
                    filter.SelectedIndex = 5;
                    Require(grid.Items.Cast<Finding>().Any(row => row.Outcome == Outcome.Identical && row.Path == "vide.txt"),
                        "date filter shows an identical file with changed dates");
                    grid.SelectedItem = grid.Items.Cast<Finding>().First(row => row.Path == "vide.txt");
                    await window.Dispatcher.InvokeAsync(delegate { }, DispatcherPriority.ApplicationIdle);
                    Render(window, Path.Combine(workspace, "window-dates.png"));
                    await VerifyPortableWindow(window, workspace);
                }
                catch (Exception error) { application.Properties["verificationError"] = error; }
                finally { window.Close(); application.Shutdown(); }
            };
            application.Run(window);
            var failure = application.Properties["verificationError"] as Exception;
            if (failure != null) throw failure;
        }

        private static async Task VerifyPortableWindow(Window owner, string workspace)
        {
            var type = typeof(PortablePicker);
            var picker = Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic, null,
                new object[] { owner, "Test USB" }, null);
            var dialog = (Window)type.GetField("window", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(picker);
            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
            dialog.Left = -2000;
            dialog.Top = 0;
            dialog.ShowActivated = false;
            dialog.Show();
            try
            {
                var refresh = (Button)dialog.FindName("Refresh");
                var message = (TextBlock)dialog.FindName("Message");
                var timeout = Stopwatch.StartNew();
                while ((!refresh.IsEnabled || string.IsNullOrEmpty(message.Text)) && timeout.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                Require(refresh.IsEnabled && (message.Text.StartsWith("Aucun appareil") || message.Text.StartsWith("Ouvrez")),
                    "portable picker displays the actual Windows listing or the empty state");
                Require(!((Button)dialog.FindName("ChooseFolder")).IsEnabled, "no storage folder is selected by default");
                Render(dialog, Path.Combine(workspace, "window-usb.png"));
            }
            finally { dialog.Close(); }
        }

        private static void Render(Window window, string output)
        {
            window.UpdateLayout();
            var content = (UIElement)window.Content;
            var bitmap = new RenderTargetBitmap((int)content.RenderSize.Width, (int)content.RenderSize.Height,
                96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(output)) encoder.Save(file);
        }

        private static void Write(string root, string name, byte[] bytes)
        {
            string path = WindowsFiles.ExtendedPath(Path.Combine(root, name));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, bytes);
        }

        private static void Require(bool expected, string description)
        {
            if (!expected) throw new InvalidOperationException("Verification failed: " + description);
        }

        private sealed class CancelOnProgress : IProgress<ScanProgress>
        {
            private readonly CancellationTokenSource cancellation;
            public CancelOnProgress(CancellationTokenSource cancellation) { this.cancellation = cancellation; }
            public void Report(ScanProgress state) { cancellation.Cancel(); }
        }

        private sealed class MemoryTree : FileTree
        {
            private readonly Dictionary<string, byte[]> files = new Dictionary<string, byte[]>();
            private readonly List<TreeEntry> entries = new List<TreeEntry>();
            public MemoryTree() { Root = "test-mtp-root"; }
            public override bool HasPortableDates { get { return true; } }
            public override bool Overlaps(FileTree other) { return this == other; }
            public override IEnumerable<TreeEntry> ReadDirectory(string id, CancellationToken cancellation) { return entries; }
            public override Stream OpenRead(TreeEntry entry) { return new ChunkedStream(files[entry.Id]); }

            public void Put(string name, byte[] bytes, long? size, DateTime? creation, DateTime? modified)
            {
                entries.Add(new TreeEntry { Id = name, Name = name, Size = size, Created = creation, Modified = modified });
                files.Add(name, bytes);
            }
        }

        private sealed class ChunkedStream : MemoryStream
        {
            public ChunkedStream(byte[] data) : base(data, false) { }
            public override bool CanSeek { get { return false; } }
            public override int Read(byte[] buffer, int offset, int count) { return base.Read(buffer, offset, Math.Min(count, 7)); }
        }
    }
}
