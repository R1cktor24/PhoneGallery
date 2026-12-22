using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace PhoneGallery
{
    internal sealed class BackupPreview
    {
        public IncrementalBackupPlan Plan { get; }
        public string Folder { get; }
        public long Available { get; }
        public IReadOnlyList<BackupPlanEntry> RecoveryCandidates { get; }
        internal string ArchiveProfile { get; }
        internal ArchiveReconciler Reconciler { get; }
        internal bool IsQuick { get; }

        internal BackupPreview(string folder, string profile, IncrementalBackupPlan plan,
            long available, ArchiveReconciler reconciler, bool quick)
        {
            Folder = folder;
            ArchiveProfile = profile;
            Plan = plan;
            Available = available;
            RecoveryCandidates = Array.AsReadOnly(plan.Entries
                .Where(row => row.Status == BackupStatus.RecoverableAttempt).ToArray());
            Reconciler = reconciler;
            IsQuick = quick;
        }
    }

    internal sealed class IncrementalBackupSession
    {
        private readonly IContentReader reader;
        private readonly string sourceProfile;
        private readonly string sourceFolder;
        private readonly string indexDirectory;
        private readonly ArchiveSource[] source;
        private readonly Dictionary<BackupSourceEntry, MediaItem> media;

        internal IncrementalBackupSession(ISource scanSource, IEnumerable<MediaItem> items, string indexDirectory = null)
        {
            reader = (IContentReader)scanSource;
            if (scanSource is PhoneSource phone)
                sourceProfile = "phone:" + phone.DeviceId;
            else if (scanSource is FolderSource folder)
            {
                sourceFolder = Path.GetFullPath(folder.Root);
                sourceProfile = "folder:" + FolderIdentity(sourceFolder);
            }
            else throw new ArgumentException("Unsupported backup source.", nameof(scanSource));
            this.indexDirectory = indexDirectory;
            source = items.Select(item => new ArchiveSource(item.StorageId, item)).ToArray();
            media = source.ToDictionary(item => item.Entry, item => item.Media);
        }

        internal BackupPreview Prepare(string folder, CancellationToken token)
        {
            CopyDestination.CheckDrive(folder);
            folder = Path.GetFullPath(folder);
            if (sourceFolder != null && Overlap(sourceFolder, folder))
                throw new CopyException("Вибери папку архіву за межами папки джерела.");
            string profile = FolderIdentity(folder);
            using (var index = Open(profile))
                return ReadPlan(folder, profile, index, token);
        }

        internal BackupPreview FindNew(BackupPreview preview, CancellationToken token)
        {
            if (preview.Reconciler == null)
                throw new InvalidOperationException("Quick discovery requires an unindexed archive.");
            RequireSameFolder(preview);
            using (var main = Open(preview.ArchiveProfile))
            using (var quick = OpenQuick(main))
                return ReadPlan(preview.Folder, preview.ArchiveProfile, quick, token, true);
        }

        internal BackupPreview Reconcile(BackupPreview preview, CancellationToken token, Action<int, int> progress)
        {
            var reconciler = preview.Reconciler ?? throw new InvalidOperationException("The preview has no reconciliation.");
            RequireSameFolder(preview);
            using (var index = Open(preview.ArchiveProfile))
            {
                reconciler.Run(reader, index, token, progress);
                return ReadPlan(preview.Folder, preview.ArchiveProfile, index, token);
            }
        }

        internal BackupPreview Copy(BackupPreview preview, IReadOnlyList<BackupPlanEntry> selection, CancellationToken token,
            Action<int, int, string, CopyStage> progress)
        {
            RequireSameFolder(preview);
            using (var main = Open(preview.ArchiveProfile))
            using (var quick = preview.IsQuick ? OpenQuick(main) : null)
            {
                var index = quick ?? main;
                var current = ReadPlan(preview.Folder, preview.ArchiveProfile, index, token, preview.IsQuick);
                var confirmed = new HashSet<(BackupSourceEntry Source, string Name)>(selection.Select(Identity));
                var queue = current.Plan.ProposedCopies.Where(row => confirmed.Contains(Identity(row))).ToArray();
                if (queue.Length == 0 || queue.Length != selection.Count)
                    throw new CopyException("Архів або план змінився. Онови список і підтвердь новий план.");
                if (queue.Sum(row => row.Source.Bytes.Value) > current.Available)
                    throw new CopyException("На диску бракує місця для вибраних файлів.");

                int done = 0;
                foreach (var row in queue)
                {
                    token.ThrowIfCancellationRequested();
                    RequireSameFolder(preview);
                    var item = media[row.Source];
                    RequireUnchangedSource(row);
                    CopyDestination.Prepare(preview.Folder, item, row.TargetName);
                    index.RecordAttempt(row.Source, row.TargetName);
                    CopyStage? lastStage = null;
                    VerifiedCopy.Run(reader, item, preview.Folder, token, (stage, _) =>
                    {
                        if (stage == lastStage) return;
                        lastStage = stage;
                        progress?.Invoke(done + 1, queue.Length, row.TargetName, stage);
                    }, row.TargetName, copy =>
                    {
                        RequireUnchangedSource(row);
                        var saved = new FileInfo(copy.FilePath);
                        index.RecordVerified(row.Source, new BackupArchiveEntry(saved.Name, saved.Length,
                            saved.LastWriteTimeUtc), copy.CopyHash, DateTime.UtcNow);
                    });
                    done++;
                }

                return ReadPlan(preview.Folder, preview.ArchiveProfile, index, token, preview.IsQuick);
            }
        }

        internal BackupPreview Recover(BackupPreview preview, CancellationToken token, Action<int, int, string> progress)
        {
            RequireSameFolder(preview);
            using (var main = Open(preview.ArchiveProfile))
            using (var quick = preview.IsQuick ? OpenQuick(main) : null)
            {
                var index = quick ?? main;
                var current = ReadPlan(preview.Folder, preview.ArchiveProfile, index, token, preview.IsQuick);
                var candidates = current.RecoveryCandidates;
                if (candidates.Count == 0 || !candidates.Select(Identity).SequenceEqual(
                    preview.RecoveryCandidates.Select(Identity)))
                    throw new CopyException("Список перерваних копій змінився. Онови план.");

                int done = 0;
                foreach (var row in candidates)
                {
                    token.ThrowIfCancellationRequested();
                    RequireSameFolder(preview);
                    RequireUnchangedSource(row);
                    string path = CopyDestination.FilePath(preview.Folder, row.TargetName);
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new CopyException("Файл перерваної копії є посиланням. Перевір архів.");
                    progress?.Invoke(++done, candidates.Count, row.TargetName);
                    using (var existing = File.OpenRead(path))
                    {
                        long expected = row.Source.Bytes.Value;
                        if (existing.Length != expected)
                            throw new CopyException("Розмір перерваної копії змінився. Онови план.");
                        var modified = File.GetLastWriteTimeUtc(path);
                        string originalHash = VerifiedCopy.HashSource(reader, media[row.Source], token);
                        string archiveHash = VerifiedCopy.HashExisting(existing, expected, token);
                        RequireUnchangedSource(row);
                        token.ThrowIfCancellationRequested();
                        if (originalHash == archiveHash)
                            index.RecordVerified(row.Source, new BackupArchiveEntry(row.TargetName, expected, modified),
                                archiveHash, DateTime.UtcNow);
                        else index.RecordAttemptMismatch(row.Source, row.TargetName, modified);
                    }
                }
                return ReadPlan(preview.Folder, preview.ArchiveProfile, index, token, preview.IsQuick);
            }
        }

        private void RequireUnchangedSource(BackupPlanEntry row)
        {
            if (sourceFolder != null && File.GetLastWriteTimeUtc(media[row.Source].Id) != row.Source.ModifiedUtc)
                throw new CopyException("Файл джерела змінився. Повтори сканування.");
        }

        private BackupPreview ReadPlan(string folder, string profile, BackupIndex index, CancellationToken token,
            bool quick = false)
        {
            var drive = CopyDestination.CheckDrive(folder);
            var inventory = new List<BackupArchiveEntry>();
            foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (item is FileInfo file && (file.Attributes & FileAttributes.ReparsePoint) == 0)
                    inventory.Add(new BackupArchiveEntry(file.Name, file.Length, file.LastWriteTimeUtc));
                else inventory.Add(new BackupArchiveEntry(item.Name, null, null));
            }
            var plan = BackupPlanner.Plan(sourceProfile, quick ? QuickProfile(profile) : profile,
                source.Select(item => item.Entry), inventory, index.ReadHistory(), true, true, quick);
            var reconciler = plan.RequiresReconciliation
                ? new ArchiveReconciler(folder, sourceProfile, profile, source, true, token) : null;
            return new BackupPreview(folder, profile, plan, drive.AvailableFreeSpace, reconciler, quick);
        }

        // Keep the main journal locked. A quick transfer must never establish a full baseline.
        private BackupIndex OpenQuick(BackupIndex main)
        {
            var history = main.ReadHistory();
            if (history.BaselineReconciled || history.Records.Count > 0)
                throw new CopyException("Для архіву вже є історія. Онови план.");
            return Open(QuickProfile(history.ArchiveProfileId));
        }

        private static string QuickProfile(string profile) => profile + "|quick";

        private BackupIndex Open(string profile) => indexDirectory == null
            ? BackupIndex.Open(sourceProfile, profile) : BackupIndex.Open(indexDirectory, sourceProfile, profile);

        private static (BackupSourceEntry Source, string Name) Identity(BackupPlanEntry entry) =>
            (entry.Source, entry.TargetName);

        private static string FolderIdentity(string path)
        {
            var directory = new DirectoryInfo(path);
            if (!directory.Exists)
                throw new DirectoryNotFoundException();
            return directory.FullName.TrimEnd('\\').ToUpperInvariant() + "|" +
                directory.CreationTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        private static bool Overlap(string first, string second)
        {
            first = first.TrimEnd('\\') + "\\";
            second = second.TrimEnd('\\') + "\\";
            return first.StartsWith(second, StringComparison.OrdinalIgnoreCase) ||
                second.StartsWith(first, StringComparison.OrdinalIgnoreCase);
        }

        private void RequireSameFolder(BackupPreview preview)
        {
            CopyDestination.CheckDrive(preview.Folder);
            if (FolderIdentity(preview.Folder) != preview.ArchiveProfile)
                throw new CopyException("Папка архіву змінилася. Вибери її заново.");
            if (sourceFolder != null && sourceProfile != "folder:" + FolderIdentity(sourceFolder))
                throw new CopyException("Папка джерела змінилася. Повтори сканування.");
        }
    }
}
