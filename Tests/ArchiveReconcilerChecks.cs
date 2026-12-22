using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using PhoneGallery;

internal static class ArchiveReconcilerChecks
{
    private static readonly DateTime Date = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

    private sealed class Reader : IContentReader
    {
        private readonly Dictionary<string, byte[]> media = new Dictionary<string, byte[]>();
        private readonly List<string> reads = new List<string>();
        public IReadOnlyList<string> Reads => reads;
        public string ShortRead { get; set; }
        public Action OnRead { get; set; }

        public ArchiveSource Add(string folder, string name, byte[] bytes, string storage = "internal")
        {
            string id = storage + "/" + folder + name;
            media.Add(id, bytes);
            return new ArchiveSource(storage, new MediaItem
            {
                Id = id, Name = name, RelativeFolder = folder, Bytes = bytes?.LongLength,
                Dates = new MediaDates(Date, Date), Kind = MediaKind.Image
            });
        }

        public long ReadContent(MediaItem item, Stream sink, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            reads.Add(item.Id);
            OnRead?.Invoke();
            byte[] data = media[item.Id];
            int count = data.Length - (ShortRead == item.Id ? 1 : 0);
            sink.Write(data, 0, count);
            return count;
        }
    }

    private static BackupArchiveEntry ArchiveFile(string folder, string name, params byte[] bytes)
    {
        string path = Path.Combine(folder, name);
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, Date);
        return new BackupArchiveEntry(name, bytes.LongLength, Date);
    }

    internal static void Run(string root, Action<bool, string> check)
    {
        string work = Directory.CreateDirectory(Path.Combine(root, "reconcile")).FullName;
        CheckBaseline(work, check);
        CheckAmbiguity(work, check);
        CheckInterruption(work, check);
        CheckEmptyBaseline(work, check);
        CheckLargeBaseline(work, check);
    }

    private static void CheckBaseline(string work, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(work, "archive")).FullName;
        var archive = new[] { ArchiveFile(folder, "photo.jpg", 1, 2), ArchiveFile(folder, "photo (2).jpg", 3, 4),
            ArchiveFile(folder, "renamed.jpg", 5, 6), ArchiveFile(folder, "conflict.jpg", 8, 8),
            ArchiveFile(folder, "different-size.jpg", 9, 9) };
        var reader = new Reader();
        var camera = reader.Add("DCIM/Camera/", "photo.jpg", new byte[] { 1, 2 });
        var downloads = reader.Add("Download/", "photo.jpg", new byte[] { 3, 4 });
        var renamed = reader.Add("DCIM/", "before.jpg", new byte[] { 5, 6 });
        var conflict = reader.Add("DCIM/", "conflict.jpg", new byte[] { 7, 7 });
        var sizeConflict = reader.Add("DCIM/", "different-size.jpg", new byte[] { 9 });
        var missing = reader.Add("DCIM/", "missing.jpg", new byte[] { 1, 2, 3 });
        var unknown = reader.Add("DCIM/", "unknown.jpg", null);
        var scan = new[] { camera, downloads, renamed, conflict, sizeConflict, missing, unknown };
        string indexDir = Path.Combine(work, "index");

        var reconciler = new ArchiveReconciler(folder, "pixel", "archive", scan, true, CancellationToken.None);
        check(reader.Reads.Count == 0 && reconciler.SourceReads == 4 && reconciler.SourceBytes == 8,
            "Preparing archive reconciliation estimates source reads from sizes without opening media");

        using (var index = BackupIndex.Open(indexDir, "pixel", "archive"))
        {
            int progress = 0;
            var history = reconciler.Run(reader, index, CancellationToken.None, (done, total) =>
            {
                if (done == progress + 1 && total == 4)
                    progress = done;
            });
            var byPath = history.Records.ToDictionary(record => record.Source.RelativePath);
            check(history.BaselineReconciled && reader.Reads.Count == 4 &&
                reader.Reads.Distinct().Count() == 4 && progress == 4 &&
                byPath[camera.Entry.RelativePath].VerifiedCopy.Name == "photo.jpg" &&
                byPath[downloads.Entry.RelativePath].VerifiedCopy.Name == "photo (2).jpg" &&
                byPath[renamed.Entry.RelativePath].VerifiedCopy.Name == "renamed.jpg",
                "One pass per candidate matches original, suffixed and renamed files by content");
            check(byPath[conflict.Entry.RelativePath].RequiresReview &&
                byPath[sizeConflict.Entry.RelativePath].RequiresReview &&
                byPath[unknown.Entry.RelativePath].RequiresReview &&
                byPath[missing.Entry.RelativePath].VerifiedCopy == null &&
                !byPath[missing.Entry.RelativePath].RequiresReview,
                "Same-name conflicts and unknown lengths stay under review while missing media remains pending");
        }

        using (var index = BackupIndex.Open(indexDir, "pixel", "archive"))
        {
            var extra = reader.Add("DCIM/", "added.jpg", new byte[] { 7, 8, 9 });
            var plan = BackupPlanner.Plan("pixel", "archive", scan.Select(item => item.Entry).Concat(new[] { extra.Entry }),
                archive, index.ReadHistory(), true, true);
            check(plan.ProposedCopies.Count == 2 && plan.ProposedCopies.Any(item => item.Source == missing.Entry &&
                item.Status == BackupStatus.Pending) && plan.ProposedCopies.Any(item => item.Source == extra.Entry &&
                item.Status == BackupStatus.New) && plan.Entries.Count(item => item.Status == BackupStatus.UnchangedMetadata) == 3 &&
                plan.Entries.Count(item => item.Status == BackupStatus.NeedsReview) == 3,
                "After reopening the baseline, the planner selects missing and later additions without re-copying resolved pairs");
        }

        check(Directory.GetFiles(folder).Length == 5 && archive.All(entry =>
                File.GetLastWriteTimeUtc(Path.Combine(folder, entry.Name)) == entry.ModifiedUtc) &&
            File.ReadAllBytes(Path.Combine(folder, "photo.jpg")).SequenceEqual(new byte[] { 1, 2 }) &&
            File.ReadAllBytes(Path.Combine(folder, "photo (2).jpg")).SequenceEqual(new byte[] { 3, 4 }) &&
            File.ReadAllBytes(Path.Combine(folder, "renamed.jpg")).SequenceEqual(new byte[] { 5, 6 }) &&
            File.ReadAllBytes(Path.Combine(folder, "conflict.jpg")).SequenceEqual(new byte[] { 8, 8 }) &&
            File.ReadAllBytes(Path.Combine(folder, "different-size.jpg")).SequenceEqual(new byte[] { 9, 9 }),
            "The archive still contains exactly the same bytes and modification timestamps");
    }

    private static void CheckAmbiguity(string work, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(work, "ambiguous")).FullName;
        var copy = ArchiveFile(folder, "one.jpg", 42);
        ArchiveFile(folder, "two-a.jpg", 7);
        ArchiveFile(folder, "two-b.jpg", 7);
        var reader = new Reader();
        var sources = new[] { reader.Add("DCIM/", "one.jpg", new byte[] { 42 }),
            reader.Add("Pictures/", "one.jpg", new byte[] { 42 }, "sd"),
            reader.Add("Pictures/", "two-a.jpg", new byte[] { 7 }) };
        string indexDir = Path.Combine(work, "idx-ambiguous");
        using (var index = BackupIndex.Open(indexDir, "pixel", "archive"))
        {
            var plan = new ArchiveReconciler(folder, "pixel", "archive", sources, true, CancellationToken.None);
            var baseline = plan.Run(reader, index, CancellationToken.None);
            check(baseline.Records.Count == 3 && baseline.Records.All(record =>
                record.RequiresReview && record.VerifiedCopy == null),
                "Many-to-one and one-to-many hashes remain unresolved even if one of the names matches");
            index.RecordPending(sources[0].Entry);
        }
        using (var index = BackupIndex.Open(indexDir, "pixel", "archive"))
        {
            var next = BackupPlanner.Plan("pixel", "archive", sources.Select(item => item.Entry),
                new[] { copy }, index.ReadHistory(), true, true);
            check(next.ProposedCopies.Count == 0 && next.Entries.All(entry => entry.Status == BackupStatus.NeedsReview),
                "Unresolved matches stay out of automatic copying after reopening");
        }
    }

    private static void CheckInterruption(string work, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(work, "interrupt")).FullName;
        ArchiveFile(folder, "found.jpg", 8);
        var reader = new Reader();
        var source = reader.Add("DCIM/", "found.jpg", new byte[] { 8 });
        var sources = new[] { source };
        string indexDir = Path.Combine(work, "idx-interrupt");
        using (var index = BackupIndex.Open(indexDir, "pixel", "archive"))
        {
            check(Fails<InvalidOperationException>(() =>
                    new ArchiveReconciler(folder, "pixel", "archive", sources, false, CancellationToken.None)) &&
                Fails<InvalidDataException>(() =>
                    new ArchiveReconciler(folder, "pixel", "archive", sources.Concat(sources), true, CancellationToken.None)),
                "Incomplete and duplicate source inventories cannot start reconciliation");
            var reconcile = new ArchiveReconciler(folder, "pixel", "archive", sources, true, CancellationToken.None);
            using (var wrongIndex = BackupIndex.Open(indexDir, "other phone", "archive"))
                check(Fails<InvalidOperationException>(() => reconcile.Run(reader, wrongIndex, CancellationToken.None)) &&
                    reader.Reads.Count == 0, "A mismatching profile is rejected before reading source contents");

            using (var stop = new CancellationTokenSource())
                check(Fails<OperationCanceledException>(() => reconcile.Run(reader, index, stop.Token,
                    (done, total) => stop.Cancel())) && index.ReadHistory().Records.Count == 0,
                    "Cancellation after a source read leaves the index without a partial baseline");

            reader.ShortRead = source.Media.Id;
            check(Fails<CopyException>(() => reconcile.Run(reader, index, CancellationToken.None)) &&
                !index.ReadHistory().BaselineReconciled,
                "A short source read stops reconciliation without registering a verified copy");
            reader.ShortRead = null;

            reader.OnRead = () => File.AppendAllText(Path.Combine(folder, "found.jpg"), "modified");
            check(Fails<IOException>(() => reconcile.Run(reader, index, CancellationToken.None)) &&
                index.ReadHistory().Records.Count == 0,
                "A changed archive during content reading does not produce a baseline");
        }

        using (var index = BackupIndex.Open(indexDir, "pixel", "archive"))
        {
            var next = BackupPlanner.Plan("pixel", "archive", sources.Select(item => item.Entry),
                new[] { new BackupArchiveEntry("found.jpg", 9, Date) }, index.ReadHistory(), true, true);
            check(next.RequiresReconciliation && next.ProposedCopies.Count == 0,
                "After opening an interrupted index, a populated archive still requires reconciliation");
        }
    }

    private static void CheckEmptyBaseline(string work, Action<bool, string> check)
    {
        var reader = new Reader();
        string folder = Directory.CreateDirectory(Path.Combine(work, "empty-source")).FullName;
        var archive = ArchiveFile(folder, "old.jpg", 1);
        string indexDir = Path.Combine(work, "idx-empty");
        using (var index = BackupIndex.Open(indexDir, "pixel", "empty-source"))
            new ArchiveReconciler(folder, "pixel", "empty-source", Array.Empty<ArchiveSource>(), true, CancellationToken.None)
                .Run(reader, index, CancellationToken.None);
        using (var index = BackupIndex.Open(indexDir, "pixel", "empty-source"))
        {
            var added = reader.Add("DCIM/", "added.jpg", new byte[] { 2 });
            var next = BackupPlanner.Plan("pixel", "empty-source", new[] { added.Entry },
                new[] { archive }, index.ReadHistory(), true, true);
            check(next.ProposedCopies.Single().Status == BackupStatus.New && !next.RequiresReconciliation,
                "A completed empty source baseline remains distinct from an index that was never reconciled");
        }
    }

    private static void CheckLargeBaseline(string work, Action<bool, string> check)
    {
        string indexDir = Path.Combine(work, "idx-large");
        var records = Enumerable.Range(1, 10000).Select(number => new BackupRecord(
            new BackupSourceEntry("internal", "DCIM/photo" + number + ".jpg", 200, Date))).ToArray();
        using (var index = BackupIndex.Open(indexDir, "pixel", "large"))
            index.RecordBaseline("pixel", "large", records);
        using (var index = BackupIndex.Open(indexDir, "pixel", "large"))
            check(index.ReadHistory().Records.Count == 10000 && index.ReadHistory().BaselineReconciled,
                "A baseline journal event can store and replay 10000 source records without reading media");
    }

    private static bool Fails<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return true; }
        return false;
    }
}
