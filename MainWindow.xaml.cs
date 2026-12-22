using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;

namespace PhoneGallery
{
    public partial class MainWindow : Window
    {
        readonly DispatcherTimer deviceDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
        readonly SemaphoreSlim io = new SemaphoreSlim(1,1);
        ISource current;
        Catalog report;
        CancellationTokenSource stop;
        int selection;
        bool searching, pending, closed;
        string sourceName = "";
        string expectedTotal = "", expectedVideos = "";

        public MainWindow()
        {
            InitializeComponent();
            Loaded += (s,e) => {
                HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(OnSystemMessage);
                RefreshDevices();
            };
            deviceDelay.Tick += (s,e)=> { deviceDelay.Stop(); RefreshDevices(); };
            Closed += (s,e) => {
                closed = true; deviceDelay.Stop(); stop?.Cancel(); selection++;
                if (stop == null) ReleaseSource();
            };
        }

        IntPtr OnSystemMessage(IntPtr hwnd, int message, IntPtr wparam, IntPtr lparam, ref bool handled)
        {
            if (message == 0x0219) // WM_DEVICECHANGE
            {
                deviceDelay.Stop();
                deviceDelay.Start();
            }
            return IntPtr.Zero;
        }

        async void RefreshDevices()
        {
            if (closed) return;
            if (searching || stop != null) { pending = true; return; }
            searching = true;
            UpdateControls();
            try
            {
                string before = (Devices.SelectedItem as DeviceInfo)?.Id;
                var list = await Task.Run(PhoneSource.Find);
                Devices.ItemsSource = list;
                Devices.SelectedItem = list.FirstOrDefault(x=>x.Id==before) ?? list.FirstOrDefault();
                if (report==null && stop==null)
                {
                    bool found = list.Count>0;
                    Status.Text = found ? "Перевір вибраний пристрій і натисни «Сканувати»." : "Очікую на підключення телефона. Якщо він уже підключений, натисни «Оновити».";
                    EmptyTitle.Text = found ? "Пристрій знайдено" : "Підключи телефон через USB";
                    EmptyHelp.Text = found ? "Сканування покаже файли, доступні Windows. Оригінали залишаться на телефоні." :
                        "Розблокуй телефон і вибери «Передавання файлів». Також можна перевірити папку на комп’ютері.";
                }
                else if (current is PhoneSource && before!=null && !list.Any(d=>d.Id==before))
                    Status.Text = "Телефон від’єднано. Список відображає попереднє сканування.";
            }
            catch (Exception ex) { Status.Text = "Помилка WPD · " + ex.Message; }
            finally { searching=false; UpdateControls(); SchedulePending(); }
        }

        void SchedulePending()
        {
            if (pending && !closed) { pending=false; deviceDelay.Start(); }
        }

        void UpdateControls()
        {
            bool busy = stop!=null;
            bool available = Devices.SelectedItem!=null;
            NoPhone.Visibility = available ? Visibility.Collapsed : Visibility.Visible;
            ScanButton.Content = busy ? "Зупинити" : "Сканувати";
            ScanButton.IsEnabled = busy ? !stop.IsCancellationRequested : available && !searching;
            Devices.IsEnabled = !busy && !searching && available;
            RefreshButton.IsEnabled = !busy && !searching;
            FolderButton.IsEnabled = !busy;
            Busy.IsIndeterminate = busy;
            Busy.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
            UpdateCopyButton();
        }

        internal MediaItem[] CopySelection()
        {
            var marked = report?.Items.Where(m => m.Marked).ToArray() ?? Array.Empty<MediaItem>();
            if (marked.Length == 0 && Files.SelectedItem is MediaItem single) return new[] { single };
            return marked;
        }

        void UpdateCopyButton()
        {
            if (CopyButton == null) return;
            var items = CopySelection();
            AllGallery.IsEnabled = report?.Albums.Count > 0;
            MarkVisible.IsEnabled = report != null && Files.Items.Count > 0;
            ClearMarks.IsEnabled = items.Length > 0;
            long bytes = items.Sum(m => m.Bytes ?? 0);
            string prefix = items.Any(m => !m.Bytes.HasValue) ? "≥ " : "";
            MarkedSummary.Text = items.Length == 0 ? "Вибрано 0" :
                $"Вибрано {items.Length:N0}  ·  {prefix}{Catalog.Format(bytes)}";
            MarkedSummary.ToolTip = "Позначки зберігаються під час пошуку. Фільтр «Вибрані» показує позначені файли.";
            string reason = null;
            if (stop != null || searching) reason = "Дочекайся завершення пошуку.";
            else if (items.Length == 0 || !(current is IContentReader)) reason = "Познач потрібні файли або вибери один рядок.";
            else if (current is PhoneSource phone && phone.DeviceId != (Devices.SelectedItem as DeviceInfo)?.Id)
                reason = "Підключи телефон і повтори сканування.";
            else if (items.Length == 1 && !(items[0].Bytes > 0)) reason = "Файл порожній або розмір невідомий. Повтори сканування.";
            CopyButton.IsEnabled = reason == null;
            CopyButton.ToolTip = reason ?? "Вибрати папку на ПК і перевірити перелік перед копіюванням.";
            if (BackupButton != null)
                BackupButton.IsEnabled = CanBackup();
        }

