using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace PhoneGallery
{
    public partial class DuplicateWindow : Window
    {
        readonly Catalog catalog;
        readonly IContentReader source;
        readonly SemaphoreSlim io;
        readonly DuplicateCheck check;
        CancellationTokenSource stop;

        internal DuplicateWindow(Catalog data, IContentReader source, SemaphoreSlim gate)
        {
            InitializeComponent();
            catalog = data;
            this.source = source;
            io = gate;
            check = new DuplicateCheck(data.Items);
            Plan.Text = $"Для читання — {check.Count:N0} з {data.Items.Count:N0} файлів   ·   {Catalog.Format(check.Bytes)}";
            Progress.Maximum = Math.Max(1, check.Count);
            Summary.Text = check.Count > 0 ? "Перевірка почнеться після натискання кнопки." :
                "У вибраних папках немає кандидатів на перевірку.";
            if (check.Count == 0) { Verify.IsEnabled = false; Empty.Text = "Немає пар одного типу й розміру."; }
            Notice.Text = Warnings();
            Closing += (s,e) => { if (stop != null) { e.Cancel = true; Cancel(); } };
        }

        string Warnings() => (catalog.Skipped > 0 || catalog.Stopped ? "Сканування неповне. " : "") +
            (check.Uncheckable > 0 ? $"Без розміру або порожніх — {check.Uncheckable:N0}. " : "") +
            (check.Failed > 0 ? $"Не вдалося прочитати — {check.Failed:N0}. Повтори сканування." : "");

        void Cancel()
        {
            stop.Cancel();
            Verify.IsEnabled = false;
            Summary.Text = "Зупиняю після поточного запиту…";
        }

        void DoneClick(object sender, RoutedEventArgs e) => Close();

        async void VerifyClick(object sender, RoutedEventArgs e)
        {
            if (stop != null) { Cancel(); return; }
            await RunAsync();
        }

        internal async Task RunAsync()
        {
            if (stop != null || check.Count == 0) return;
            var run = stop = new CancellationTokenSource();
            var token = run.Token;
            Verify.Content = "Зупинити";
            Done.IsEnabled = false;
            Progress.Value = 0;
            Progress.Visibility = Visibility.Visible;
            Results.Visibility = Visibility.Collapsed;
            Matches.ItemsSource = Totals.ItemsSource = null;
            Results.SelectedIndex = 0;
            Empty.Visibility = Visibility.Visible;
            Empty.Text = "Читаю вміст файлів…";
            Summary.Text = $"Перевірено 0 з {check.Count:N0}";
            IProgress<int> progress = new Progress<int>(n => {
                if (stop != run || token.IsCancellationRequested) return;
                Progress.Value = n;
                Summary.Text = $"Опрацьовано {n:N0} з {check.Count:N0}";
            });
            try
            {
                await io.WaitAsync(token);
                try { await Task.Run(() => check.Run(source, token, progress.Report), token); }
                finally { io.Release(); }
                token.ThrowIfCancellationRequested();
                Summary.Text = $"Зчитано — {check.Read:N0}    ·    Груп — {check.Groups.Count:N0}    ·    Повторів — {check.Copies:N0}";
                Notice.Text = Warnings();
                if (Notice.Text.Length == 0) Summary.Text += $"    ·    Після групування — {catalog.Items.Count-check.Copies:N0}";
                var copies = check.Groups.ToLookup(g => g[0].Folder);
                Totals.ItemsSource = catalog.Items.GroupBy(f => f.Folder).Select(group => {
                    int count = group.Count();
                    int repeats = copies[group.Key].Sum(g => g.Length-1);
                    return new { Folder = group.Key, Count = count, Copies = repeats, Grouped = count-repeats };
                }).OrderByDescending(a => a.Copies).ThenBy(a => a.Folder).ToList();
                Results.Visibility = check.Groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                Matches.ItemsSource = check.Groups.SelectMany((group,i) => group.Select(f => new {
                    Number = i+1, f.Folder, f.Name, f.Bytes, f.Size
                })).ToList();
                Empty.Text = "Серед прочитаних файлів однакових SHA-256 не знайдено.";
                Empty.Visibility = check.Groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (OperationCanceledException)
            {
                Summary.Text = "Перевірку зупинено.";
                Empty.Text = "Запусти перевірку ще раз для повного результату.";
            }
            catch (Exception)
            {
                Summary.Text = "Перевірку перервано через помилку читання.";
                Empty.Text = "Перевір з’єднання та повтори сканування.";
            }
            finally
            {
                stop = null;
                run.Dispose();
                Progress.Visibility = Visibility.Collapsed;
                Verify.Content = "Перевірити знову";
                Verify.IsEnabled = Done.IsEnabled = true;
            }
        }
    }
}
