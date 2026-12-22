using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Forms = System.Windows.Forms;

namespace PhoneGallery
{
    public partial class IncrementalBackupWindow : Window
    {
        private readonly IncrementalBackupSession session;
        private readonly SemaphoreSlim io;
        private BackupPreview preview;
        private string folder;
        private CancellationTokenSource running;
        private DisplayRow[] displayRows = Array.Empty<DisplayRow>();

        internal IncrementalBackupWindow(IncrementalBackupSession session, SemaphoreSlim io, string sourceName)
        {
            InitializeComponent();
            this.session = session;
            this.io = io;
            SourceLabel.Text = "Джерело — " + sourceName + " · усі медіа з останнього сканування";
            Closing += (sender, args) =>
            {
                if (running == null) return;
                args.Cancel = true;
                Cancel();
            };
        }

        private sealed class DisplayRow
        {
            internal BackupPlanEntry Entry { get; }
            public string Source => Entry.Source.RelativePath;
            public string Target => Entry.TargetName ?? "—";
            public string Status => StatusLabel(Entry.Status);
            public bool CanSelect => Entry.Status == BackupStatus.New || Entry.Status == BackupStatus.Pending;
            public bool Selected { get; set; }

            public DisplayRow(BackupPlanEntry entry) { Entry = entry; }
        }

        private void DoneClick(object sender, RoutedEventArgs args) => Close();
        private void CancelClick(object sender, RoutedEventArgs args) => Cancel();
        private async void RefreshClick(object sender, RoutedEventArgs args) => await PrepareAsync(folder);
        private async void ReconcileClick(object sender, RoutedEventArgs args) => await ReconcileAsync();
        private async void QuickClick(object sender, RoutedEventArgs args) => await QuickAsync();
        private async void CopyClick(object sender, RoutedEventArgs args) => await CopyAsync();
        private async void RecoverClick(object sender, RoutedEventArgs args) => await RecoverAsync();
        private void SelectVisibleClick(object sender, RoutedEventArgs args) => SelectVisible();
        private void FindFilesChanged(object sender, RoutedEventArgs args) => FilterRows();
        private void SelectionChanged(object sender, RoutedEventArgs args) => RefreshSelection();

        private void ClearMarksClick(object sender, RoutedEventArgs args)
        {
            foreach (var row in displayRows) row.Selected = false;
            Items.Items.Refresh();
            RefreshSelection();
        }

        internal void SelectVisible()
        {
            foreach (var row in Items.Items.OfType<DisplayRow>().Where(row => row.CanSelect))
                row.Selected = true;
            Items.Items.Refresh();
            RefreshSelection();
        }

