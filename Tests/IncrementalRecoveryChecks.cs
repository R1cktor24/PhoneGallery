using System;
using System.IO;
using System.Linq;
using System.Threading;
using PhoneGallery;

internal static class IncrementalRecoveryChecks
{
    private static readonly CancellationToken None = CancellationToken.None;

    internal static void Run(string root, Action<bool, string> check)
    {
        string work = Directory.CreateDirectory(Path.Combine(root, "resume")).FullName;
        CheckRecoveredAndMismatched(work, check);
        CheckCancelled(work, check);
        CheckIndexFailureAndCapacity(work, check);
        CheckQuickCopy(work, check);
        CheckQuickRecovery(work, check);
    }

    private static void CheckQuickRecovery(string work, Action<bool, string> check)
    {
        string source = MakeFolder(work, "quick-retry-source");
        string archive = MakeFolder(work, "quick-retry-target");
        string journal = Path.Combine(work, "quick-retry-history");
        File.WriteAllBytes(Path.Combine(archive, "existing.jpg"), new byte[] { 1, 2 });
        var bytes = new byte[] { 3, 4, 5 };
        File.WriteAllBytes(Path.Combine(source, "fresh.jpg"), bytes);
        var session = Open(source, journal);
        var quick = session.FindNew(session.Prepare(archive, None), None);
        check(Fails<IOException>(() => session.Copy(quick, quick.Plan.ProposedCopies, None,
            (current, total, name, stage) =>
            {
                File.WriteAllBytes(Path.Combine(archive, name), bytes);
                throw new IOException("Simulate a quick copy interrupted before confirmation.");
            })), "A quick transfer records its intended name before writing");
        session = Open(source, journal);
        quick = session.FindNew(session.Prepare(archive, None), None);
        check(quick.RecoveryCandidates.Single().TargetName == "fresh.jpg" && quick.Plan.ProposedCopies.Count == 0,
            "An interrupted quick copy keeps its recovery action across reopen");
        var verified = session.Recover(quick, None, null);
        check(verified.IsQuick && verified.Plan.Entries.Single().Status == BackupStatus.UnchangedMetadata &&
            Directory.GetFiles(archive).Length == 2 && session.Prepare(archive, None).Reconciler != null,
            "Verified quick recovery creates no extra file and leaves full reconciliation available");
    }

