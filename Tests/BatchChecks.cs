using System;
using System.IO;
using System.Linq;
using System.Threading;
using PhoneGallery;

internal static class BatchChecks
{
    sealed class SampleReader : IContentReader
    {
        public int Calls;
        public int DisconnectAt;
        public long ReadContent(MediaItem item, Stream sink, CancellationToken token)
        {
            Calls++;
            sink.WriteByte((byte)item.Id[0]);
            if (Calls == DisconnectAt) throw new IOException("USB disconnected");
            sink.WriteByte(42);
            return 2;
        }
    }

    static MediaItem Media(string folder, string name, long? size = 2) =>
        new MediaItem { Folder = folder, Id = folder + name, Name = name, Bytes = size, Kind = MediaKind.Image };

    internal static void Run(string root, Action<bool,string> check)
    {
        var none = CancellationToken.None;
        string folder = Directory.CreateDirectory(Path.Combine(root,"queue")).FullName;
        var items = new[] { Media("Camera/", "a.jpg"), Media("Download/", "A.JPG"), Media("Pictures/", "a (2).jpg") };
        var first = new BatchPlan(items, folder, none);
        var reversed = new BatchPlan(items.Reverse().ToArray(), folder, none);
        check(first.CanRun && first.Required == 6 && first.Renamed == 1 && first.Rows[1].Target == "A (3).JPG" &&
            first.Rows.Select(r=>r.Target).SequenceEqual(reversed.Rows.Select(r=>r.Target)),
            "Batch names are deterministic, case insensitive and preserve existing numeric source names");
        var reader = new SampleReader();
        using (var stop = new CancellationTokenSource())
        {
            bool cancelled = false;
            try
            {
                first.Run(reader, stop.Token, (i,row,stage,n,total) => {
                    if (i == 2 && stage == CopyStage.Verifying && n > 0) stop.Cancel();
                });
            }
            catch (OperationCanceledException) { cancelled = true; }
            check(cancelled && first.Copied == 1 && reader.Calls == 2 && Directory.GetFiles(folder).Length == 1 &&
                File.Exists(Path.Combine(folder, "a.jpg")), "Stopping a batch keeps verified work and cleans the partial copy");
        }
        var resume = new BatchPlan(items, folder, none);
        check(resume.Required == 4 && resume.Existing == 1, "The remaining space estimate excludes existing files");
        double last = 0;
        bool increasing = true;
        resume.Run(reader, none, (i,row,stage,n,total) => { increasing &= total >= last; last = total; });
        check(increasing && last == resume.Total && resume.Copied == 2 && resume.Matched == 1 &&
            resume.Rows.All(row => File.ReadAllBytes(Path.Combine(folder,row.Target))[0] == (byte)row.Item.Id[0]),
            "Retry verifies the previous copy and writes the remaining files with increasing overall progress");

        var test = new[] { Media("A/", "1.jpg"), Media("B/", "2.jpg"), Media("C/", "3.jpg") };
        var unplugged = new BatchPlan(test, folder, none);
        reader = new SampleReader { DisconnectAt = 2 };
        bool failed = false;
        try { unplugged.Run(reader, none, (i,row,stage,n,total)=>{}); }
        catch (IOException) { failed = true; }
        check(failed && reader.Calls == 2 && unplugged.Copied == 1 && unplugged.Rows[1].Problem &&
            unplugged.Rows[2].State == BatchState.Pending && !File.Exists(Path.Combine(folder,"2.jpg")) &&
            !Directory.GetFiles(folder, "*.part").Any(), "A simulated USB disconnect stops the queue with no partial result");

        var blocked = new BatchPlan(new[] { Media("D/", "1.jpg", 5), Media("X/", "../q.jpg"),
            Media("Y/", "unknown.jpg", null), Media("Z/", "ok.jpg") }, folder, none);
        reader = new SampleReader();
        blocked.Run(reader, none, (i,row,stage,n,total)=>{});
        check(blocked.Blocked == 3 && blocked.Copied == 1 && reader.Calls == 1 &&
            File.ReadAllBytes(Path.Combine(folder,"1.jpg"))[0] == (byte)'A',
            "Invalid names, unknown lengths and existing files of different sizes stay unverified");
        var full = new BatchPlan(new[] { Media("A/", "huge.jpg", long.MaxValue) }, folder, none);
        check(!full.CanRun && full.Required > full.Available, "Insufficient total space disables batch start");
        var shortReads = new BatchPlan(Enumerable.Range(1, 5).Select(i => Media("DCIM/", "short" + i + ".jpg", 3)).ToArray(), folder, none);
        reader = new SampleReader();
        bool halted = false;
        try { shortReads.Run(reader, none, (i,row,stage,n,total)=>{}); }
        catch (CopyException) { halted = true; }
        check(halted && reader.Calls == 3 && !Directory.GetFiles(folder, "short*.jpg").Any() &&
            !Directory.GetFiles(folder,"*.part").Any(), "Repeated short reads halt the batch before trying every file");
        var inventory = Enumerable.Range(1, 10000).Select(i => Media("DCIM/", i + ".jpg", 16000000)).ToArray();
        var empty = Directory.CreateDirectory(Path.Combine(root,"large-preview")).FullName;
        var large = new BatchPlan(inventory, empty, none);
        check(large.Required == 160000000000L && large.Rows.Count == 10000 && !Directory.EnumerateFileSystemEntries(empty).Any(),
            "Preview 10,000 synthetic entries and 160 GB using 64-bit totals with no media I/O");
    }
}