        private void FilterRows()
        {
            if (Items == null || FindFiles == null || preview == null) return;
            string query = FindFiles.Text.Trim();
            Items.ItemsSource = displayRows.Where(row =>
                row.Source.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                row.Target.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
        }

        private BackupPlanEntry[] Selection() =>
            displayRows.Where(row => row.CanSelect && row.Selected).Select(row => row.Entry).ToArray();

        private void RefreshSelection()
        {
            if (preview == null || preview.Reconciler != null) return;
            var selected = Selection();
            long bytes = selected.Sum(row => row.Source.Bytes.Value);
            CopyNew.IsEnabled = running == null && selected.Length > 0 && bytes <= preview.Available;
            Details.Text = $"Позначено — {selected.Length:N0} · Записати {Catalog.Format(bytes)} · Вільно {Catalog.Format(preview.Available)}";
            if (bytes > preview.Available) Details.Text += " · Недостатньо місця";
            if (preview.RecoveryCandidates.Count > 0)
                Details.Text += $" · Перервана передача — {preview.RecoveryCandidates.Count:N0} " +
                    $"({Catalog.Format(preview.RecoveryCandidates.Sum(row => row.Source.Bytes.Value))} для звірки)";
        }

        private async void BrowseClick(object sender, RoutedEventArgs args)
        {
            using (var dialog = new Forms.FolderBrowserDialog
            {
                Description = "Вибери папку з копіями 0.4 або порожню папку.",
                SelectedPath = folder ?? "",
                ShowNewFolderButton = true
            })
            {
                if (dialog.ShowDialog() == Forms.DialogResult.OK)
                    await PrepareAsync(dialog.SelectedPath);
            }
        }

        private void Cancel()
        {
            running?.Cancel();
            CancelWork.IsEnabled = false;
            Status.Text = "Зупиняю після поточного запиту…";
        }

        internal Task PrepareAsync(string path)
        {
            if (running != null || string.IsNullOrEmpty(path)) return Task.CompletedTask;
            folder = path;
            FolderLabel.Text = folder;
            FolderLabel.ToolTip = folder;
            return ExecuteAsync("Готую план за метаданими…", token => session.Prepare(path, token), false);
        }

        internal Task QuickAsync()
        {
            var requested = preview;
            if (running != null || requested?.Reconciler == null) return Task.CompletedTask;
            FindFiles.Clear();
            return ExecuteAsync("Шукаю нові файли за назвами й розмірами…",
                token => session.FindNew(requested, token), false);
        }

        internal Task ReconcileAsync()
        {
            var requested = preview;
            if (running != null || requested?.Reconciler == null) return Task.CompletedTask;
            return ExecuteAsync("Звіряю архів за SHA-256…", token =>
            {
                var progress = ProgressOnUi(token, (int done, int total, string _) =>
                    ShowProgress(done, total, $"Прочитано з джерела {done:N0} з {total:N0}"));
                return session.Reconcile(requested, token, (done, total) => progress(done, total, null));
            }, true);
        }

        internal Task CopyAsync()
        {
            var requested = preview;
            if (running != null || requested == null || !CopyNew.IsEnabled) return Task.CompletedTask;
            var selection = Selection();
            return ExecuteAsync("Копіюю нові файли…", token =>
            {
                var progress = ProgressOnUi(token, (int current, int total, string message) =>
                    ShowProgress(current, total, $"Файл {current:N0} з {total:N0} · {message}"));
                return session.Copy(requested, selection, token, (current, total, name, stage) =>
                    progress(current, total, (stage == CopyStage.Writing ? "Читання · " : "Звірка · ") + name));
            }, true);
        }

        internal Task RecoverAsync()
        {
            var requested = preview;
            if (running != null || requested == null || requested.RecoveryCandidates.Count == 0)
                return Task.CompletedTask;
            return ExecuteAsync("Звіряю перервані копії за SHA-256…", token =>
            {
                var progress = ProgressOnUi(token, (int current, int total, string name) =>
                    ShowProgress(current, total, $"Звірка {current:N0} з {total:N0} · {name}"));
                return session.Recover(requested, token, progress);
            }, true);
        }

        private Action<int, int, string> ProgressOnUi(CancellationToken token, Action<int, int, string> report)
        {
            return (done, total, label) => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (running?.Token == token && !token.IsCancellationRequested)
                    report(done, total, label);
            }));
        }

        private void ShowProgress(int done, int total, string text)
        {
            Status.Text = text;
            Work.IsIndeterminate = false;
            Work.Maximum = Math.Max(1, total);
            Work.Value = done;
        }

        private async Task ExecuteAsync(string status, Func<CancellationToken, BackupPreview> work, bool useSource)
        {
            var stop = running = new CancellationTokenSource();
            var token = stop.Token;
            preview = null;
            SetControls();
            Work.IsIndeterminate = true;
            Status.Text = status;
            Details.Text = "";
            Items.ItemsSource = null;
            displayRows = Array.Empty<DisplayRow>();
            try
            {
                if (useSource)
                {
                    await io.WaitAsync(token);
                    try { preview = await Task.Run(() => work(token), token); }
                    finally { io.Release(); }
                }
                else preview = await Task.Run(() => work(token), token);
                ShowPreview(preview);
            }
            catch (OperationCanceledException)
            {
                Status.Text = "Операцію зупинено.";
                Details.Text = "Онови план. Перевірені й записані до історії копії залишаться в архіві.";
            }
            catch (Exception ex)
            {
                Status.Text = "Не вдалося завершити операцію.";
                Details.Text = ex is CopyException ? ex.Message : ex is InvalidDataException
                    ? "Перевір папку та журнал резервування. Пошкоджений журнал зберігається для відновлення."
                    : "Перевір доступ до архіву й телефона, тоді онови план.";
            }
            finally
            {
                running = null;
                stop.Dispose();
                SetControls();
            }
        }

        private void SetControls()
        {
            bool busy = running != null;
            Browse.IsEnabled = Done.IsEnabled = !busy;
            RefreshPlan.IsEnabled = !busy && folder != null;
            CancelWork.Visibility = Work.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            CancelWork.IsEnabled = busy;
            QuickSearch.Visibility = ReconcileArchive.Visibility =
                !busy && preview?.Reconciler != null ? Visibility.Visible : Visibility.Collapsed;
            RecoverCopies.Visibility = !busy && preview?.RecoveryCandidates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            SelectionBar.Visibility = !busy && preview?.Reconciler == null && preview != null ? Visibility.Visible : Visibility.Collapsed;
            CopyNew.IsEnabled = false;
            if (!busy) RefreshSelection();
        }

        private void ShowPreview(BackupPreview value)
        {
            if (value.Reconciler != null)
            {
                Status.Text = "Швидкий пошук порівнює назви й розміри без читання вмісту файлів.";
                Details.Text = $"Повна звірка за SHA-256 · Файлів для читання — {value.Reconciler.SourceReads:N0} " +
                    $"({Catalog.Format(value.Reconciler.SourceBytes)}). Після зупинки звірка почнеться спочатку.";
                return;
            }

            var entries = value.Plan.Entries;
            int queued = value.Plan.ProposedCopies.Count;
            int matched = entries.Count(row => row.Status == BackupStatus.UnchangedMetadata);
            int review = entries.Count - queued - matched;
            Status.Text = $"До копіювання — {queued:N0}  ·  Уже в архіві — {matched:N0}  ·  Потребують уваги — {review:N0}";
            if (value.IsQuick)
            {
                int likely = entries.Count(row => row.Status == BackupStatus.UnverifiedMatch);
                Status.Text = $"Швидкий пошук · До копіювання — {queued:N0} · Збіг назви й розміру без перевірки — {likely:N0}" +
                    $" · Підтверджені раніше — {matched:N0} · Потребують уваги — {review - likely:N0}";
                if (entries.Any(row => row.Status == BackupStatus.PossibleMatch))
                    Status.Text += "\nДля перевірки збігів натисни «Оновити план», потім «Звірити наявний архів».";
            }
            displayRows = entries.OrderBy(row => row.Status == BackupStatus.UnchangedMetadata ||
                    row.Status == BackupStatus.UnverifiedMatch ? 2 :
                    row.Status == BackupStatus.New || row.Status == BackupStatus.Pending ? 0 : 1)
                .Select(row => new DisplayRow(row)).ToArray();
            FilterRows();
        }

        private static string StatusLabel(BackupStatus status)
        {
            switch (status)
            {
                case BackupStatus.New: return "Новий";
                case BackupStatus.UnverifiedMatch: return "Збіг без перевірки вмісту";
                case BackupStatus.PossibleMatch: return "Збіг назви або розміру";
                case BackupStatus.Pending: return "Очікує копіювання";
                case BackupStatus.UnchangedMetadata: return "Збігається за метаданими";
                case BackupStatus.SourceChanged: return "Джерело змінилось";
                case BackupStatus.ArchiveMissing: return "Копії бракує";
                case BackupStatus.ArchiveChanged: return "Копія змінилась";
                case BackupStatus.PossibleMove: return "Можливе перейменування";
                case BackupStatus.RecoverableAttempt: return "Можна звірити після обриву";
                default: return "Потребує перегляду";
            }
        }
    }
}
