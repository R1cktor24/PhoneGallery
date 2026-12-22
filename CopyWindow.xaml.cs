using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace PhoneGallery
{
    public partial class CopyWindow : Window
    {
        readonly MediaItem item;
        readonly IContentReader reader;
        readonly SemaphoreSlim io;
        string destination;
        CancellationTokenSource stop;
        bool complete;

        internal CopyWindow(MediaItem item, IContentReader reader, SemaphoreSlim io)
        {
            InitializeComponent();
            this.item = item;
            this.reader = reader;
            this.io = io;
            SourcePath.Text = item.Name;
            SourcePath.ToolTip = item.Folder + item.Name;
            FileSize.Text = item.Size;
            Closing += (s,e) => {
                if (stop == null) return;
                e.Cancel = true;
                Cancel();
            };
        }

        void DoneClick(object sender, RoutedEventArgs e) => Close();

        void BrowseClick(object sender, RoutedEventArgs e)
        {
            using (var dialog = new Forms.FolderBrowserDialog {
                Description = "Вибери папку на ПК. Файл збережеться в ній без підпапок.",
                ShowNewFolderButton = true, SelectedPath = destination ?? ""
            })
            {
                if (dialog.ShowDialog() == Forms.DialogResult.OK) SelectFolder(dialog.SelectedPath);
            }
        }

        internal void SelectFolder(string path)
        {
            try { Destination.Text = CopyDestination.FilePath(path, item.Name); }
            catch (CopyException ex)
            {
                destination = null;
                Destination.Text = path;
                Destination.ToolTip = path;
                Status.Text = "Не вдалося вибрати файл для копіювання";
                Note.Text = ex.Message;
                Transfer.IsEnabled = false;
                return;
            }
            destination = path;
            Destination.ToolTip = Destination.Text;
            Status.Foreground = Foreground;
            Status.Text = "Готово до копіювання";
            Note.Text = "Збережемо доступні дати й перевіримо розмір та SHA-256. Перевір шлях і натисни «Копіювати».";
            Transfer.IsEnabled = true;
        }

        async void TransferClick(object sender, RoutedEventArgs e)
        {
            if (stop != null) Cancel();
            else await RunAsync();
        }

        void Cancel()
        {
            stop.Cancel();
            Transfer.IsEnabled = false;
            Status.Text = "Зупиняю після поточного запиту…";
        }

        internal async Task RunAsync()
        {
            if (stop != null || complete || destination == null) return;
            var run = stop = new CancellationTokenSource();
            var token = run.Token;
            Browse.IsEnabled = Done.IsEnabled = false;
            Transfer.Content = "Зупинити";
            Progress.Visibility = Visibility.Visible;
            Progress.Value = 0;
            Status.Foreground = Foreground;
            Status.Text = "Очікую на доступ до джерела…";
            Note.Text = "Можна зупинити операцію після поточного запиту.";
            IProgress<(CopyStage stage, long bytes)> progress = new Progress<(CopyStage stage, long bytes)>(p => {
                if (stop != run || token.IsCancellationRequested) return;
                Status.Text = p.stage == CopyStage.Writing ? "Крок 1 з 2  ·  Копіювання" : "Крок 2 з 2  ·  Звірка SHA-256";
                Progress.Value = p.bytes * 100.0 / item.Bytes.Value;
                Percent.Text = $"{Math.Floor(Progress.Value)} %";
                Note.Text = $"{Catalog.Format(p.bytes)} з {item.Size}";
            });
            var clock = Stopwatch.StartNew();
            void Report(CopyStage stage, long bytes)
            {
                if (bytes != 0 && bytes != item.Bytes && clock.ElapsedMilliseconds < 100) return;
                progress.Report((stage, bytes));
                clock.Restart();
            }
            try
            {
                VerifiedCopy result;
                await io.WaitAsync(token);
                try { result = await Task.Run(() => VerifiedCopy.Run(reader, item, destination, token, Report), token); }
                finally { io.Release(); }
                complete = true;
                Destination.Text = result.FilePath;
                Destination.ToolTip = result.FilePath;
                Status.Foreground = new SolidColorBrush(Color.FromRgb(7, 109, 97));
                Status.Text = "Копію збережено й перевірено";
                Note.Text = $"Розмір і SHA-256 збігаються ({item.Bytes:N0} Б). " +
                    (result.DateWarning ?? "Дата створення на ПК — " + MediaDates.Display(result.GalleryUtc));
                OriginalHash.Text = result.SourceHash;
                SavedHash.Text = result.CopyHash;
                Hashes.Visibility = Visibility.Visible;
            }
            catch (OperationCanceledException)
            {
                Status.Text = "Копіювання зупинено";
                Note.Text = "Готову копію не створено. Можна почати знову.";
            }
            catch (Exception ex)
            {
                Status.Foreground = new SolidColorBrush(Color.FromRgb(151, 67, 18));
                Status.Text = "Копію не збережено";
                Note.Text = ex is CopyException ? ex.Message :
                    ex is UnauthorizedAccessException ? "Немає доступу до файла або папки. Перевір дозволи." :
                    ex is COMException || ex is InvalidDataException ? "Перевір USB-з’єднання, розблокуй телефон і повтори сканування." :
                    ex is PathTooLongException ? "Шлях надто довгий. Вибери папку ближче до кореня диска." :
                    $"Перевір джерело, підключення й місце на диску. Повтори сканування. Код помилки 0x{ex.HResult:X8}.";
            }
            finally
            {
                stop = null;
                run.Dispose();
                Progress.Visibility = Visibility.Collapsed;
                Percent.Text = "";
                Done.IsEnabled = true;
                Browse.IsEnabled = Transfer.IsEnabled = !complete;
                Transfer.Content = "Копіювати";
                if (complete) Transfer.Visibility = Visibility.Collapsed;
            }
        }
    }
}
