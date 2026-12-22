using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using PhoneGallery;
using PhoneGallery.Wpd;

class Checks
{
    static int passed;
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception(label);
        Console.WriteLine("OK " + label);
        passed++;
    }

    sealed class Sample : ISource
    {
        public string Root => "root";
        public IEnumerable<Entry> Children(string id, Action<string> warn, CancellationToken token)
        {
            if (id == "private") throw new UnauthorizedAccessException();
            if (id == "root")
            {
                foreach (string storage in new[]{"internal","sd","private","root"})
                    yield return new Entry { Name = "Camera", Id = storage, Container = true };
                yield break;
            }
            yield return new Entry { Id = id+"1", Name = "A.JPG", Bytes = 100 };
            yield return new Entry { Id = id+"2", Name = "clip", Hint = MediaKind.Video, Bytes = 6000000000 };
            yield return new Entry { Id = id+"3", Name = "new.HEIC" };
        }
        public BitmapSource Preview(string id) => null;
        public void Dispose() { }
    }

    static Catalog Scan(ISource source, bool stop = false)
    {
        var result = new Catalog();
        result.Scan(source, new CancellationToken(stop), (a,b)=>{});
        return result;
    }

    static void Create(string root, string file, int size)
    {
        string path = Path.Combine(root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using (var stream = File.Create(path)) stream.SetLength(size);
    }

    static void Render(System.Windows.Window window, string output, int width = 1010, int height = 650)
    {
        var grid=(System.Windows.Controls.Grid)window.Content;
        var size=new System.Windows.Size(width,height);
        grid.Measure(size);
        grid.Arrange(new System.Windows.Rect(size));
        grid.UpdateLayout();
        grid.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(()=>{}));
        grid.UpdateLayout();
        var image=new RenderTargetBitmap(width,height,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        var visual=new System.Windows.Media.DrawingVisual();
        using(var dc=visual.RenderOpen())
        {
            dc.DrawRectangle(window.Background,null,new System.Windows.Rect(size));
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(grid),null,new System.Windows.Rect(24,18,width-48,height-36));
        }
        image.Render(visual);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using(var file=File.Create(output)) png.Save(file);
    }

    static void CheckCopyDialog(string root)
    {
        var source = new FolderSource(root);
        var item = Scan(source).Items.Single(i => i.Name == "photo1.jpg");
        var folder = Directory.CreateDirectory(Path.Combine(root, "preview")).FullName;
        var gate = new SemaphoreSlim(1,1);
        var dialog = new CopyWindow(item, source, gate);
        void Run(bool cancel = false)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            dialog.Dispatcher.BeginInvoke(new Action(async () => {
                try
                {
                    var task = dialog.RunAsync();
                    if (cancel)
                        dialog.Transfer.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    await task;
                }
                finally { frame.Continue = false; }
            }));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
        Check(!dialog.Transfer.IsEnabled && dialog.Browse.IsEnabled, "Choose a destination before copying");
        dialog.SelectFolder(folder);
        Check(dialog.Transfer.IsEnabled && dialog.Destination.Text == Path.Combine(folder,"photo1.jpg"),
            "Preview the file directly in the chosen folder before confirmation");
        gate.Wait();
        Run(true);
        Check(gate.CurrentCount == 0 && dialog.Status.Text.Contains("зупинено") && dialog.Transfer.IsEnabled &&
            !Directory.EnumerateFileSystemEntries(folder).Any(), "Cancel while the preview owns the device without releasing its lock");
        gate.Release();
        Run();
        Check(gate.CurrentCount == 1 && dialog.Status.Text.Contains("перевірено") &&
            dialog.OriginalHash.Text.Length == 64 && dialog.OriginalHash.Text == dialog.SavedHash.Text &&
            !dialog.Transfer.IsEnabled && File.Exists(Path.Combine(folder, "photo1.jpg")) &&
            !Directory.EnumerateDirectories(folder).Any(),
            "Copy after cancellation and report both hashes in the window");
        Render(dialog, "verified.png", 674, 486);
        dialog.Close();
        dialog = new CopyWindow(item, source, gate);
        dialog.SelectFolder(folder);
        Run();
        Check(dialog.Note.Text.Contains("зайняте") && dialog.Browse.IsEnabled && dialog.Done.IsEnabled &&
            dialog.Hashes.Visibility == System.Windows.Visibility.Collapsed && gate.CurrentCount == 1,
            "The dialog reports conflicts and allows another destination");
        dialog.Close();
        gate.Dispose();
        source.Dispose();
    }

    static void Press(System.Windows.Controls.Button button)
    {
        if (!button.IsEnabled) throw new Exception("Unavailable button " + button.Name);
        button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    }

    static void RunWindow(Func<Task> action)
    {
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        var frame = new System.Windows.Threading.DispatcherFrame();
        Exception error = null;
        dispatcher.BeginInvoke(new Action(async () => {
            try { await action(); }
            catch (Exception ex) { error = ex; }
            finally { frame.Continue = false; }
        }));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        if (error != null) throw error;
    }

    static void CheckIncrementalBackupWindow(string root)
    {
        string work = Directory.CreateDirectory(Path.Combine(root, "backup-window")).FullName;
        string input = Directory.CreateDirectory(Path.Combine(work, "source")).FullName;
        string target = Directory.CreateDirectory(Path.Combine(work, "archive")).FullName;
        string history = Path.Combine(work, "index");
        var date = new DateTime(2020, 6, 14, 12, 0, 0, DateTimeKind.Utc);
        void Write(string folder, string name, params byte[] bytes)
        {
            string path = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, bytes);
            File.SetLastWriteTimeUtc(path, date);
        }

        Write(input, "DCIM/Camera/photo.jpg", 1, 2);
        Write(target, "photo.jpg", 1, 2);
        var main = new MainWindow();
        RunWindow(() => main.StartScan(() => new FolderSource(input), "Test source"));
        Check(main.BackupButton.IsEnabled, "A full local scan enables the normal backup window entry point");
        var window = main.CreateBackupWindow(history);
        RunWindow(() => window.PrepareAsync(input));
        Check(!window.CopyNew.IsEnabled && window.Details.Text.Contains("за межами"),
            "The backup window refuses to use the source as the archive");
        RunWindow(() => window.PrepareAsync(target));
        Check(!window.CopyNew.IsEnabled && window.ReconcileArchive.Visibility == System.Windows.Visibility.Visible &&
            window.Details.Text.Contains("Файлів для читання — 1") && Directory.GetFiles(target).Length == 1,
            "Selecting an old flat archive shows the reading estimate and requires confirmation");
        Check(window.QuickSearch.Visibility == System.Windows.Visibility.Visible,
            "The backup window offers a metadata-only alternative for an unindexed archive");
        Render(window, "backup-options.png", 850, 580);
        RunWindow(window.QuickAsync);
        window.SelectVisible();
        Check(!window.CopyNew.IsEnabled && window.Status.Text.Contains("без перевірки — 1") &&
            window.Items.Items.Count == 1, "An unverified name and size hit cannot be selected in quick mode");
        RunWindow(() => window.PrepareAsync(target));
        RunWindow(window.ReconcileAsync);
        Check(!window.CopyNew.IsEnabled && window.Status.Text.Contains("Уже в архіві — 1") &&
            File.GetLastWriteTimeUtc(Path.Combine(target, "photo.jpg")) == date,
            "The window reconciles an existing archive without changing its prior file");
        window.Close();

        Write(input, "Download/photo.jpg", 3, 4);
        Write(input, "Pictures/Other/old.jpg", 7, 8, 9);
        RunWindow(() => main.StartScan(() => new FolderSource(input), "Test source"));
        window = main.CreateBackupWindow(history);
        string quickTarget = Directory.CreateDirectory(Path.Combine(work, "quick-target")).FullName;
        Write(quickTarget, "photo.jpg", 1, 2);
        RunWindow(() => window.PrepareAsync(quickTarget));
        RunWindow(window.QuickAsync);
        Check(!window.CopyNew.IsEnabled && window.Status.Text.Contains("До копіювання — 1") &&
            window.Items.Items.Count == 3, "Quick results start unchecked and include excluded rows");
        Render(window, "backup-quick.png", 850, 580);
        window.SelectVisible();
        Check(window.CopyNew.IsEnabled && window.Details.Text.Contains("Позначено — 1"),
            "Only eligible quick rows can be checked");
        RunWindow(window.CopyAsync);
        Check(!window.CopyNew.IsEnabled && window.Status.Text.Contains("До копіювання — 0") &&
            File.Exists(Path.Combine(quickTarget, "old.jpg")) && Directory.GetFiles(quickTarget).Length == 2,
            "The quick backup window copies only the selected addition and refreshes the count");
        RunWindow(() => window.PrepareAsync(target));
        Check(!window.CopyNew.IsEnabled && window.Status.Text.Contains("До копіювання — 2") &&
            Directory.GetFiles(target).Length == 1, "The preview finds two additions and leaves both unchecked");
        window.FindFiles.Text = "photo";
        window.SelectVisible();
        Write(target, "photo (2).jpg", 11, 12);
        RunWindow(window.CopyAsync);
        Check(window.Details.Text.Contains("план змінився") && Directory.GetFiles(target).Length == 2,
            "A destination conflict after preview requires a fresh confirmation");
        RunWindow(() => window.PrepareAsync(target));
        window.SelectVisible();
        RunWindow(window.CopyAsync);
        Check(File.Exists(Path.Combine(target, "photo (3).jpg")) && !File.Exists(Path.Combine(target, "old.jpg")) &&
            window.Status.Text.Contains("До копіювання — 1"),
            "Search and visible selection transfer one chosen addition and leave the other pending");
        window.FindFiles.Clear();
        window.SelectVisible();
        RunWindow(window.CopyAsync);
        Check(!window.CopyNew.IsEnabled && window.Status.Text.Contains("Уже в архіві — 3") &&
            Directory.GetFiles(target).Length == 4 && File.ReadAllBytes(Path.Combine(target, "photo (3).jpg")).SequenceEqual(new byte[] { 3, 4 }) &&
            File.ReadAllBytes(Path.Combine(target, "old.jpg")).SequenceEqual(new byte[] { 7, 8, 9 }) &&
            File.ReadAllBytes(Path.Combine(target, "photo (2).jpg")).SequenceEqual(new byte[] { 11, 12 }) &&
            File.ReadAllBytes(Path.Combine(target, "photo.jpg")).SequenceEqual(new byte[] { 1, 2 }),
            "The confirmed plan writes only additions and keeps both occupied names intact");
        window.Close();
        main.Close();

        main = new MainWindow();
        RunWindow(() => main.StartScan(() => new FolderSource(input), "Test source"));
        window = main.CreateBackupWindow(history);
        RunWindow(() => window.PrepareAsync(target));
        Check(!window.CopyNew.IsEnabled && window.Status.Text.Contains("До копіювання — 0") &&
            Directory.GetFiles(target).Length == 4, "A fresh window and a rescan load history with zero new copies");
        window.Close();

        Write(input, "DCIM/Camera/resume.jpg", 21, 22, 23);
        using (var files = new FolderSource(input))
        {
            var scan = Scan(files);
            var session = new IncrementalBackupSession(files, scan.Albums.SelectMany(album => album.Files), history);
            var plan = session.Prepare(target, CancellationToken.None);
            try
            {
                session.Copy(plan, plan.Plan.ProposedCopies, CancellationToken.None, (_, __, name, stage) =>
                {
                    Write(target, name, 21, 22, 23);
                    throw new IOException("Simulated interruption after a final file is present.");
                });
            }
            catch (IOException) { }
        }
        RunWindow(() => main.StartScan(() => new FolderSource(input), "Test source"));
        window = main.CreateBackupWindow(history);
        RunWindow(() => window.PrepareAsync(target));
        Check(window.RecoverCopies.Visibility == System.Windows.Visibility.Visible && !window.CopyNew.IsEnabled &&
            window.Details.Text.Contains("Перервана передача — 1"),
            "The backup window offers a separate confirmation to verify an interrupted copy");
        RunWindow(window.RecoverAsync);
        Check(window.RecoverCopies.Visibility == System.Windows.Visibility.Collapsed &&
            window.Status.Text.Contains("Уже в архіві — 4") && Directory.GetFiles(target).Length == 5 &&
            File.GetLastWriteTimeUtc(Path.Combine(target, "resume.jpg")) == date,
            "Confirming recovery in the backup window verifies the file without rewriting it");
        window.Close();
        main.Close();
    }

    static void CheckBatchWindow(string root)
    {
        string input = Directory.CreateDirectory(Path.Combine(root,"phone")).FullName;
        string output = Directory.CreateDirectory(Path.Combine(root,"flat")).FullName;
        Create(input, "DCIM/Camera/photo.jpg", 2401);
        Create(input, "Download/photo.jpg", 1234);
        Create(input, "Pictures/Other/video.mp4", 3200);
        File.SetCreationTimeUtc(Path.Combine(input,"Download/photo.jpg"),new DateTime(2021,5,15,12,30,0,DateTimeKind.Utc));
        File.SetCreationTimeUtc(Path.Combine(input,"DCIM/Camera/photo.jpg"),new DateTime(2024,12,30,16,30,0,DateTimeKind.Utc));
        File.SetCreationTimeUtc(Path.Combine(input,"Pictures/Other/video.mp4"),new DateTime(2025,2,1,11,45,0,DateTimeKind.Utc));
        var main = new MainWindow();
        RunWindow(() => main.StartScan(() => new FolderSource(input), "Android"));
        Check(main.Files.Items.Count == 2, "The default gallery can leave a non-default album unchecked");
        main.Search.Text = "Camera";
        Press(main.MarkVisible);
        main.Search.Text = "Download";
        Press(main.MarkVisible);
        Check(main.CopySelection().Length == 2 && main.Files.Items.Count == 1, "Accumulate marks across search results");
        main.Search.Clear();
        main.Filter.SelectedIndex = 4;
        Check(main.Files.Items.Count == 2, "Review marked files across folders");
        Press(main.ClearMarks);
        Check(!main.CopyButton.IsEnabled && main.CopySelection().Length == 0, "Clear every mark and the single-row fallback");
        main.Filter.SelectedIndex = 1;
        main.Search.Text = "unmatched";
        Press(main.AllGallery);
        var chosen = main.CopySelection();
        Check(chosen.Length == 3 && chosen.All(f => f.Marked) && main.Files.Items.Count == 3 &&
            main.Search.Text == "" && main.Filter.SelectedIndex == 0 && main.Total.Text == "3" &&
            chosen.Count(i=>i.Kind==MediaKind.Video)==1 && main.CopyButton.IsEnabled,
            "One gallery button includes every scanned album and clears filters without starting I/O");
        Check(main.Files.Items.Cast<MediaItem>().Select(m => m.GalleryUtc.Value.Year).SequenceEqual(new[] { 2025,2024,2021 }),
            "The gallery sorts real dates newest first across folders and calendar years");
        Render(main,"selection.png");
        Press(main.ClearMarks);
        main.Close();
        using (var files = new FolderSource(input))
        using (var gate = new SemaphoreSlim(1,1))
        {
            var dialog = new BatchWindow(chosen, files, gate, true);
            Check(!dialog.Transfer.IsEnabled && dialog.Warning.Visibility == System.Windows.Visibility.Visible,
                "A partial scan warns the user before the gallery transfer");
            RunWindow(() => dialog.PrepareAsync(output));
            Check(dialog.Transfer.IsEnabled && dialog.List.Items.Count == 3 && !Directory.EnumerateFileSystemEntries(output).Any() &&
                dialog.List.Items.Cast<BatchRow>().Any(r => r.Target == "photo (2).jpg"),
                "Preview counts, space and unique flat names without copying data");
            Check(dialog.List.Items.Cast<BatchRow>().Select(r => r.Target).SequenceEqual(
                new[] { "video.mp4", "photo.jpg", "photo (2).jpg" }),
                "The copy queue keeps stable destination names in descending date order");
            Render(dialog,"batch.png",914,623);
            RunWindow(dialog.RunAsync);
            Check(Directory.GetFiles(output).Length==3 && !Directory.EnumerateDirectories(output).Any() &&
                dialog.List.Items.Cast<BatchRow>().All(row => row.Verified) && gate.CurrentCount == 1 &&
                dialog.Transfer.Visibility == System.Windows.Visibility.Collapsed,
                "Run the reviewed batch, verify all files and release the device");
            Check(dialog.Note.Text.Contains("датою створення") &&
                dialog.List.Items.Cast<BatchRow>().All(row => File.GetCreationTimeUtc(Path.Combine(output,row.Target)) == row.Item.GalleryUtc),
                "Each final batch file has its own date and the report explains Explorer sorting");
            Render(dialog,"completed.png",914,623);
            dialog.Close();
            var retry = new BatchWindow(chosen,files,gate,false);
            RunWindow(() => retry.PrepareAsync(output));
            RunWindow(retry.RunAsync);
            Check(retry.List.Items.Cast<BatchRow>().All(r => r.State == BatchState.Matched) &&
                Directory.GetFiles(output).Length==3, "The batch window verifies existing files on a retry");
            retry.Close();
            using (var file = File.OpenWrite(Path.Combine(output,"photo.jpg"))) file.WriteByte(77);
            var conflict = new BatchWindow(chosen,files,gate,false);
            RunWindow(() => conflict.PrepareAsync(output));
            RunWindow(conflict.RunAsync);
            conflict.Problems.IsChecked = true;
            conflict.Problems.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(conflict.Problems.Visibility == System.Windows.Visibility.Visible && conflict.List.Items.Count == 1 &&
                ((BatchRow)conflict.List.Items[0]).Result.Contains("SHA-256") && File.ReadAllBytes(Path.Combine(output,"photo.jpg"))[0] == 77,
                "The problems filter isolates an existing file with a different digest and leaves it untouched");
            conflict.Close();
            var undated = chosen.Single(i => i.Kind == MediaKind.Video);
            undated.Dates = default;
            var warnings = new BatchWindow(chosen,files,gate,false);
            RunWindow(() => warnings.PrepareAsync(Directory.CreateDirectory(Path.Combine(root,"no-date")).FullName));
            RunWindow(warnings.RunAsync);
            warnings.Problems.IsChecked = true;
            warnings.Problems.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(warnings.Problems.Visibility == System.Windows.Visibility.Visible && warnings.List.Items.Count == 1 &&
                ((BatchRow)warnings.List.Items[0]).DateWarning && ((BatchRow)warnings.List.Items[0]).Verified &&
                warnings.Note.Text.Contains("Перевір дати"),
                "An undated file remains verified but appears in the date warning report");
            warnings.Close();
        }
    }

    static void CheckDuplicateDialog(string root)
    {
        Create(root,"Pictures/sample/first.png",1200);
        Create(root,"Pictures/sample/copy.png",1200);
        Create(root,"Pictures/sample/third.png",1200);
        Create(root,"Pictures/sample/different.png",1200);
        using (var file = File.OpenWrite(Path.Combine(root,"Pictures/sample/different.png"))) file.WriteByte(9);
        using (var source = new FolderSource(Path.Combine(root,"Pictures/sample")))
        {
            var data = Scan(source);
            var dialog = new DuplicateWindow(data,source,new SemaphoreSlim(1));
            var frame = new System.Windows.Threading.DispatcherFrame();
            dialog.Dispatcher.BeginInvoke(new Action(async () => {
                try { await dialog.RunAsync(); }
                finally { frame.Continue = false; }
            }));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Check(dialog.Matches.Items.Count==3 && dialog.Totals.Items.Count==1 &&
                dialog.Summary.Text.Contains("Повторів — 2") && dialog.Summary.Text.Contains("Після групування — 2") &&
                data.Items.Count==4 && Directory.GetFiles(source.Root).Length==4,
                "The duplicate window groups a local stream by SHA-256 without changing files or selection");
            Render(dialog,"copies.png");
            dialog.Close();
        }
    }

    static void VerifyEmulatorExport(string root)
    {
        var nested = Scan(new FolderSource(Path.GetFullPath("qa-03")));
        var report = Comparison.Read(nested.Reports.Single().Id, nested);
        Check(nested.Albums.Count==9 && nested.ImageCount==6 && nested.VideoCount==2 &&
            nested.Albums.Where(a=>a.InDcim).Sum(a=>a.Count)==4 && report.FullAccess &&
            report.Matched==8 && report.Differences.Count==0,
            "The updated Android export matches nested DCIM, WhatsApp, Background Eraser and cache filters on Windows");
        using (var source = new FolderSource(Path.GetFullPath("qa-03")))
        {
            string destination = Directory.CreateDirectory(Path.Combine(root, "qa-copies")).FullName;
            foreach (var kind in new[] { MediaKind.Image, MediaKind.Video })
            {
                var item = nested.Items.First(i => i.Kind == kind);
                var copy = VerifiedCopy.Run(source, item, destination, CancellationToken.None, (s,n) => { });
                Check(copy.FilePath == Path.Combine(destination, item.Name) && !Directory.EnumerateDirectories(destination).Any() &&
                    File.ReadAllBytes(item.Id).SequenceEqual(File.ReadAllBytes(copy.FilePath)),
                    "Verify one emulator fixture byte for byte: " + kind);
            }
        }
        var data = Scan(new FolderSource(Path.GetFullPath("qa-storage")));
        Check(data.Items.Count==4 && data.Albums.Count==5 && data.Reports.Count>=1,
            "Emulator folder inventory and export detection");
        var compare = new CompareWindow(data, null, new SemaphoreSlim(1), "4", "1");
        foreach (var file in data.Reports)
        {
            var match = Comparison.Read(file.Id, data);
            Check(match.FullAccess && match.Matched==4 && match.Differences.Count==0, "Android JSON matches Windows scan");
            compare.Present(match, file.Path);
        }
        Render(compare,"match.png");
        compare.Close();
        var restricted = Directory.GetFiles("qa-partial/Download", "*.json")
            .Select(f=>Comparison.Read(f,data)).Single(c=>!c.FullAccess);
        Check(restricted.Matched==3 && restricted.Extra==1 && restricted.VideoCount==0,
            "Phone denies video access, limited inventory reaches desktop");
        var limited = new CompareWindow(data, null, new SemaphoreSlim(1), "4","1");
        limited.Present(restricted,"limited");
        Check(limited.Result.Text.Contains("неповна") && limited.Flags.Text.Contains("Android"),
            "Restricted Android export cannot produce full success on Windows");
        limited.Close();
        var picker = new AlbumWindow(data);
        Render(picker,"folders.png");
        picker.Close();
        data.Albums.Single(a=>a.Path=="Pictures/Telegram/").Included = false;
        data.Albums.Single(a=>a.Path=="Pictures/Other/").Included = true;
        data.ApplySelection();
        var changed = Comparison.Read(data.Reports[0].Id, data);
        Check(changed.Matched==3 && changed.Missing==1 && changed.Extra==1,"Detect wrong files despite equal counts");
        var diff = new CompareWindow(data, null, new SemaphoreSlim(1), "4", "1");
        diff.Present(changed, data.Reports[0].Path);
        Render(diff,"differences.png");
        diff.Close();
        data.Skipped++;
        var incomplete = new CompareWindow(data, null, new SemaphoreSlim(1), "4","1");
        incomplete.Present(changed,"sample");
        Check(incomplete.Result.Text.Contains("неповна") && incomplete.Delta.Text.Contains("неповне"),
            "Partial scan takes precedence over equal totals");
        incomplete.Close();
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            var root = Path.Combine(Path.GetTempPath(), "PhoneGallery-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                Check(Scan(new FolderSource(root)).Items.Count == 0, "Empty folder");
                Create(root,"DCIM/photo1.jpg",5000000);
                Create(root,"DCIM/photo2.JPG",4000000);
                Create(root,"Pictures/screenshot.png",2000000);
                Create(root,"Movies/video.mp4",100000000);
                Create(root,"Download/document.pdf",3000000);
                var report = Scan(new FolderSource(root));
                Check(report.ImageCount==3 && report.VideoCount==1 && report.Examined==9, "Nested folders, types and PDF excluded");
                Check(report.ImageBytes==11000000 && report.VideoBytes==100000000 && report.Skipped==0, "Exercise byte totals");
                Check(Scan(new FolderSource(Path.Combine(root,"DCIM"))).ImageBytes==9000000, "DCIM only");
                if (args.Contains("--ui"))
                {
                    var app=new App { ShutdownMode=System.Windows.ShutdownMode.OnExplicitShutdown };
                    var window=new MainWindow();
                    var dispatcher=System.Windows.Threading.Dispatcher.CurrentDispatcher;
                    var frame=new System.Windows.Threading.DispatcherFrame();
                    dispatcher.BeginInvoke(new Action(async ()=>{
                        try { await window.StartScan(()=>new FolderSource(root),"Phone"); }
                        finally { frame.Continue=false; }
                    }));
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                    Check(window.Files.Items.Count==4 && window.TotalSize.Text.StartsWith("111"),"Window counts and size");
                    window.Filter.SelectedIndex=2;
                    Check(window.Files.Items.Count==1,"Video filter");
                    window.Filter.SelectedIndex=3;
                    Check(window.Files.Items.Count==2 && window.Total.Text=="4","DCIM view leaves the total unchanged");
                    window.Filter.SelectedIndex=0;
                    window.Search.Text="pictureS";
                    Check(window.Files.Items.Count==1,"Search by folder");
                    window.Search.Clear();
                    Check(!window.CopyButton.IsEnabled, "Copy is disabled until a file is selected");
                    window.Files.SelectedIndex = 0;
                    Check(window.CopyButton.IsEnabled && window.Files.SelectionMode == System.Windows.Controls.DataGridSelectionMode.Single,
                        "A single selected media row enables copying");
                    Render(window,"exercise.png");
                    var picture = new FolderSource(root).Preview(Path.GetFullPath("exercise.png"));
                    Check(picture != null && picture.IsFrozen && picture.PixelWidth==480, "Preview decoded off the original stream");
                    window.Display(Scan(new Sample()));
                    window.Files.SelectedItem = window.Files.Items.Cast<MediaItem>().First(i => !i.Bytes.HasValue);
                    Check(!window.CopyButton.IsEnabled, "Unknown sizes cannot start copying");
                    Check(window.Issues.Visibility==System.Windows.Visibility.Visible && window.TotalSize.Text.StartsWith("≥"),"Warnings in UI");
                    window.Close();
                    var picker = new AlbumWindow(report);
                    picker.Find.Text = "DCIM";
                    Check(picker.List.Items.Count == 1, "Folder dialog filters by full path");
                    var row = (AlbumChoice)picker.List.Items[0];
                    row.Active = false;
                    picker.SaveChoices();
                    Check(report.Items.Count == 2 && report.ImageCount == 1 && report.ImageBytes == 2000000,
                        "Folder dialog commits the new totals");
                    picker.SelectAll(null,null);
                    picker.SaveChoices();
                    Check(picker.List.Items.Count==3 && report.Items.Count==4 && picker.Dcim.Text.Contains("— 2"),
                        "All folders clears a search filter and preserves the DCIM subtotal");
                    row.Active = false;
                    picker.SaveChoices();
                    picker.Close();
                    var compare = new CompareWindow(report, null, new SemaphoreSlim(1), "10 251", "1962");
                    Check(compare.ValidTargets && new string(compare.DerivedPhotos.Text.Where(char.IsDigit).ToArray())=="8289",
                        "Video count is a subset of the reference total");
                    compare.TargetTotal.Text = "1";
                    Check(!compare.ValidTargets, "Refuse a video count larger than the total");
                    compare.TargetVideos.Text = "1"; compare.TargetTotal.Text = "2";
                    Check(compare.Delta.Text.Contains("збігається"),"Live count check");
                    compare.TargetVideos.Clear();
                    compare.TargetTotal.Text="22";
                    Check(compare.ValidTargets && compare.Delta.Text.Contains("У межах ±20") && compare.DerivedPhotos.Text=="",
                        "An optional local total accepts the boundary without inventing photo or video counts");
                    compare.TargetTotal.Text="23";
                    Check(compare.Delta.Text.Contains("Понад ±20"),"Manual reference flags a difference over 20");
                    compare.TargetTotal.Text="22"; compare.TargetVideos.Text="22";
                    Check(compare.Delta.Text.Contains("Понад ±20"),"A category beyond the tolerance is still flagged");
                    compare.TargetTotal.Clear(); compare.TargetVideos.Clear();
                    Check(compare.ValidTargets && compare.Delta.Text.Contains("локальних"), "A manual target can be cleared");
                    compare.Close();
                }
                Check(File.Exists(Path.Combine(root,"Download/document.pdf")) && Directory.GetFiles(root,"*",SearchOption.AllDirectories).Length==5,"Input files retained");
                if (args.Contains("--ui") && args.Contains("--qa")) VerifyEmulatorExport(root);
                if (args.Contains("--ui")) CheckDuplicateDialog(root);
                if (args.Contains("--ui")) CheckCopyDialog(root);
                if (args.Contains("--ui")) CheckBatchWindow(root);
                if (args.Contains("--ui")) CheckIncrementalBackupWindow(root);
                CopyChecks.Run(root, Check);
                BatchChecks.Run(root, Check);
                DateChecks.Run(root, Check);
                BackupIndexChecks.Run(root, Check);
                IncrementalRecoveryChecks.Run(root, Check);
                ArchiveReconcilerChecks.Run(root, Check);
            }
            finally { Directory.Delete(root, true); }
            var sample = Scan(new Sample());
            Check(sample.ImageCount==4 && sample.VideoCount==2 && sample.VideoBytes==12000000000, "Two storage roots, repeated names and 64-bit sizes");
            Check(sample.Skipped==2 && sample.UnknownSizes==2,"Denied folder, loop and unavailable sizes");
            Check(Scan(new Sample(), true).Stopped, "Cancellation");
            Check(Formats.Identify("x.JPG.tmp", MediaKind.Other)==MediaKind.Other && Formats.Identify("x.DnG", MediaKind.Other)==MediaKind.Image, "Recognized final extension only");
            GalleryChecks.Run(Check);
            DuplicateChecks.Run(Check);
            ComparisonChecks.Run(Check);
            BackupPlannerChecks.Run(Check);
            var values = PhoneSource.Options();
            try
            {
                var access = new Key("204D9F0C-2292-4080-9F42-40664E70F859",9);
                Check(values.GetUInt(ref access,out uint mode)==0 && mode==0x80000000,"WPD read-only client");
                string fmt="EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C";
                var size=new Key(fmt,11); var type=new Key(fmt,7); var name=new Key(fmt,4);
                var video = new Guid("9261B03C-3D78-4519-85E3-02C5E1F50BB9");
                values.SetString(ref name,"V"); values.SetULong(ref size,7000000000); values.SetGuid(ref type,ref video);
                var v=PhoneSource.Parse("sample",values);
                Check(v.Name=="V" && v.Hint==MediaKind.Video && v.Bytes==7000000000, "Native WPD property bag round trip");
                var hidden = new Key(fmt,9);
                values.SetBool(ref hidden, 1);
                Check(!v.Hidden && PhoneSource.Parse("hidden",values).Hidden, "Native WPD hidden attribute");
            }
            finally { Marshal.ReleaseComObject(values); }
            Console.WriteLine($"{passed} checks passed");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.ToString()); return 1; }
    }
}
