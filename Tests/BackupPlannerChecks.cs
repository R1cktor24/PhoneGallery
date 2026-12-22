using System;
using System.Collections.Generic;
using System.Linq;
using PhoneGallery;

internal static class BackupPlannerChecks
{
    private static readonly DateTime Modified = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

    private static BackupSourceEntry Source(string path, long? bytes = 100, string storage = "internal") =>
        new BackupSourceEntry(storage, path, bytes, Modified);

    private static BackupArchiveEntry Archive(string name, long? bytes = 100) =>
        new BackupArchiveEntry(name, bytes, Modified.AddMinutes(2));

    private static BackupHistory History(params BackupRecord[] records) => new BackupHistory("phone", "archive", records);

    private static IncrementalBackupPlan Plan(IEnumerable<BackupSourceEntry> source,
        IEnumerable<BackupArchiveEntry> archive, BackupHistory history = null,
        bool sourceComplete = true, bool archiveComplete = true) =>
        BackupPlanner.Plan("phone", "archive", source, archive, history, sourceComplete, archiveComplete);

    internal static void Run(Action<bool, string> check)
    {
        CheckRescan(check);
        CheckReview(check);
        CheckNames(check);
        CheckProfiles(check);
        CheckQuickDiscovery(check);
    }

    private static void CheckQuickDiscovery(Action<bool, string> check)
    {
        var old = Enumerable.Range(1, 8953).Select(i => Source("DCIM/p" + i + ".jpg", i)).ToArray();
        var inventory = old.Select(item => Archive(item.Name, item.Bytes)).Concat(new[] {
            Archive("camera (2).jpg", 11), Archive("NAME.jpg", 12), Archive("link.jpg", null)
        }).ToArray();
        var source = old.Concat(new[] {
            Source("camera.jpg", 10001), Source("name.jpg", 10002), Source("renamed.mp4", 15),
            Source("unknown.jpg", null), Source("link.jpg", 10003),
            Source("fresh.jpg", 10004), Source("video.mp4", 10005)
        }).ToArray();
        var plan = BackupPlanner.Plan("phone", "archive", source, inventory, History(), true, true, true);
        check(plan.ProposedCopies.Select(row => row.TargetName).SequenceEqual(new[] { "fresh.jpg", "video.mp4" }),
            "Quick discovery isolates two additions from 8953 old entries and five uncertain entries");
        check(plan.Entries.Count(row => row.Status == BackupStatus.UnverifiedMatch) == old.Length &&
            plan.Entries.Count(row => row.Status == BackupStatus.PossibleMatch) == 4 &&
            plan.Entries.All(row => row.Status != BackupStatus.UnchangedMetadata),
            "Quick name, numbered name, link and size hits never certify file content");
        check(BackupPlanner.Plan("phone", "archive", source, inventory, History(), false, true, true)
            .ProposedCopies.Count == 0, "Quick mode still requires a complete scan");
    }

    private static void CheckRescan(Action<bool, string> check)
    {
        var existing = Enumerable.Range(1, 100).Select(i => Source("DCIM/Camera/photo" + i + ".jpg")).ToArray();
        var archive = existing.Select(item => Archive(item.Name)).ToArray();
        var history = History(existing.Zip(archive, (item, copy) => new BackupRecord(item, copy)).ToArray());
        var oldPhoto = new BackupSourceEntry("internal", "Download/from-2019.jpg", 123, Modified.AddYears(-7));
        var added = new[] { Source("DCIM/Camera/added.jpg"), Source("Movies/new.mp4"), oldPhoto };

        var plan = Plan(existing.Concat(added), archive, history);
        check(!plan.RequiresReconciliation && plan.Entries.Count == 103 &&
            plan.Entries.Count(row => row.Status == BackupStatus.UnchangedMetadata) == 100 &&
            plan.ProposedCopies.Count == 3 && plan.ProposedCopies.All(row => row.Status == BackupStatus.New) &&
            plan.ProposedCopies.Any(row => row.Source == oldPhoto),
            "An incremental rescan proposes only the three added files, including one with an older date");

        var completed = added.Select(item => Archive(item.Name, item.Bytes)).ToArray();
        var updatedHistory = History(history.Records.Concat(added.Zip(completed,
            (item, copy) => new BackupRecord(item, copy))).ToArray());
        var repeat = Plan(existing.Concat(added), archive.Concat(completed), updatedHistory);
        check(repeat.Entries.All(row => row.Status == BackupStatus.UnchangedMetadata) &&
            repeat.ProposedCopies.Count == 0,
            "A rescan of the simulated completed archive proposes zero copies");

        var pendingHistory = History(history.Records.Concat(added.Select(item => new BackupRecord(item))).ToArray());
        var pending = Plan(existing.Concat(added), archive, pendingHistory);
        check(pending.ProposedCopies.Count == 3 && pending.ProposedCopies.All(row => row.Status == BackupStatus.Pending),
            "Previously observed files with no verified copy remain eligible after cancellation");
    }

