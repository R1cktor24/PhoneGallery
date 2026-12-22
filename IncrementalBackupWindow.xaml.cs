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
            public string Source { get; set; }
            public string Target { get; set; }
            public string Status { get; set; }
        }

        private void DoneClick(object sender, RoutedEventArgs args) => Close();
        private void CancelClick(object sender, RoutedEventArgs args) => Cancel();
        private async void RefreshClick(object sender, RoutedEventArgs args) => await PrepareAsync(folder);
        private async void ReconcileClick(object sender, RoutedEventArgs args) => await ReconcileAsync();
        private async void CopyClick(object sender, RoutedEventArgs args) => await CopyAsync();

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
            if (running != null || requested?.CanCopy != true) return Task.CompletedTask;
            return ExecuteAsync("Копіюю нові файли…", token =>
            {
                var progress = ProgressOnUi(token, (int current, int total, string message) =>
                    ShowProgress(current, total, $"Файл {current:N0} з {total:N0} · {message}"));
                return session.Copy(requested, token, (current, total, name, stage) =>
                    progress(current, total, (stage == CopyStage.Writing ? "Читання · " : "Звірка · ") + name));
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
            ReconcileArchive.Visibility = !busy && preview?.Reconciler != null ? Visibility.Visible : Visibility.Collapsed;
            CopyNew.IsEnabled = !busy && preview?.CanCopy == true;
        }

        private void ShowPreview(BackupPreview value)
        {
            if (value.Reconciler != null)
            {
                Status.Text = "Потрібна початкова звірка архіву.";
                Details.Text = $"Звірка прочитає з джерела до {value.Reconciler.SourceReads:N0} файлів " +
                    $"({Catalog.Format(value.Reconciler.SourceBytes)}). Копії на ПК залишаться без змін.";
                return;
            }

            var entries = value.Plan.Entries;
            int queued = value.Plan.ProposedCopies.Count;
            int matched = entries.Count(row => row.Status == BackupStatus.UnchangedMetadata);
            int review = entries.Count - queued - matched;
            Status.Text = $"До копіювання — {queued:N0}  ·  Уже в архіві — {matched:N0}  ·  Потребують уваги — {review:N0}";
            Details.Text = queued == 0 ? "Нових або незавершених файлів, готових до копіювання, немає."
                : $"Записати {Catalog.Format(value.Required)}  ·  Вільно {Catalog.Format(value.Available)}" +
                    (value.CanCopy ? "" : "  ·  Недостатньо місця");
            Items.ItemsSource = entries.OrderBy(row => row.Status == BackupStatus.UnchangedMetadata)
                .Select(row => new DisplayRow { Source = row.Source.RelativePath, Target = row.TargetName ?? "—",
                    Status = StatusLabel(row.Status) }).ToArray();
        }

        private static string StatusLabel(BackupStatus status)
        {
            switch (status)
            {
                case BackupStatus.New: return "Новий";
                case BackupStatus.Pending: return "Очікує копіювання";
                case BackupStatus.UnchangedMetadata: return "Збігається за метаданими";
                case BackupStatus.SourceChanged: return "Джерело змінилось";
                case BackupStatus.ArchiveMissing: return "Копії бракує";
                case BackupStatus.ArchiveChanged: return "Копія змінилась";
                case BackupStatus.PossibleMove: return "Можливе перейменування";
                default: return "Потребує перегляду";
            }
        }
    }
}
