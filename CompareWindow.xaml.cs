using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace PhoneGallery
{
    public partial class CompareWindow : Window
    {
        readonly Catalog catalog;
        readonly PhoneSource phone;
        readonly SemaphoreSlim io;
        bool busy;
        internal bool ValidTargets { get; private set; }
        bool Partial => catalog.Skipped>0 || catalog.Stopped;
        static readonly Brush Warning = new SolidColorBrush(Color.FromRgb(151,67,18));
        static readonly Brush Success = new SolidColorBrush(Color.FromRgb(6,104,86));

        internal CompareWindow(Catalog data, PhoneSource device, SemaphoreSlim gate, string total, string videos)
        {
            InitializeComponent();
            catalog=data;
            phone=device;
            io=gate;
            ScanInfo.Text=$"Сканування ПК    ·    {data.Items.Count:N0} медіафайлів    ·    {data.ImageCount:N0} фото    ·    {data.VideoCount:N0} відео";
            TargetTotal.Text=total;
            TargetVideos.Text=videos;
            Recount(this, null);
            Reports.ItemsSource=data.Reports;
            if (data.Reports.Count==1) Reports.SelectedIndex=0;
            Flags.Text=Partial ? "Сканування ПК неповне. Перевір попередження." : "";
            RefreshControls();
            Closing += (s,e)=> { if (busy) e.Cancel=true; };
        }

        static bool Parse(string text, out int value)
        {
            string digits=new string(text.Where(c=>!char.IsWhiteSpace(c)).ToArray());
            return int.TryParse(digits, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out value);
        }

        static string Offset(int actual,int target) => (actual-target).ToString("+#,0;-#,0;0");

        void Recount(object sender,RoutedEventArgs e)
        {
            if (catalog==null) return;
            Delta.Foreground=Warning;
            ValidTargets=false;
            DerivedPhotos.Text="";
            if (string.IsNullOrWhiteSpace(TargetTotal.Text) && string.IsNullOrWhiteSpace(TargetVideos.Text))
            {
                ValidTargets=true;
                Delta.Foreground=Foreground;
                Delta.Text="Можеш ввести кількість локальних файлів з Android або відразу звірити список нижче.";
                return;
            }
            bool byType=!string.IsNullOrWhiteSpace(TargetVideos.Text);
            int videos=0;
            if (!Parse(TargetTotal.Text,out int total) || (byType && (!Parse(TargetVideos.Text,out videos) || videos>total)))
            {
                Delta.Text="Введи цілі невід’ємні числа. Кількість відео не може перевищувати загальну.";
                return;
            }
            ValidTargets=true;
            int photos=total-videos;
            if (byType) DerivedPhotos.Text=$"Фото — {photos:N0}";
            bool same=catalog.Items.Count==total && (!byType || catalog.VideoCount==videos);
            if (same)
            {
                Delta.Text=Partial ? "Числа збігаються, але сканування ПК неповне." :
                    "Кількість збігається. Звірка окремих файлів — нижче.";
                if (!Partial) Delta.Foreground=Success;
                return;
            }
            bool close=Math.Abs(catalog.Items.Count-total)<=20 &&
                (!byType || (Math.Abs(catalog.ImageCount-photos)<=20 && Math.Abs(catalog.VideoCount-videos)<=20));
            Delta.Text=$"ПК мінус орієнтир    ·    Усього {Offset(catalog.Items.Count,total)}" +
                (byType ? $"    ·    Фото {Offset(catalog.ImageCount,photos)}    ·    Відео {Offset(catalog.VideoCount,videos)}" : "") +
                (Partial ? "    ·    Неповне сканування" : close ? "    ·    У межах ±20" : "    ·    Понад ±20");
            if (close && !Partial) Delta.Foreground=Foreground;
        }

        void ReportChanged(object sender,RoutedEventArgs e)
        {
            if (catalog==null) return;
            Differences.ItemsSource=null;
            Watermark.Visibility=Visibility.Visible;
            Watermark.Text="Тут з’являться відмінності між двома списками.";
            Result.Text="Щоб звірити вибраний список, натисни «Зчитати з USB».";
            Result.Foreground=Foreground;
            Breakdown.Text="Зіставляємо шляхи, імена, типи та розміри файлів.";
            Breakdown.ToolTip=null;
            Flags.Text=Partial ? "Сканування ПК неповне. Перевір попередження." : "";
            RefreshControls();
        }
        void RefreshControls()
        {
            bool available=phone!=null && catalog.Reports.Count>0;
            Reports.IsEnabled=available && !busy;
            NoReport.Visibility=Reports.SelectedIndex<0 ? Visibility.Visible : Visibility.Collapsed;
            NoReport.Text=available ? "Вибери список із Download" : "Список на USB не знайдено";
            UsbButton.IsEnabled=available && Reports.SelectedIndex>=0 && !busy;
            OpenButton.IsEnabled=Done.IsEnabled=!busy;
        }

        async void UsbClick(object sender,RoutedEventArgs e)
        {
            if (phone!=null && Reports.SelectedItem is ExportFile file)
                await ReadAsync(()=>phone.ReadReport(file,catalog),file.Path);
        }

        async void LocalClick(object sender,RoutedEventArgs e)
        {
            var dialog=new OpenFileDialog { Filter="Список Phone Gallery (*.json)|*.json", Title="Вибери список з телефона" };
            if (dialog.ShowDialog(this)!=true) return;
            string file=dialog.FileName;
            await ReadAsync(()=>Comparison.Read(file,catalog), Path.GetFileName(file));
        }

        internal async Task ReadAsync(Func<Comparison> read,string label)
        {
            if (busy) return;
            busy=true;
            RefreshControls();
            Differences.ItemsSource=null;
            Watermark.Visibility=Visibility.Visible;
            Watermark.Text="Порівнюю файли…";
            Result.Text="Читаю список…";
            Result.Foreground=Foreground;
            Breakdown.Text=Flags.Text="";
            await io.WaitAsync();
            try
            {
                var data=await Task.Run(read);
                Present(data,label);
            }
            catch (Exception ex)
            {
                Result.Foreground=Warning;
                Result.Text="Не вдалося прочитати список.";
                Breakdown.Text=ex is InvalidDataException ? ex.Message :
                    "Перевір підключення або скопіюй JSON на ПК та відкрий його з диска.";
                Breakdown.ToolTip=ex.Message;
                Watermark.Text="Звірку не виконано.";
            }
            finally { io.Release(); busy=false; RefreshControls(); }
        }

        internal void Present(Comparison data,string label)
        {
            bool incomplete=Partial || !data.FullAccess;
            bool same=data.Differences.Count==0;
            bool empty=catalog.Items.Count==0 && data.ImageCount+data.VideoCount==0;
            Result.Text=incomplete ? "Звірка неповна" : empty ? "Обидва списки порожні" :
                same ? "Списки збігаються за шляхом, назвою, типом і розміром" : $"Розбіжностей — {data.Differences.Count:N0}";
            Result.Text+=$"    ·    Збігів — {data.Matched:N0}";
            Result.Foreground=!incomplete && !empty && same ? Success : Warning;
            Breakdown.Text=$"{label}    ·    Усього {data.ImageCount+data.VideoCount:N0}    ·    {data.ImageCount:N0} фото, {data.VideoCount:N0} відео\nЛише на телефоні — {data.Missing:N0}   ·   Лише у скануванні ПК — {data.Extra:N0}   ·   Тип чи розмір різні — {data.Changed:N0}   ·   Без розміру — {data.UnknownSize:N0}";
            Breakdown.ToolTip=label;
            Flags.Text=(Partial ? "Сканування ПК неповне. " : "") +
                (data.FullAccess ? "" : "На Android доступ обмежено або виникли помилки.");
            Differences.ItemsSource=data.Differences;
            Watermark.Visibility=same ? Visibility.Visible : Visibility.Collapsed;
            Watermark.Text=incomplete || empty ? "Недостатньо даних для висновку про повноту." : "Відмінностей у вибраних списках немає.";
        }
    }
}
