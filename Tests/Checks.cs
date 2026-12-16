using System;
using System.IO;
using System.Threading;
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

    static void Render(System.Windows.Window window, string output)
    {
        var grid=(System.Windows.Controls.Grid)window.Content;
        var size=new System.Windows.Size(1010,650);
        grid.Measure(size);
        grid.Arrange(new System.Windows.Rect(size));
        grid.UpdateLayout();
        grid.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(()=>{}));
        grid.UpdateLayout();
        var image=new RenderTargetBitmap(1010,650,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        var visual=new System.Windows.Media.DrawingVisual();
        using(var dc=visual.RenderOpen())
        {
            dc.DrawRectangle(window.Background,null,new System.Windows.Rect(size));
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(grid),null,new System.Windows.Rect(24,18,962,614));
        }
        image.Render(visual);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using(var file=File.Create(output)) png.Save(file);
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

    // Optional integration fixture generated on a dedicated Android emulator.
    static void VerifyEmulatorExport()
    {
        var nested = Scan(new FolderSource(Path.GetFullPath("qa-03")));
        var report = Comparison.Read(nested.Reports.Single().Id, nested);
        Check(nested.Albums.Count==9 && nested.ImageCount==6 && nested.VideoCount==2 &&
            nested.Albums.Where(a=>a.InDcim).Sum(a=>a.Count)==4 && report.FullAccess &&
            report.Matched==8 && report.Differences.Count==0,
            "The updated Android export matches nested DCIM, WhatsApp, Background Eraser and cache filters on Windows");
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
                    Render(window,"exercise.png");
                    var picture = new FolderSource(root).Preview(Path.GetFullPath("exercise.png"));
                    Check(picture != null && picture.IsFrozen && picture.PixelWidth==480, "Preview decoded off the original stream");
                    window.Display(Scan(new Sample()));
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
                    if (args.Contains("--qa")) VerifyEmulatorExport();
                }
                Check(File.Exists(Path.Combine(root,"Download/document.pdf")) && Directory.GetFiles(root,"*",SearchOption.AllDirectories).Length==5,"Input files retained");
                if (args.Contains("--ui")) CheckDuplicateDialog(root);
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
