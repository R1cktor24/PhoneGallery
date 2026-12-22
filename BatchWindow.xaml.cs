using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Forms = System.Windows.Forms;

namespace PhoneGallery
{
    public partial class BatchWindow : Window
    {
        readonly MediaItem[] files;
        readonly IContentReader reader;
        readonly SemaphoreSlim io;
        BatchPlan plan;
        CancellationTokenSource stop;
        bool finished;

        internal BatchWindow(MediaItem[] files, IContentReader reader, SemaphoreSlim io, bool partial)
        {
            InitializeComponent();
            this.files = files;
            this.reader = reader;
            this.io = io;
            int photos = files.Count(f => f.Kind == MediaKind.Image);
            string prefix = files.Any(f => !f.Bytes.HasValue) ? "≥ " : "";
            Selection.Text = $"Вибрано {files.Length:N0}   ·   Фото {photos:N0}   ·   Відео {files.Length-photos:N0}   ·   {prefix}{Catalog.Format(files.Sum(f => f.Bytes ?? 0))}";
            if (partial)
            {
                Warning.Text = "Сканування неповне. У виборі лише знайдені файли. Перевір попередження у головному вікні.";
                Warning.Visibility = Visibility.Visible;
            }
            List.ItemsSource = files.OrderByDescending(f => f.GalleryUtc)
                .Select(f => new BatchRow(f) { Result = "Вибрано", Target = "—" }).ToList();
            Closing += (s,e) => {
                if (stop == null) return;
                e.Cancel = true;
                Cancel();
            };
        }

        void DoneClick(object sender, RoutedEventArgs e) => Close();

        async void BrowseClick(object sender, RoutedEventArgs e)
        {
            using (var dialog = new Forms.FolderBrowserDialog {
                Description = "Вибери одну папку на ПК для всіх копій. Для першого запуску краще взяти порожню папку.",
                ShowNewFolderButton = true
            })
            {
                if (dialog.ShowDialog() == Forms.DialogResult.OK) await PrepareAsync(dialog.SelectedPath);
            }
        }

        void Cancel()
        {
            stop.Cancel();
            Transfer.IsEnabled = false;
            Status.Text = "Зупиняю після поточного запиту…";
        }

        async void TransferClick(object sender, RoutedEventArgs e)
        {
            if (stop != null) Cancel();
            else await RunAsync();
        }

        CancellationToken Begin(string status)
        {
            stop = new CancellationTokenSource();
            Browse.IsEnabled = Done.IsEnabled = false;
            Transfer.IsEnabled = true;
            Transfer.Content = "Зупинити";
            Problems.Visibility = List.Visibility = Visibility.Collapsed;
            Problems.IsChecked = false;
            List.ItemsSource = null;
            Status.Text = status;
            Note.Text = Current.Text = Speed.Text = Percent.Text = "";
            Progress.Value = 0;
            Activity.Visibility = Visibility.Visible;
            return stop.Token;
        }

        void End()
        {
            stop.Dispose();
            stop = null;
            Activity.Visibility = Visibility.Collapsed;
            List.Visibility = Visibility.Visible;
            Done.IsEnabled = true;
            Browse.IsEnabled = !finished;
            Transfer.IsEnabled = !finished && plan?.CanRun == true;
            Transfer.Content = "Почати копіювання";
            if (finished) Transfer.Visibility = Visibility.Collapsed;
            FilterClick(null, null);
        }

        void FilterClick(object sender, RoutedEventArgs e)
        {
            if (plan == null) return;
            List.ItemsSource = Problems.IsChecked == true
                ? plan.Rows.Where(r => r.Problem || (finished && !r.Verified)).ToList()
                : plan.Rows.OrderByDescending(r => r.Problem).ToList();
        }

        internal async Task PrepareAsync(string folder)
        {
            if (stop != null || finished) return;
            plan = null;
            var token = Begin("Перевіряю папку, імена та місце на диску…");
            Folder.Text = folder;
            Folder.ToolTip = folder;
            Space.Text = "Передавання ще не почалося.";
            Progress.IsIndeterminate = true;
            try
            {
                plan = await Task.Run(() => new BatchPlan(files, folder, token), token);
                token.ThrowIfCancellationRequested();
                Space.Text = $"Треба записати {Catalog.Format(plan.Required)}   ·   Вільно {Catalog.Format(plan.Available)}   ·   Без підпапок";
                Status.Text = plan.Required > plan.Available ? "Недостатньо вільного місця. Вибери інший диск." :
                    plan.Total == 0 ? "Немає доступних для копіювання файлів. Перевір список." :
                    $"Нових копій — {files.Length-plan.Existing-plan.Blocked:N0}   ·   Звірити наявних — {plan.Existing:N0}   ·   Пропустити — {plan.Blocked:N0}";
                Note.Text = $"Додано номер до назв — {plan.Renamed:N0}. Дати зберігаємо для нових копій. Наявні файли та їхні дати не змінюємо.";
                if (plan.Blocked > 0) Problems.Visibility = Visibility.Visible;
            }
            catch (OperationCanceledException) { plan = null; Status.Text = "Підготовку зупинено. Вибери папку ще раз."; }
            catch (Exception ex)
            {
                plan = null;
                Status.Text = ex is CopyException ? ex.Message : "Не вдалося перевірити диск. Вибери іншу локальну папку.";
            }
            finally { Progress.IsIndeterminate = false; End(); }
        }