    private static void CheckQuickCopy(string work, Action<bool, string> check)
    {
        string source = MakeFolder(work, "quick-source");
        string archive = MakeFolder(work, "quick-target");
        string journal = Path.Combine(work, "quick-history");
        string original = Path.Combine(source, "old.jpg");
        string copy = Path.Combine(archive, "old.jpg");
        File.WriteAllBytes(original, new byte[] { 1, 2 });
        File.Copy(original, copy);
        var date = File.GetLastWriteTimeUtc(copy);
        File.WriteAllBytes(Path.Combine(source, "new.mp4"), new byte[] { 3, 4, 5 });
        File.WriteAllBytes(Path.Combine(source, "another.jpg"), new byte[] { 6, 7, 8, 9 });
        var session = Open(source, journal);
        var initial = session.Prepare(archive, None);
        BackupPreview quick;
        using (File.Open(original, FileMode.Open, FileAccess.Read, FileShare.None))
        using (File.Open(copy, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            quick = session.FindNew(initial, None);
            check(quick.IsQuick && quick.Plan.ProposedCopies.Count == 2 && Directory.GetFiles(archive).Length == 1,
                "Quick discovery works while both old media streams are locked and never copies on preview");
            var video = quick.Plan.ProposedCopies.Single(row => row.TargetName == "new.mp4");
            quick = session.Copy(quick, new[] { video }, None, null);
            check(quick.IsQuick && quick.Plan.ProposedCopies.Single().TargetName == "another.jpg" &&
                File.ReadAllBytes(Path.Combine(archive, "new.mp4")).SequenceEqual(new byte[] { 3, 4, 5 }),
                "Quick copy verifies only the selected video while old files stay locked");
        }
        session = Open(source, journal);
        initial = session.Prepare(archive, None);
        quick = session.FindNew(initial, None);
        check(initial.Reconciler != null &&
            quick.Plan.Entries.Single(row => row.Source.Name == "new.mp4").Status == BackupStatus.UnchangedMetadata &&
            quick.Plan.Entries.Single(row => row.Source.Name == "old.jpg").Status == BackupStatus.UnverifiedMatch,
            "Reopening distinguishes verified quick transfers from unverified old files");
        File.WriteAllBytes(Path.Combine(archive, "renamed.jpg"), new byte[] { 9, 9, 9, 9 });
        check(Fails<CopyException>(() => session.Copy(quick, quick.Plan.ProposedCopies, None, null)) &&
            !File.Exists(Path.Combine(archive, "another.jpg")), "A new same-size archive candidate blocks a stale quick plan");
        var full = session.Reconcile(session.Prepare(archive, None), None, null);
        check(full.Plan.ProposedCopies.Single().TargetName == "another.jpg" &&
            full.Plan.Entries.Count(row => row.Status == BackupStatus.UnchangedMetadata) == 2 &&
            File.GetLastWriteTimeUtc(copy) == date, "Full reconciliation after a quick copy resolves same-size ambiguity");
        check(Fails<CopyException>(() => session.FindNew(initial, None)),
            "A completed baseline blocks an earlier quick discovery request");
    }

    private static void CheckRecoveredAndMismatched(string work, Action<bool, string> check)
    {
        string source = MakeFolder(work, "source");
        string archive = MakeFolder(work, "archive");
        string index = Path.Combine(work, "journal");
        File.WriteAllBytes(Path.Combine(source, "a.jpg"), new byte[] { 1, 2 });
        File.WriteAllBytes(Path.Combine(source, "b.jpg"), new byte[] { 3, 4 });
        File.WriteAllBytes(Path.Combine(source, "c.jpg"), new byte[] { 5, 6 });
        var session = Open(source, index);
        var preview = session.Prepare(archive, None);
        string interrupted = Path.Combine(archive, "b.jpg");
        var oldDate = new DateTime(2020, 6, 14, 12, 0, 0, DateTimeKind.Utc);
        bool failed = Fails<IOException>(() => session.Copy(preview, preview.Plan.ProposedCopies, None,
            (current, total, name, stage) =>
            {
                if (name != "b.jpg" || stage != CopyStage.Writing) return;
                // Leave the same durable state as an exit after final rename but before confirmation.
                File.WriteAllBytes(interrupted, new byte[] { 3, 4 });
                File.SetLastWriteTimeUtc(interrupted, oldDate);
                throw new IOException("Simulated interruption before a confirmation event.");
            }));
        session = Open(source, index);
        preview = session.Prepare(archive, None);
        check(failed && preview.RecoveryCandidates.Single().TargetName == "b.jpg" &&
            preview.Plan.ProposedCopies.Single().TargetName == "c.jpg" &&
            preview.Plan.Entries.Single(row => row.Source.Name == "a.jpg").Status == BackupStatus.UnchangedMetadata,
            "An interruption preserves a verified earlier file and exposes only the attempt for recovery");
        preview = session.Recover(preview, None, null);
        check(preview.RecoveryCandidates.Count == 0 &&
            preview.Plan.Entries.Single(row => row.Source.Name == "b.jpg").Status == BackupStatus.UnchangedMetadata &&
            File.GetLastWriteTimeUtc(interrupted) == oldDate && Directory.GetFiles(archive).Length == 2,
            "Recovery verifies an existing exact copy without rewriting it or creating another name");

        string mismatch = Path.Combine(archive, "c.jpg");
        Fails<IOException>(() => session.Copy(preview, preview.Plan.ProposedCopies, None,
            (current, total, name, stage) =>
            {
                File.WriteAllBytes(mismatch, new byte[] { 7, 8 });
                throw new IOException("Simulated interruption with a different same-length target.");
            }));
        preview = session.Prepare(archive, None);
        check(preview.RecoveryCandidates.Single().TargetName == "c.jpg", "A same-length candidate requires content verification");
        session.Recover(preview, None, null);
        session = Open(source, index);
        preview = session.Prepare(archive, None);
        check(preview.RecoveryCandidates.Count == 0 && preview.Plan.ProposedCopies.Count == 0 &&
            preview.Plan.Entries.Single(row => row.Source.Name == "c.jpg").Status == BackupStatus.NeedsReview &&
            File.ReadAllBytes(mismatch).SequenceEqual(new byte[] { 7, 8 }) && Directory.GetFiles(archive).Length == 3,
            "A different digest remains unverified across reopen and the existing file is retained");
        File.Delete(mismatch);
        check(session.Prepare(archive, None).Plan.ProposedCopies.Single().TargetName == "c.jpg",
            "A cleared conflict restores the previous attempt name for a retry");
    }

    private static void CheckCancelled(string work, Action<bool, string> check)
    {
        string source = MakeFolder(work, "stop-source");
        string archive = MakeFolder(work, "stop-archive");
        string index = Path.Combine(work, "stop-index");
        File.WriteAllBytes(Path.Combine(source, "a.jpg"), new byte[] { 1, 2 });
        File.WriteAllBytes(Path.Combine(source, "b.jpg"), new byte[] { 3, 4 });
        var session = Open(source, index);
        var preview = session.Prepare(archive, None);
        using (var stop = new CancellationTokenSource())
        {
            bool cancelled = Fails<OperationCanceledException>(() => session.Copy(preview,
                preview.Plan.ProposedCopies, stop.Token, (current, total, name, stage) =>
                {
                    if (name == "b.jpg" && stage == CopyStage.Writing) stop.Cancel();
                }));
            preview = Open(source, index).Prepare(archive, None);
            check(cancelled && Directory.GetFiles(archive).Select(Path.GetFileName).SequenceEqual(new[] { "a.jpg" }) &&
                preview.Plan.ProposedCopies.Single().TargetName == "b.jpg" && preview.RecoveryCandidates.Count == 0,
                "Cancellation keeps verified files and retries the remaining file at the same name");
        }
    }

    private static void CheckIndexFailureAndCapacity(string work, Action<bool, string> check)
    {
        string source = MakeFolder(work, "failure-source");
        string archive = MakeFolder(work, "failure-archive");
        string indexDir = Path.Combine(work, "failure-index");
        File.WriteAllBytes(Path.Combine(source, "ready.jpg"), new byte[] { 1, 2 });
        var session = Open(source, indexDir);
        var preview = session.Prepare(archive, None);
        string journal = Directory.GetFiles(indexDir, "*.jsonl").Single();
        using (File.Open(journal, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            check(Fails<IOException>(() => session.Copy(preview, preview.Plan.ProposedCopies, None, null)) &&
                Directory.GetFiles(archive).Length == 0, "A locked journal stops transfer before any media write");

        var huge = Open(source, indexDir, long.MaxValue);
        preview = huge.Prepare(archive, None);
        check(Fails<CopyException>(() => huge.Copy(preview, preview.Plan.ProposedCopies, None, null)) &&
            Directory.GetFiles(archive).Length == 0, "The selected copy is blocked before writing if it exceeds available space");

        preview = session.Prepare(archive, None);
        File.AppendAllText(journal, "{");
        var torn = File.ReadAllBytes(journal);
        check(Fails<InvalidDataException>(() => session.Copy(preview, preview.Plan.ProposedCopies, None, null)) &&
            File.ReadAllBytes(journal).SequenceEqual(torn) && Directory.GetFiles(archive).Length == 0,
            "A damaged journal is preserved and prevents media copying");
    }

    private static IncrementalBackupSession Open(string source, string index, long? forcedSize = null)
    {
        var reader = new FolderSource(source);
        var catalog = new Catalog();
        catalog.Scan(reader, None, (_, __) => { });
        var entries = catalog.Albums.SelectMany(album => album.Files).ToArray();
        if (forcedSize.HasValue) entries.Single().Bytes = forcedSize;
        return new IncrementalBackupSession(reader, entries, index);
    }

    private static string MakeFolder(string root, string name) =>
        Directory.CreateDirectory(Path.Combine(root, name)).FullName;

    private static bool Fails<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return true; }
        return false;
    }
}
