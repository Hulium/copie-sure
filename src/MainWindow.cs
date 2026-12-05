using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyTitle("Copie Sûre")]
[assembly: AssemblyDescription("Vérification d’intégrité des copies de fichiers")]
[assembly: AssemblyProduct("Copie Sûre")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace CopieSure
{
    internal static class Program
    {
        [STAThread]
        public static void Main()
        {
            var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            application.Run(new MainWindow().Window);
        }
    }

    internal sealed class MainWindow
    {
        private readonly TextBox sourcePath, copyPath;
        private readonly Button browseSource, browseCopy, start, cancel;
        private readonly Button usbSource, usbCopy;
        private readonly CheckBox compareDates;
        private readonly ComboBox filter;
        private readonly TextBlock summary, summaryDetail, emptyTitle, emptyDetail;
        private readonly TextBlock[] counts;
        private readonly ProgressBar busy;
        private readonly DataGrid grid;
        private readonly FrameworkElement emptyState;
        private readonly Dictionary<string, object> normalPalette = new Dictionary<string, object>();
        private CancellationTokenSource active;
        private ListCollectionView view;
        private bool hasComparisonState;
        private PortableFolder portableSource, portableCopy;

        public MainWindow()
        {
            using (var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("MainWindow.xaml"))
                Window = (Window)XamlReader.Load(stream);

            Window.Language = XmlLanguage.GetLanguage("fr-FR");
            sourcePath = Control<TextBox>("SourcePath");
            copyPath = Control<TextBox>("CopyPath");
            browseSource = Control<Button>("BrowseSource");
            browseCopy = Control<Button>("BrowseCopy");
            usbSource = Control<Button>("UsbSource");
            usbCopy = Control<Button>("UsbCopy");
            compareDates = Control<CheckBox>("CompareDates");
            start = Control<Button>("Start");
            cancel = Control<Button>("Cancel");
            filter = Control<ComboBox>("Filter");
            summary = Control<TextBlock>("Summary");
            summaryDetail = Control<TextBlock>("SummaryDetail");
            emptyTitle = Control<TextBlock>("EmptyTitle");
            emptyDetail = Control<TextBlock>("EmptyDetail");
            emptyState = Control<FrameworkElement>("EmptyState");
            grid = Control<DataGrid>("FindingsGrid");
            busy = Control<ProgressBar>("Busy");
            counts = new[] { Control<TextBlock>("IdenticalCount"), Control<TextBlock>("DifferentCount"),
                Control<TextBlock>("MissingCount"), Control<TextBlock>("ExtraCount"), Control<TextBlock>("UnverifiedCount"),
                Control<TextBlock>("DateCount") };

            browseSource.Click += delegate { Browse(sourcePath, "Sélectionner le dossier source"); };
            browseCopy.Click += delegate { Browse(copyPath, "Sélectionner le dossier copié"); };
            usbSource.Click += delegate { BrowsePortable(sourcePath, "Dossier source sur un appareil USB"); };
            usbCopy.Click += delegate { BrowsePortable(copyPath, "Dossier copié sur un appareil USB"); };
            compareDates.Checked += delegate { ResetResults(); };
            compareDates.Unchecked += delegate { ResetResults(); };
            sourcePath.TextChanged += PathChanged;
            copyPath.TextChanged += PathChanged;
            SetupDrop(sourcePath);
            SetupDrop(copyPath);
            start.Click += StartScan;
            cancel.Click += delegate { CancelScan(); };
            filter.SelectionChanged += delegate { ApplyFilter(); };
            Window.PreviewKeyDown += delegate(object sender, KeyEventArgs key)
            {
                if (key.Key != Key.Escape || active == null) return;
                CancelScan();
                key.Handled = true;
            };
            Window.Closed += delegate
            {
                if (active != null) active.Cancel();
                SystemParameters.StaticPropertyChanged -= SystemAppearanceChanged;
            };

            KeyboardNavigation.SetTabIndex(sourcePath, 0);
            KeyboardNavigation.SetTabIndex(browseSource, 1);
            KeyboardNavigation.SetTabIndex(usbSource, 2);
            KeyboardNavigation.SetTabIndex(copyPath, 3);
            KeyboardNavigation.SetTabIndex(browseCopy, 4);
            KeyboardNavigation.SetTabIndex(usbCopy, 5);
            KeyboardNavigation.SetTabIndex(compareDates, 6);
            FocusManager.SetFocusedElement(Window, sourcePath);
            AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
            ApplyPalette();
            SystemParameters.StaticPropertyChanged += SystemAppearanceChanged;
            UpdateStartButton();
        }

        public Window Window { get; private set; }

        private T Control<T>(string name) where T : class { return (T)Window.FindName(name); }

        private void UpdateStartButton()
        {
            start.IsEnabled = active == null && !string.IsNullOrWhiteSpace(sourcePath.Text) &&
                !string.IsNullOrWhiteSpace(copyPath.Text);
        }

        private void PathChanged(object sender, TextChangedEventArgs args)
        {
            if (sender == sourcePath && portableSource != null && sourcePath.Text != portableSource.DisplayPath) portableSource = null;
            if (sender == copyPath && portableCopy != null && copyPath.Text != portableCopy.DisplayPath) portableCopy = null;
            UpdateStartButton();
            ResetResults();
        }

        private void ResetResults()
        {
            if (active != null || !hasComparisonState) return;
            hasComparisonState = false;
            view = null;
            grid.ItemsSource = null;
            filter.SelectedIndex = 0;
            filter.IsEnabled = false;
            foreach (var count in counts) count.Text = "—";
            SetSummary("En attente d’une comparaison", "");
            SetEmpty("Aucun résultat pour l’instant", "Les écarts apparaîtront ici après la comparaison.");
        }

        private void Browse(TextBox box, string title)
        {
            try
            {
                string path = FolderPicker.Select(new WindowInteropHelper(Window).Handle, title, CleanPath(box.Text));
                if (path != null)
                {
                    box.Text = path;
                    box.CaretIndex = box.Text.Length;
                    box.ScrollToHorizontalOffset(double.MaxValue);
                }
            }
            catch (COMException ex)
            {
                MessageBox.Show(Window, "Le sélecteur Windows n’a pas pu s’ouvrir. Vous pouvez saisir le chemin.\n\n" +
                    ex.Message, "Sélection du dossier", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BrowsePortable(TextBox box, string title)
        {
            var folder = PortablePicker.Select(Window, title);
            if (folder == null) return;
            if (box == sourcePath) portableSource = folder;
            else portableCopy = folder;
            box.Text = folder.DisplayPath;
            box.CaretIndex = box.Text.Length;
            box.ScrollToHorizontalOffset(double.MaxValue);
        }

        private static string CleanPath(string path) { return path.Trim().Trim('"'); }

        private static void SetupDrop(TextBox box)
        {
            box.PreviewDragOver += delegate(object sender, DragEventArgs args)
            {
                var paths = args.Data.GetData(DataFormats.FileDrop) as string[];
                args.Effects = paths != null && paths.Length == 1 ? DragDropEffects.Copy : DragDropEffects.None;
                args.Handled = true;
            };
            box.PreviewDrop += delegate(object sender, DragEventArgs args)
            {
                var paths = args.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null && paths.Length == 1 && Directory.Exists(paths[0])) box.Text = paths[0];
                args.Handled = true;
            };
        }

        private async void StartScan(object sender, RoutedEventArgs args)
        {
            if (active != null || !start.IsEnabled) return;
            string source = CleanPath(sourcePath.Text);
            string copy = CleanPath(copyPath.Text);
            hasComparisonState = true;
            bool sourceValid = portableSource != null || IsAbsolutePath(source);
            bool copyValid = portableCopy != null || IsAbsolutePath(copy);
            if (!sourceValid || !copyValid)
            {
                SetSummary("Vérifiez les chemins des dossiers", "Sélectionnez deux dossiers ou saisissez deux chemins complets.");
                (sourceValid ? copyPath : sourcePath).Focus();
                return;
            }

            var sourceLocation = portableSource == null ? new FolderLocation(source) : new FolderLocation(portableSource);
            var copyLocation = portableCopy == null ? new FolderLocation(copy) : new FolderLocation(portableCopy);
            bool readDates = compareDates.IsChecked == true;

            var operation = new CancellationTokenSource();
            active = operation;
            SetRunning(true);
            view = null;
            grid.ItemsSource = null;
            filter.SelectedIndex = 0;
            filter.IsEnabled = false;
            UpdateCounts(new ScanProgress());
            SetSummary("Comparaison en cours", "Ouverture des dossiers…");
            SetEmpty("Analyse des fichiers", "Les écarts détectés s’afficheront à la fin de la comparaison.");
            cancel.Focus();

            var progress = new Progress<ScanProgress>(state =>
            {
                if (active != operation) return;
                UpdateCounts(state);
                summaryDetail.Text = ScanMetrics(state) + "   ·   " + state.Path;
                summaryDetail.TextTrimming = TextTrimming.CharacterEllipsis;
                summaryDetail.TextWrapping = TextWrapping.NoWrap;
            });

            try
            {
                var result = await Task.Run(() => ComparisonEngine.Compare(sourceLocation, copyLocation, readDates, operation.Token, progress));
                ShowResults(result);
            }
            catch (Exception ex)
            {
                SetSummary("La comparaison a échoué", ex.Message);
                SetEmpty("Aucun résultat disponible", "Vérifiez les dossiers sélectionnés, puis relancez la comparaison.");
            }
            finally
            {
                bool returnFocus = cancel.IsKeyboardFocusWithin || Window.IsKeyboardFocusWithin == false;
                active = null;
                operation.Dispose();
                SetRunning(false);
                if (returnFocus && Window.IsActive) start.Focus();
            }
        }

        private static bool IsAbsolutePath(string path)
        {
            return path.StartsWith(@"\\", StringComparison.Ordinal) ||
                (path.Length >= 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/'));
        }

        private void CancelScan()
        {
            if (active == null || active.IsCancellationRequested) return;
            active.Cancel();
            cancel.IsEnabled = false;
            summary.Text = "Arrêt de la comparaison…";
            AnnounceSummary();
        }

        private void SetRunning(bool running)
        {
            sourcePath.IsEnabled = copyPath.IsEnabled = browseSource.IsEnabled = browseCopy.IsEnabled = !running;
            usbSource.IsEnabled = usbCopy.IsEnabled = compareDates.IsEnabled = !running;
            start.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
            cancel.Visibility = busy.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            cancel.IsEnabled = busy.IsIndeterminate = running;
            UpdateStartButton();
        }

        private void UpdateCounts(ScanProgress state)
        {
            counts[0].Text = ComparisonEngine.Number(state.Identical);
            counts[1].Text = ComparisonEngine.Number(state.Different);
            counts[2].Text = ComparisonEngine.Number(state.Missing);
            counts[3].Text = ComparisonEngine.Number(state.Extra);
            counts[4].Text = ComparisonEngine.Number(state.Unverified);
            counts[5].Text = compareDates.IsChecked == true ? ComparisonEngine.Number(state.DateIssues) : "—";
        }

        private void ShowResults(ScanResult result)
        {
            UpdateCounts(result.Progress);
            string title;
            if (result.Cancelled) title = "Comparaison annulée · résultats partiels";
            else if (result.Progress.Processed == 0) title = "Aucun fichier à comparer";
            else if (result.Findings.Count == 0) title = "Aucun écart détecté";
            else if (result.Progress.Identical == result.Progress.Processed) title = "Contenu identique · dates à vérifier";
            else if (result.Progress.Unverified > 0) title = "Comparaison terminée avec des éléments non vérifiés";
            else title = "Comparaison terminée · écarts détectés";
            string metrics = ScanMetrics(result.Progress) + "   ·   " + Duration(result.Elapsed);
            if (result.Progress.DateIssues > 0)
            {
                metrics += "   ·   " + ComparisonEngine.Number(result.Progress.DateDifferences) + " avec écart de date";
                metrics += "   ·   " + ComparisonEngine.Number(result.Progress.DatesUnavailable) + " avec date indisponible";
            }
            SetSummary(title, metrics);

            if (result.Findings.Count == 0)
            {
                string detail = result.Cancelled ? "Seuls les éléments traités avant l’arrêt ont été vérifiés." :
                    result.Progress.Processed == 0 ? "Les dossiers sélectionnés ne contiennent aucun fichier." :
                    "Les fichiers portent les mêmes chemins relatifs et leur contenu correspond.";
                SetEmpty(result.Cancelled ? "Aucun écart relevé avant l’arrêt" :
                    result.Progress.Processed == 0 ? "Dossiers vides" : "Aucun écart détecté", detail);
                return;
            }

            view = new ListCollectionView(result.Findings);
            grid.ItemsSource = view;
            filter.IsEnabled = true;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            if (view == null) return;
            int choice = filter.SelectedIndex;
            view.Filter = choice <= 0 ? null : new Predicate<object>(item => MatchesFilter((Finding)item, choice));
            if (view.IsEmpty)
                SetEmpty("Aucun résultat dans cette catégorie", "Choisissez un autre filtre pour afficher les écarts.");
            else
            {
                emptyState.Visibility = Visibility.Collapsed;
                grid.Visibility = Visibility.Visible;
            }
        }

        private static bool MatchesFilter(Finding finding, int choice)
        {
            if (choice <= 4) return finding.Outcome == (Outcome)(choice - 1);
            if (finding.Dates == null) return false;
            var issue = choice == 5 ? DateIssue.Different : DateIssue.Unavailable;
            return (finding.Dates.Issue & issue) != 0;
        }

        private void SetEmpty(string title, string detail)
        {
            grid.Visibility = Visibility.Collapsed;
            emptyTitle.Text = title;
            emptyDetail.Text = detail;
            emptyState.Visibility = Visibility.Visible;
        }

        private void SetSummary(string title, string detail)
        {
            summary.Text = title;
            summaryDetail.Text = detail;
            summaryDetail.TextWrapping = TextWrapping.Wrap;
            summaryDetail.TextTrimming = TextTrimming.None;
            AnnounceSummary();
        }

        private void AnnounceSummary()
        {
            var peer = UIElementAutomationPeer.CreatePeerForElement(summary);
            if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        private static string ScanMetrics(ScanProgress state)
        {
            return ComparisonEngine.Number(state.Processed) + (state.Processed > 1 ? " éléments traités" : " élément traité") +
                "   ·   " + ReadSize(state.BytesRead) + " lus";
        }

        private static string ReadSize(long bytes)
        {
            string[] units = { "o", "Kio", "Mio", "Gio", "Tio", "Pio" };
            int unit = 0;
            double size = bytes;
            while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
            return size.ToString(unit == 0 ? "0" : "0.#", CultureInfo.GetCultureInfo("fr-FR")) + " " + units[unit];
        }

        private static string Duration(TimeSpan elapsed)
        {
            if (elapsed.TotalSeconds < 60)
                return elapsed.TotalSeconds.ToString("0.0", CultureInfo.GetCultureInfo("fr-FR")) + " s";
            return (int)elapsed.TotalMinutes + " min " + elapsed.Seconds + " s";
        }

        private void SystemAppearanceChanged(object sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == "HighContrast") ApplyPalette();
        }

        private void ApplyPalette()
        {
            var palette = new Dictionary<string, Brush>
            {
                { "Canvas", SystemColors.WindowBrush }, { "Paper", SystemColors.WindowBrush },
                { "Ink", SystemColors.WindowTextBrush }, { "Muted", SystemColors.WindowTextBrush },
                { "Line", SystemColors.WindowTextBrush }, { "Hover", SystemColors.WindowBrush },
                { "Accent", SystemColors.WindowTextBrush }, { "AccentHover", SystemColors.HighlightBrush },
                { "OnAccent", SystemColors.WindowBrush }, { "AccentSoft", SystemColors.WindowBrush },
                { "Warn", SystemColors.WindowTextBrush }, { "WarnSoft", SystemColors.WindowBrush },
                { "Caution", SystemColors.WindowTextBrush }, { "CautionSoft", SystemColors.WindowBrush }
            };
            foreach (var color in palette)
            {
                if (!normalPalette.ContainsKey(color.Key)) normalPalette.Add(color.Key, Window.Resources[color.Key]);
                Window.Resources[color.Key] = SystemParameters.HighContrast ? color.Value : normalPalette[color.Key];
            }
        }
    }
}