        private bool CanBackup() => stop == null && !searching && report != null &&
            !report.Stopped && report.Skipped == 0 && current is IContentReader &&
            (!(current is PhoneSource phone) || phone.DeviceId == (Devices.SelectedItem as DeviceInfo)?.Id);

        internal IncrementalBackupWindow CreateBackupWindow(string indexDirectory = null)
        {
            if (!CanBackup()) return null;
            var items = report.Albums.SelectMany(album => album.Files).ToArray();
            if (items.Any(item => string.IsNullOrWhiteSpace(item.StorageId)))
                throw new CopyException("Не вдалося визначити сховище частини файлів. Повтори сканування.");
            var session = new IncrementalBackupSession(current, items, indexDirectory);
            return new IncrementalBackupWindow(session, io, sourceName);
        }

        private void BackupClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var window = CreateBackupWindow();
                if (window == null) return;
                window.Owner = this;
                window.ShowDialog();
            }
            catch (Exception ex) when (ex is CopyException || ex is ArgumentException || ex is System.IO.IOException)
            {
                MessageBox.Show(this, ex is CopyException ? ex.Message : "Не вдалося підготувати джерело. Повтори сканування.",
                    "Резервне копіювання", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        void SelectGallery(object sender, RoutedEventArgs e)
        {
            if (report == null) return;
            foreach (var album in report.Albums) album.Included = true;
            report.ApplySelection();
            foreach (var item in report.Items) item.Marked = true;
            Search.Clear();
            Filter.SelectedIndex = 0;
            Display(report);
        }

        void SelectVisible(object sender, RoutedEventArgs e)
        {
            foreach (MediaItem item in Files.Items) item.Marked = true;
            Files.Items.Refresh();
            UpdateCopyButton();
        }

        void ClearSelection(object sender, RoutedEventArgs e)
        {
            foreach (var item in report.Items) item.Marked = false;
            Files.SelectedIndex = -1;
            if (Filter.SelectedIndex == 4) Filter.SelectedIndex = 0;
            Files.Items.Refresh();
            UpdateCopyButton();
        }

        void MarkChanged(object sender, RoutedEventArgs e)
        {
            if (!report.Items.Any(m => m.Marked)) Files.SelectedIndex = -1;
            if (Filter.SelectedIndex == 4) ApplyFilter();
            else UpdateCopyButton();
        }

        void CopyClick(object sender, RoutedEventArgs e)
        {
            if (!CopyButton.IsEnabled || !(current is IContentReader reader)) return;
            var items = CopySelection();
            if (items.Length == 1) new CopyWindow(items[0], reader, io) { Owner = this }.ShowDialog();
            else if (items.Length > 1)
                new BatchWindow(items, reader, io, report.Stopped || report.Skipped > 0) { Owner = this }.ShowDialog();
        }

        void RefreshClick(object sender, RoutedEventArgs e) => RefreshDevices();
        void DeviceChanged(object sender, SelectionChangedEventArgs e) => UpdateControls();
        async void ScanClick(object sender, RoutedEventArgs e)
        {
            if (stop != null)
            {
                stop.Cancel();
                Status.Text = "Зупиняю після поточного запиту…";
                UpdateControls(); return;
            }
            if (Devices.SelectedItem is DeviceInfo d) await StartScan(()=>new PhoneSource(d.Id), d.Name);
        }

        async void FolderClick(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description="Вибери локальну папку для сканування", ShowNewFolderButton=false })
            {
                if (dialog.ShowDialog()!=System.Windows.Forms.DialogResult.OK) return;
                string path=dialog.SelectedPath;
                await StartScan(()=>new FolderSource(path),path);
            }
        }