    private static void CheckReview(Action<bool, string> check)
    {
        var first = Source("DCIM/change.jpg", 10);
        var second = Source("DCIM/missing.jpg", 20);
        var third = Source("DCIM/archive-change.jpg", 30);
        var move = Source("DCIM/move.jpg", 40);
        var archive = new[] { Archive(first.Name, 10), Archive(third.Name, 31), Archive(move.Name, 40) };
        var history = History(new BackupRecord(first, Archive(first.Name, 10)),
            new BackupRecord(second, Archive(second.Name, 20)), new BackupRecord(third, Archive(third.Name, 30)),
            new BackupRecord(move, Archive(move.Name, 40)));

        var changed = new BackupSourceEntry("internal", first.RelativePath, 10, Modified.AddSeconds(1));
        var plan = Plan(new[] { changed, second, third, Source("Pictures/moved.jpg", 40),
            Source("DCIM/unknown.jpg", null), new BackupSourceEntry("internal", "DCIM/no-date.jpg", 32, null),
            Source("DCIM/CON.jpg", 32) }, archive, history);
        var byName = plan.Entries.ToDictionary(row => row.Source.Name, row => row.Status);
        check(plan.ProposedCopies.Count == 0 && byName[first.Name] == BackupStatus.SourceChanged &&
            byName[second.Name] == BackupStatus.ArchiveMissing && byName[third.Name] == BackupStatus.ArchiveChanged &&
            byName["moved.jpg"] == BackupStatus.PossibleMove && byName["unknown.jpg"] == BackupStatus.NeedsReview &&
            byName["no-date.jpg"] == BackupStatus.NeedsReview && byName["CON.jpg"] == BackupStatus.NeedsReview,
            "Changed, missing, ambiguous and incomplete files remain visible outside the proposed copy queue");

        var duplicates = Plan(new[] { first, first, third },
            new[] { Archive(third.Name, 30), Archive(third.Name.ToUpperInvariant(), 30) }, history);
        check(duplicates.ProposedCopies.Count == 0 && duplicates.Entries.All(row => row.Status == BackupStatus.NeedsReview),
            "Duplicate source paths and Windows archive aliases are flagged for review");
        var conflictingHistory = History(new BackupRecord(first, Archive(first.Name, 10)),
            new BackupRecord(Source("Other/second.jpg", 10), Archive(first.Name, 10)));
        check(Plan(new[] { first }, archive, conflictingHistory).Entries.Single().Status == BackupStatus.NeedsReview,
            "A target claimed by multiple history records cannot be treated as a verified pair");
    }

    private static void CheckNames(Action<bool, string> check)
    {
        var existing = Source("DCIM/photo.jpg");
        var first = Source("Download/photo.jpg");
        var second = Source("Pictures/PHOTO.JPG");
        var literal = Source("Screenshots/photo (3).jpg");
        var archive = new[] { Archive("photo (2).jpg"), Archive("photo.jpg", null) };
        var history = History(new BackupRecord(existing, archive[0]));
        var scan = new[] { second, literal, first, existing };
        var plan = Plan(scan, archive, history);
        var names = plan.Entries.ToDictionary(row => row.Source.RelativePath, row => row.TargetName);
        check(names[existing.RelativePath] == "photo (2).jpg" && names[first.RelativePath] == "photo (4).jpg" &&
            names[second.RelativePath] == "PHOTO (5).JPG" && names[literal.RelativePath] == "photo (3).jpg" &&
            Plan(scan.Reverse(), archive.Reverse(), history).Entries.All(row => names[row.Source.RelativePath] == row.TargetName),
            "Preserve verified target names and allocate deterministic suffixes around occupied and original names");

        var caseVariant = Source("DCIM/PHOTO.JPG");
        var otherStorage = Source("DCIM/photo.jpg", storage: "sd");
        var separate = Plan(new[] { existing, caseVariant, otherStorage }, archive, history);
        check(separate.ProposedCopies.Count == 2 &&
            separate.ProposedCopies.Select(row => row.TargetName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2,
            "Android source identity distinguishes case and storage while Windows destination names do not");
    }

    private static void CheckProfiles(Action<bool, string> check)
    {
        var source = new[] { Source("DCIM/a.jpg") };
        var archive = new[] { Archive("a.jpg") };
        var record = new BackupRecord(source[0], archive[0]);
        var foreignHistories = new[]
        {
            new BackupHistory("other-phone", "archive", new[] { record }),
            new BackupHistory("phone", "other-archive", new[] { record })
        };
        var plans = foreignHistories.Concat(new[] { null, History() }).Select(history => Plan(source, archive, history));
        check(plans.All(plan => plan.RequiresReconciliation && plan.ProposedCopies.Count == 0 &&
            plan.Entries.Single().Status == BackupStatus.NeedsReview),
            "A populated archive requires reconciliation without usable history for the selected pair");
        check(Plan(source, Array.Empty<BackupArchiveEntry>(), foreignHistories[0]).ProposedCopies.Single().Status == BackupStatus.New,
            "An empty archive can start with a fresh plan isolated from another profile");

        var established = History(record);
        var scan = source.Concat(new[] { Source("DCIM/new.jpg") });
        check(Plan(scan, archive, established, sourceComplete: false).ProposedCopies.Count == 0 &&
            Plan(scan, archive, established, archiveComplete: false).ProposedCopies.Count == 0,
            "An incomplete source or destination inventory produces no copy queue");
    }
}
