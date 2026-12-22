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
        public long Required { get; }
        public long Available { get; }
        public bool CanCopy => Plan.ProposedCopies.Count > 0 && Required <= Available;
        internal string ArchiveProfile { get; }
        internal ArchiveReconciler Reconciler { get; }

        internal BackupPreview(string folder, string profile, IncrementalBackupPlan plan,
            long available, ArchiveReconciler reconciler)
        {
            Folder = folder;
            ArchiveProfile = profile;
            Plan = plan;
            Available = available;
            Required = plan.ProposedCopies.Sum(row => row.Source.Bytes.Value);
            Reconciler = reconciler;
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

        internal BackupPreview Copy(BackupPreview preview, CancellationToken token,
            Action<int, int, string, CopyStage> progress)
        {
            RequireSameFolder(preview);
            using (var index = Open(preview.ArchiveProfile))
            {
                var current = ReadPlan(preview.Folder, preview.ArchiveProfile, index, token);
                if (!current.CanCopy || !current.Plan.ProposedCopies.Select(Identity).SequenceEqual(
                    preview.Plan.ProposedCopies.Select(Identity)))
                    throw new CopyException("Архів або план змінився. Онови список і підтвердь новий план.");

                int done = 0;
                foreach (var row in current.Plan.ProposedCopies)
                {
                    token.ThrowIfCancellationRequested();
                    RequireSameFolder(preview);
                    var item = media[row.Source];
                    if (sourceFolder != null && File.GetLastWriteTimeUtc(item.Id) != row.Source.ModifiedUtc)
                        throw new CopyException("Файл джерела змінився. Повтори сканування.");
                    CopyDestination.Prepare(preview.Folder, item, row.TargetName);
                    index.RecordAttempt(row.Source, row.TargetName);
                    CopyStage? lastStage = null;
                    VerifiedCopy.Run(reader, item, preview.Folder, token, (stage, _) =>
                    {
                        if (stage == lastStage) return;
                        lastStage = stage;
                        progress?.Invoke(done + 1, current.Plan.ProposedCopies.Count, row.TargetName, stage);
                    }, row.TargetName, copy =>
                    {
                        var saved = new FileInfo(copy.FilePath);
                        index.RecordVerified(row.Source, new BackupArchiveEntry(saved.Name, saved.Length,
                            saved.LastWriteTimeUtc), copy.CopyHash, DateTime.UtcNow);
                    });
                    done++;
                }

                return ReadPlan(preview.Folder, preview.ArchiveProfile, index, token);
            }
        }

        private BackupPreview ReadPlan(string folder, string profile, BackupIndex index, CancellationToken token)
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
            var plan = BackupPlanner.Plan(sourceProfile, profile, source.Select(item => item.Entry), inventory,
                index.ReadHistory(), true, true);
            var reconciler = plan.RequiresReconciliation
                ? new ArchiveReconciler(folder, sourceProfile, profile, source, true, token) : null;
            return new BackupPreview(folder, profile, plan, drive.AvailableFreeSpace, reconciler);
        }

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