        async void ReleaseSource()
        {
            var previous=current; current=null;
            if (previous==null) return;
            await io.WaitAsync();
            try { await Task.Run(previous.Dispose); }
            catch (Exception) { /* A disconnected device may reject Close. */ }
            finally { io.Release(); }
        }

        internal async Task StartScan(Func<ISource> open, string name)
        {
            if (stop!=null) return;
            var cancellation=stop=new CancellationTokenSource();
            var token=cancellation.Token;
            var data=new Catalog();
            report=null;
            AlbumButton.IsEnabled=CompareButton.IsEnabled=Repeats.IsEnabled=false;
            AlbumButton.Content="Папки";
            selection++;
            Files.ItemsSource=null;
            ReleaseSource();
            Search.Clear(); Filter.SelectedIndex=0;
            Heading.Text="Медіафайли";
            Photos.Text=Videos.Text=Total.Text=PhotoSize.Text=VideoSize.Text=TotalSize.Text="—";
            Issues.Visibility=Visibility.Collapsed;
            Empty.Visibility=Visibility.Visible;
            EmptyTitle.Text="Сканування…"; EmptyHelp.Text="Читаю назви, типи та розміри файлів.";
            Status.Text=name; sourceName=name;
            UpdateControls();
            var progress=new Progress<(int examined,int media)>(p=>{
                if (stop==cancellation && !token.IsCancellationRequested)
                    EmptyHelp.Text=$"Переглянуто об’єктів — {p.examined:N0}    ·    Знайдено медіа — {p.media:N0}";
            });
            await io.WaitAsync();
            try
            {
                await Task.Run(()=>{
                    token.ThrowIfCancellationRequested();
                    current=open();
                    data.Scan(current, token, (a,b)=>((IProgress<(int,int)>)progress).Report((a,b)));
                    if (current is PhoneSource phone && phone.Roots==0 && !data.Stopped)
                        data.Warn("Немає доступних сховищ. Розблокуй телефон і ввімкни передавання файлів.");
                });
            }
            catch (OperationCanceledException) { data.Stopped=true; }
            catch (Exception ex) { data.Warn(ex.Message); data.Stopped=true; }
            finally
            {
                io.Release();
                stop=null; cancellation.Dispose();
                if (closed) ReleaseSource();
                else { Display(data); UpdateControls(); SchedulePending(); }
            }
        }

        internal void Display(Catalog data)
        {
            report=data;
            foreach (var album in data.Albums.Where(a => !a.Included))
                foreach (var item in album.Files) item.Marked = false;
            AlbumButton.IsEnabled=data.Albums.Count>0;
            AlbumButton.Content=$"Папки · {data.Albums.Count(a=>a.Included)} з {data.Albums.Count}";
            CompareButton.IsEnabled=true;
            Repeats.IsEnabled=current is IContentReader && data.Items.Count>1;
            Photos.Text=data.ImageCount.ToString("N0"); Videos.Text=data.VideoCount.ToString("N0");
            Total.Text=data.Items.Count.ToString("N0");
            PhotoSize.Text=Catalog.Format(data.ImageBytes); VideoSize.Text=Catalog.Format(data.VideoBytes);
            TotalSize.Text=Catalog.Format(data.ImageBytes+data.VideoBytes);
            if (data.UnknownSizes>0)
            {
                if (data.Items.Any(i=>!i.Bytes.HasValue && i.Kind==MediaKind.Image)) PhotoSize.Text="≥ "+PhotoSize.Text;
                if (data.Items.Any(i=>!i.Bytes.HasValue && i.Kind==MediaKind.Video)) VideoSize.Text="≥ "+VideoSize.Text;
                TotalSize.Text="≥ "+TotalSize.Text;
            }
            bool partial=data.Stopped || data.Skipped>0;
            string state=data.Stopped ? "Зупинено" : partial ? "Неповний результат" : "Сканування завершено";
            Status.Text=$"{state}   ·   Пропущено службових папок — {data.ExcludedFolders:N0}   ·   Попереджень — {data.Skipped}   ·   Невідомий розмір — {data.UnknownSizes}";
            if (data.Reports.Count>0 && current is PhoneSource)
                Status.Text += "   ·   Є список Android";
            Status.ToolTip=Status.Text;
            Issues.Visibility=data.Skipped>0 ? Visibility.Visible : Visibility.Collapsed;
            Files.ItemsSource=data.Items;
            using (Files.Items.DeferRefresh())
            {
                Files.Items.SortDescriptions.Clear();
                Files.Items.SortDescriptions.Add(new SortDescription(nameof(MediaItem.GalleryUtc), ListSortDirection.Descending));
                Files.Items.SortDescriptions.Add(new SortDescription(nameof(MediaItem.Name), ListSortDirection.Ascending));
            }
            foreach (var column in Files.Columns) column.SortDirection = null;
            DateColumn.SortDirection = ListSortDirection.Descending;
            Files.SelectedIndex=-1;
            ApplyFilter();
        }

