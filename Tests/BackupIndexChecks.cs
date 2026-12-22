using System;
using System.IO;
using System.Linq;
using System.Text;
using PhoneGallery;

internal static class BackupIndexChecks
{
    private static readonly DateTime SourceTime = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc).AddTicks(1234);
    private static readonly DateTime CopyTime = SourceTime.AddMinutes(2);
    private static readonly DateTime VerifiedTime = SourceTime.AddHours(1);
    private static readonly string Digest = new string('A', 64);
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

    private static BackupSourceEntry Source(string path, long? bytes = 100) =>
        new BackupSourceEntry("internal", path, bytes, SourceTime);

    private static BackupArchiveEntry Archive(string name, long? bytes = 100) =>
        new BackupArchiveEntry(name, bytes, CopyTime);

    internal static void Run(string root, Action<bool, string> check)
    {
        string directory = Path.Combine(root, "backup-index");
        CheckReopen(directory, check);
        CheckValidation(directory, check);
        CheckCorruption(Path.Combine(root, "damaged-index"), check);
        CheckAttempt(directory, check);
    }

    private static void CheckReopen(string directory, Action<bool, string> check)
    {
        var first = Source("DCIM/Камера/літо.jpg");
        var waiting = Source("DCIM/Камера/друге.jpg");
        var finalCopy = Archive("літо (2).jpg");

        using (var index = BackupIndex.Open(directory, "Pixel 8", "archive-1"))
        {
            index.RecordPending(waiting);
            index.RecordPending(first);
            index.RecordVerified(first, finalCopy, Digest, VerifiedTime);
            index.RecordPending(first);
        }

        using (var index = BackupIndex.Open(directory, "Pixel 8", "archive-1"))
        {
            var history = index.ReadHistory();
            var stored = history.Records.Single(record => record.Source.RelativePath == first.RelativePath);
            check(history.SourceProfileId == "Pixel 8" && history.ArchiveProfileId == "archive-1" &&
                history.Records.Count == 2 && stored.Source.ModifiedUtc == SourceTime &&
                stored.Source.ModifiedUtc.Value.Kind == DateTimeKind.Utc && stored.VerifiedCopy.Name == finalCopy.Name &&
                stored.VerifiedCopy.Bytes == finalCopy.Bytes && stored.VerifiedCopy.ModifiedUtc == CopyTime &&
                stored.VerifiedUtc == VerifiedTime && stored.VerifiedSha256 == Digest,
                "Reopening an index restores Unicode paths, the actual target name, UTC ticks and verification data");
            var plan = BackupPlanner.Plan("Pixel 8", "archive-1", new[] { first, waiting }, new[] { finalCopy },
                history, sourceScanComplete: true, archiveScanComplete: true);
            check(plan.ProposedCopies.Count == 1 && plan.ProposedCopies.Single().Status == BackupStatus.Pending &&
                plan.ProposedCopies.Single().Source == waiting &&
                plan.Entries.Any(entry => entry.Source == first && entry.Status == BackupStatus.UnchangedMetadata),
                "A saved but cancelled transfer remains eligible while a completed transfer is skipped after reopening");

            bool anotherWriterBlocked = Fails<IOException>(() =>
            {
                using (BackupIndex.Open(directory, "Pixel 8", "archive-1")) { }
            });
            using (var otherPhone = BackupIndex.Open(directory, "second phone", "archive-1"))
            using (var otherArchive = BackupIndex.Open(directory, "Pixel 8", "archive-2"))
            {
                check(anotherWriterBlocked && otherPhone.ReadHistory().Records.Count == 0 &&
                    otherArchive.ReadHistory().Records.Count == 0,
                    "An index has one writer and history stays isolated by both source and archive profile");
            }

            index.RecordVerified(waiting, Archive(waiting.Name), Digest, VerifiedTime);
        }

        using (var index = BackupIndex.Open(directory, "Pixel 8", "archive-1"))
        {
            var history = index.ReadHistory();
            var plan = BackupPlanner.Plan("Pixel 8", "archive-1", new[] { first, waiting },
                new[] { finalCopy, Archive(waiting.Name) }, history, true, true);
            check(history.Records.Count == 2 && history.Records.All(record => record.VerifiedCopy != null) &&
                plan.ProposedCopies.Count == 0,
                "Appending after reopen keeps previous records and promotes a pending item without duplicating it");
        }
    }

    private static void CheckValidation(string directory, Action<bool, string> check)
    {
        using (var index = BackupIndex.Open(directory, "validation", "archive"))
        {
            var first = Source("DCIM/a.jpg");
            index.RecordVerified(first, Archive("a.jpg"), Digest, VerifiedTime);
            check(Fails<InvalidDataException>(() =>
                    index.RecordVerified(Source("DCIM/b.jpg"), Archive("A.JPG"), Digest, VerifiedTime)) &&
                Fails<InvalidDataException>(() =>
                    index.RecordVerified(Source("DCIM/b.jpg"), Archive("b.jpg", 99), Digest, VerifiedTime)) &&
                Fails<InvalidDataException>(() =>
                    index.RecordVerified(Source("DCIM/b.jpg"), Archive("b.jpg"), new string('Z', 64), VerifiedTime)) &&
                Fails<CopyException>(() =>
                    index.RecordVerified(Source("DCIM/b.jpg"), Archive("../b.jpg"), Digest, VerifiedTime)) &&
                index.ReadHistory().Records.Count == 1,
                "Conflicting target names, length mismatches, invalid digests and unsafe names are rejected before append");

            var unknown = new BackupSourceEntry("sd-card", "DCIM/unknown.jpg", null, null);
            index.RecordPending(unknown);
            var pending = index.ReadHistory().Records.Single(record => record.Source.StorageId == "sd-card");
            check(pending.Source.Bytes == null && pending.Source.ModifiedUtc == null && pending.VerifiedCopy == null,
                "Pending entries may retain missing scan metadata without becoming verified");
        }
        using (var reopened = BackupIndex.Open(directory, "validation", "archive"))
            check(reopened.ReadHistory().Records.Count == 2, "Rejected writes leave a journal that can still be reopened");
    }

    private static void CheckAttempt(string directory, Action<bool, string> check)
    {
        var waiting = Source("DCIM/waiting.jpg");
        using (var index = BackupIndex.Open(directory, "attempt", "archive"))
            index.RecordAttempt(waiting, "waiting (2).jpg");
        using (var index = BackupIndex.Open(directory, "attempt", "archive"))
        {
            var history = index.ReadHistory();
            var clear = BackupPlanner.Plan("attempt", "archive", new[] { waiting },
                Array.Empty<BackupArchiveEntry>(), history, true, true);
            var occupied = BackupPlanner.Plan("attempt", "archive", new[] { waiting },
                new[] { Archive("waiting (2).jpg") }, history, true, true);
            check(clear.ProposedCopies.Single().TargetName == "waiting (2).jpg" &&
                occupied.ProposedCopies.Count == 0 && occupied.Entries.Single().Status == BackupStatus.RecoverableAttempt,
                "A saved attempt resumes at its original name or offers verification if a candidate exists");
        }
    }

    private static void CheckCorruption(string directory, Action<bool, string> check)
    {
        string path;
        using (var index = BackupIndex.Open(directory, "phone", "archive"))
        {
            index.RecordPending(Source("DCIM/missing.jpg"));
            path = Directory.GetFiles(directory, "*.jsonl").Single();
        }

        var valid = File.ReadAllBytes(path);
        Reject(valid.Concat(Utf8.GetBytes("{\"path\":\"unfinished")).ToArray(),
            "Opening a torn final entry fails and preserves the journal bytes");
        Reject(valid.Concat(Utf8.GetBytes("{\"storage\": null}\n")).ToArray(),
            "An invalid complete line is rejected instead of becoming an empty history");
        Reject(valid.Concat(Utf8.GetBytes("{\"storage\":\"sd\",\"path\":\"DCIM/x.jpg\",\"bytes\":null,\"modifiedUtc\":null,\"verifiedCopy\":null}{}\n")).ToArray(),
            "Two JSON objects on the same line are rejected");
        Reject(valid.Concat(new byte[] { 0xff, (byte)'\n' }).ToArray(),
            "Invalid UTF-8 is rejected without replacing the index");
        string contents = Utf8.GetString(valid);
        Reject(Utf8.GetBytes(contents.Replace("\"version\":1", "\"version\":2")),
            "An unsupported index version is rejected without replacing the index");
        Reject(Utf8.GetBytes(contents.Replace("\"archiveProfile\":\"archive\"", "\"archiveProfile\":\"other\"")),
            "A mismatching profile inside an index is rejected");
        Reject(Array.Empty<byte>(), "An existing empty index is treated as damaged");

        void Reject(byte[] damaged, string label)
        {
            File.WriteAllBytes(path, damaged);
            bool error = Fails<InvalidDataException>(() =>
            {
                using (BackupIndex.Open(directory, "phone", "archive")) { }
            });
            check(error && File.ReadAllBytes(path).SequenceEqual(damaged), label);
        }
    }

    private static bool Fails<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return true; }
        return false;
    }
}
