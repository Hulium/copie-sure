using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;

namespace CopieSure
{
    internal sealed class PortablePicker
    {
        private readonly Window window;
        private readonly ListBox folders;
        private readonly Button parent, refresh, open, choose;
        private readonly TextBlock message, currentFolder;
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private PortableFolder current, selected;
        private bool closed, loading, loaded;

        private PortablePicker(Window owner, string title)
        {
            using (var stream = typeof(PortablePicker).Assembly.GetManifestResourceStream("PortablePicker.xaml"))
                window = (Window)XamlReader.Load(stream);
            window.Owner = owner;
            window.Title = title;
            window.Resources.MergedDictionaries.Add(owner.Resources);
            folders = (ListBox)window.FindName("Folders");
            parent = (Button)window.FindName("ParentFolder");
            refresh = (Button)window.FindName("Refresh");
            open = (Button)window.FindName("OpenFolder");
            choose = (Button)window.FindName("ChooseFolder");
            message = (TextBlock)window.FindName("Message");
            currentFolder = (TextBlock)window.FindName("CurrentFolder");

            window.Loaded += async delegate { await Load(null); };
            window.Closed += delegate
            {
                closed = true;
                cancellation.Cancel();
                if (!loading) cancellation.Dispose();
            };
            refresh.Click += async delegate { await Load(current); };
            parent.Click += async delegate
            {
                if (current == null) return;
                await Load(current.Segments.Length == 0 ? null : new PortableFolder(current.Device,
                    current.Segments.Take(current.Segments.Length - 1).ToArray()));
            };
            open.Click += async delegate { await OpenSelected(); };
            folders.SelectionChanged += delegate { UpdateButtons(); };
            folders.MouseDoubleClick += async delegate(object sender, MouseButtonEventArgs args)
            {
                if (ItemsControl.ContainerFromElement(folders, args.OriginalSource as DependencyObject) != null)
                    await OpenSelected();
            };
            folders.PreviewKeyDown += async delegate(object sender, KeyEventArgs args)
            {
                if (args.Key != Key.Enter) return;
                args.Handled = true;
                await OpenSelected();
            };
            choose.Click += delegate
            {
                selected = SelectedFolder ?? current;
                if (selected != null && selected.Segments.Length > 0) window.DialogResult = true;
            };
            UpdateButtons();
        }

        public static PortableFolder Select(Window owner, string title)
        {
            var picker = new PortablePicker(owner, title);
            return picker.window.ShowDialog() == true ? picker.selected : null;
        }

        private PortableFolder SelectedFolder
        {
            get { var choice = folders.SelectedItem as Choice; return choice == null ? null : choice.Folder; }
        }

        private Task OpenSelected()
        {
            return SelectedFolder == null ? Task.FromResult(0) : Load(SelectedFolder);
        }

        private async Task Load(PortableFolder folder)
        {
            if (loading || closed) return;
            loading = true;
            loaded = false;
            current = folder;
            currentFolder.Text = folder == null ? "Appareils USB" : folder.DisplayPath;
            folders.ItemsSource = null;
            message.Text = "Lecture en cours…";
            UpdateButtons();
            try
            {
                var choices = await Task.Run(() => List(folder, cancellation.Token));
                if (closed) return;
                loaded = true;
                folders.ItemsSource = choices;
                if (choices.Count == 0)
                    message.Text = folder == null ? "Aucun appareil détecté. Vérifiez le câble et le mode USB, puis actualisez." :
                        folder.Segments.Length == 0 ? "Aucun stockage visible. Vérifiez que le téléphone est déverrouillé." :
                        "Aucun sous-dossier. Vous pouvez sélectionner ce dossier.";
                else
                    message.Text = folder == null ? "Ouvrez un appareil pour consulter son stockage." :
                        "Sélectionnez un dossier ou ouvrez-le pour voir ses sous-dossiers.";
            }
            catch (Exception ex)
            {
                if (!closed) message.Text = "Lecture du stockage USB impossible. " + ex.Message;
            }
            finally
            {
                loading = false;
                if (closed) cancellation.Dispose();
                else
                {
                    UpdateButtons();
                    if (folders.HasItems) folders.Focus();
                }
            }
        }

        private static List<Choice> List(PortableFolder folder, CancellationToken token)
        {
            var result = new List<Choice>();
            if (folder == null)
            {
                foreach (var device in PortableSession.ListDevices())
                    result.Add(new Choice(device.Name, new PortableFolder(device)));
            }
            else
            {
                using (var session = new PortableSession(folder.Device.Id, false))
                {
                    var id = session.Resolve(folder.Segments, token);
                    foreach (var entry in session.ReadFolders(id, token))
                        result.Add(new Choice(entry.Name, new PortableFolder(folder.Device,
                            folder.Segments.Concat(new[] { entry.Name }).ToArray())));
                }
            }
            result.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name));
            return result;
        }

        private void UpdateButtons()
        {
            parent.IsEnabled = !loading && current != null;
            refresh.IsEnabled = !loading;
            folders.IsEnabled = !loading;
            open.IsEnabled = !loading && SelectedFolder != null;
            var target = SelectedFolder ?? current;
            choose.IsEnabled = !loading && loaded && target != null && target.Segments.Length > 0;
        }

        private sealed class Choice
        {
            public Choice(string name, PortableFolder folder) { Name = name; Folder = folder; }
            public string Name { get; private set; }
            public PortableFolder Folder { get; private set; }
        }
    }
}