        internal async Task RunAsync()
        {
            if (stop != null || finished || plan?.CanRun != true) return;
            var token = Begin("Очікую на доступ до джерела…");
            Note.Text = "Не від’єднуй телефон. Можна зупинити копіювання, готові копії залишаться на ПК.";
            string problem = null;
            var elapsed = new Stopwatch();
            long last = -150;
            IProgress<(int number, BatchRow row, CopyStage stage, long bytes, double work)> updates =
                new Progress<(int number, BatchRow row, CopyStage stage, long bytes, double work)>(p => {
                    if (stop == null || token.IsCancellationRequested || stop.Token != token) return;
                    string action = p.stage == CopyStage.Verifying ? "Перевірка SHA-256 на ПК" : "Читання джерела";
                    Status.Text = $"Файл {p.number:N0} з {files.Length:N0}   ·   {action}   ·   {Catalog.Format(p.bytes)} з {p.row.Size}";
                    Current.Text = p.row.Target;
                    Progress.Value = 100.0 * p.work / plan.Total;
                    Percent.Text = $"{Math.Min(99, Math.Floor(Progress.Value))} %";
                    double rate = p.work / Math.Max(0.1, elapsed.Elapsed.TotalSeconds);
                    if (elapsed.Elapsed.TotalSeconds < 2 || rate < 1) return;
                    double seconds = (plan.Total - p.work) / rate;
                    string time = seconds >= 3600 ? $"{Math.Floor(seconds/3600):N0} год {Math.Floor(seconds/60)%60} хв" :
                        seconds >= 60 ? $"{Math.Ceiling(seconds/60)} хв" : $"{Math.Ceiling(seconds)} с";
                    Speed.Text = $"Середня швидкість зі звіркою — {Catalog.Format((long)rate)}/с    ·    Залишилось орієнтовно {time}";
                });
            void Report(int number, BatchRow row, CopyStage stage, long bytes, double work)
            {
                if (elapsed.ElapsedMilliseconds - last < 150) return;
                last = elapsed.ElapsedMilliseconds;
                updates.Report((number, row, stage, bytes, work));
            }
            try
            {
                await io.WaitAsync(token);
                try
                {
                    elapsed.Start();
                    await Task.Run(() => plan.Run(reader, token, Report), token);
                }
                finally { io.Release(); }
            }
            catch (OperationCanceledException) { problem = "Копіювання зупинено."; }
            catch (Exception ex)
            {
                problem = ex is CopyException ? ex.Message :
                    $"Передачу перервано. Перевір підключення й диск. Код 0x{ex.HResult:X8}.";
            }
            finally
            {
                finished = true;
                int left = files.Length - plan.Copied - plan.Matched;
                Status.Text = $"Скопійовано — {plan.Copied:N0}   ·   Уже на ПК — {plan.Matched:N0}   ·   Без підтвердження — {left:N0}";
                Note.Text = left == 0 ? "Усі вибрані файли перевірено за розміром і SHA-256." :
                    (problem ?? "Є пропущені файли.") + " Переглянь «Лише проблеми». Після обриву повтори сканування й вибери ту саму папку.";
                int dateWarnings = plan.Rows.Count(r => r.DateWarning);
                if (dateWarnings > 0) Note.Text += $" Перевір дати у «Лише проблеми» — {dateWarnings:N0}.";
                if (plan.Copied > dateWarnings)
                    Note.Text += " У Провіднику сортуй за датою створення за спаданням.";
                if (plan.Matched > 0) Note.Text += " Дати наявних файлів залишилися без змін.";
                if (left > 0 || dateWarnings > 0) Problems.Visibility = Visibility.Visible;
                foreach (var row in plan.Rows.Where(r => !r.Verified && !r.Problem && r.Result != "Зупинено"))
                    row.Result = "Не опрацьовано";
                End();
            }
        }
    }
}