        void AlbumsClick(object sender, RoutedEventArgs e)
        {
            if (report==null) return;
            var dialog=new AlbumWindow(report) { Owner=this };
            if (dialog.ShowDialog()==true)
            {
                Search.Clear(); Filter.SelectedIndex=0;
                Display(report);
            }
        }

        void RepeatsClick(object sender, RoutedEventArgs e)
        {
            if (report==null || !(current is IContentReader reader)) return;
            new DuplicateWindow(report,reader,io) { Owner=this }.ShowDialog();
        }

        void CompareClick(object sender, RoutedEventArgs e)
        {
            if (report==null) return;
            var dialog = new CompareWindow(report, current as PhoneSource, io, expectedTotal, expectedVideos) { Owner=this };
            dialog.ShowDialog();
            if (dialog.ValidTargets)
            {
                expectedTotal=dialog.TargetTotal.Text;
                expectedVideos=dialog.TargetVideos.Text;
            }
        }

        void FilterChanged(object sender, RoutedEventArgs e) { if (Files!=null) ApplyFilter(); }
        void ApplyFilter()
        {
            Placeholder.Visibility=Search.Text.Length>0?Visibility.Collapsed:Visibility.Visible;
            if (report==null) return;
            int type=Filter.SelectedIndex;
            string query=Search.Text.Trim();
            var view=CollectionViewSource.GetDefaultView(report.Items);
            view.Filter=o=>{
                var m=(MediaItem)o;
                bool show = type == 4 ? m.Marked : type == 3 ? GalleryRules.InDcim(m.RelativeFolder) : type <= 0 || (int)m.Kind == type;
                return show && (query.Length==0 ||
                    m.Name.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0 ||
                    m.Folder.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0);
            };
            int count=Files.Items.Count;
            UpdateCopyButton();
            Heading.Text=$"{count:N0} з {report.Items.Count:N0}   ·   {sourceName}";
            Heading.ToolTip=sourceName;
            Empty.Visibility=count==0?Visibility.Visible:Visibility.Collapsed;
            EmptyTitle.Text=report.Items.Count>0?"Збігів немає":report.Stopped||report.Skipped>0?"Сканування неповне":"Медіафайлів не знайдено";
            EmptyHelp.Text=report.Items.Count>0?"Зміни запит або фільтр.":
                report.Albums.Count>0 ? "Натисни «Папки», щоб вибрати інші папки з медіа." :
                "Перевір вибране джерело та дозвіл на передавання файлів.";
        }

        async void MediaSelected(object sender, SelectionChangedEventArgs e)
        {
            UpdateCopyButton();
            int version=++selection;
            Preview.Source=null;
            var item=Files.SelectedItem as MediaItem;
            SelectedName.Text=item?.Name??"";
            Details.Text=item==null?"":item.Folder+Environment.NewLine+(item.Bytes.HasValue?item.Bytes.Value.ToString("N0")+" Б":"Розмір невідомий");
            PreviewHelp.Text=item==null?"Вибери файл зі списку":"Завантажую…";
            var source=current;
            if (item==null || source==null) return;
            await Task.Delay(170);
            if (selection!=version || closed) return;
            await io.WaitAsync();
            try
            {
                if (selection!=version || closed) return;
                var image=await Task.Run(()=>source.Preview(item.Id));
                if (version!=selection) return;
                Preview.Source=image;
                PreviewHelp.Text=image==null?"Мініатюра недоступна":"";
            }
            catch (Exception) { if (version==selection) PreviewHelp.Text="Мініатюра недоступна"; }
            finally { io.Release(); }
        }

        void ShowIssues(object sender, RoutedEventArgs e)
        {
            var box=new TextBox { Text=string.Join(Environment.NewLine+Environment.NewLine,report.Warnings),
                IsReadOnly=true, TextWrapping=TextWrapping.Wrap, Padding=new Thickness(16), VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
            new Window { Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner, Width=580,Height=350,
                Title=$"Попередження · показано {report.Warnings.Count} із {report.Skipped}", Content=box }.ShowDialog();
        }
    }
}
