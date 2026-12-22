using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace PhoneGallery
{
    internal enum BackupStatus
    {
        New,
        Pending,
        UnchangedMetadata,
        SourceChanged,
        ArchiveMissing,
        ArchiveChanged,
        PossibleMove,
        RecoverableAttempt,
        UnverifiedMatch,
        PossibleMatch,
        NeedsReview
    }

    internal sealed class BackupSourceEntry
    {
        public string StorageId { get; }
        public string RelativePath { get; }
        public string Name => RelativePath.Substring(RelativePath.LastIndexOf('/') + 1);
        public long? Bytes { get; }
        public DateTime? ModifiedUtc { get; }

        public BackupSourceEntry(string storageId, string relativePath, long? bytes, DateTime? modifiedUtc)
        {
            if (string.IsNullOrWhiteSpace(storageId))
                throw new ArgumentException("A storage identifier is required.", nameof(storageId));
            if (string.IsNullOrWhiteSpace(relativePath) || relativePath.Contains("\\") ||
                relativePath.Split('/').Any(part => part.Length == 0 || part == "." || part == ".."))
                throw new ArgumentException("A storage-relative file path is required.", nameof(relativePath));
            StorageId = storageId;
            RelativePath = relativePath;
            Bytes = bytes;
            ModifiedUtc = modifiedUtc;
        }
    }

    internal sealed class BackupArchiveEntry
    {
        public string Name { get; }
        public long? Bytes { get; }
        public DateTime? ModifiedUtc { get; }

        // Include occupied directory and link names in the inventory with unknown metadata.
        public BackupArchiveEntry(string name, long? bytes, DateTime? modifiedUtc)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("An archive entry name is required.", nameof(name));
            Name = name;
            Bytes = bytes;
            ModifiedUtc = modifiedUtc;
        }
    }

    internal sealed class BackupRecord
    {
        public BackupSourceEntry Source { get; }
        public BackupArchiveEntry VerifiedCopy { get; }
        public string VerifiedSha256 { get; }
        public DateTime? VerifiedUtc { get; }
        public bool RequiresReview { get; }
        public string AttemptName { get; }
        public DateTime? AttemptMismatchUtc { get; }
        internal string ReservedName => VerifiedCopy?.Name ?? AttemptName;

        // A missing verified copy means the source was previously seen but still needs a backup.
        public BackupRecord(BackupSourceEntry source, BackupArchiveEntry verifiedCopy = null,
            string verifiedSha256 = null, DateTime? verifiedUtc = null, bool requiresReview = false,
            string attemptName = null, DateTime? attemptMismatchUtc = null)
        {
            Source = source ?? throw new ArgumentNullException(nameof(source));
            VerifiedCopy = verifiedCopy;
            VerifiedSha256 = verifiedSha256;
            VerifiedUtc = verifiedUtc;
            RequiresReview = requiresReview;
            AttemptName = attemptName;
            AttemptMismatchUtc = attemptMismatchUtc;
        }
    }

    internal sealed class BackupHistory
    {
        public string SourceProfileId { get; }
        public string ArchiveProfileId { get; }
        public IReadOnlyList<BackupRecord> Records { get; }
        public bool BaselineReconciled { get; }

        public BackupHistory(string sourceProfileId, string archiveProfileId, IEnumerable<BackupRecord> records,
            bool baselineReconciled = false)
        {
            SourceProfileId = sourceProfileId;
            ArchiveProfileId = archiveProfileId;
            Records = Array.AsReadOnly(records.ToArray());
            BaselineReconciled = baselineReconciled;
        }
    }

    internal sealed class BackupPlanEntry
    {
        public BackupSourceEntry Source { get; }
        public BackupStatus Status { get; }
        public string TargetName { get; }

        public BackupPlanEntry(BackupSourceEntry source, BackupStatus status, string targetName = null)
        {
            Source = source;
            Status = status;
            TargetName = targetName;
        }
    }

    internal sealed class IncrementalBackupPlan
    {
        public bool RequiresReconciliation { get; }
        public IReadOnlyList<BackupPlanEntry> Entries { get; }
        public IReadOnlyList<BackupPlanEntry> ProposedCopies { get; }

        public IncrementalBackupPlan(bool requiresReconciliation, BackupPlanEntry[] entries)
        {
            RequiresReconciliation = requiresReconciliation;
            Entries = Array.AsReadOnly(entries);
            ProposedCopies = Array.AsReadOnly(entries
                .Where(entry => entry.Status == BackupStatus.New || entry.Status == BackupStatus.Pending).ToArray());
        }
    }

    internal static class BackupPlanner
    {
        private static readonly StringComparer ArchiveNames = StringComparer.OrdinalIgnoreCase;
        private static readonly Regex NumberedSuffix = new Regex(@" \((?:[2-9]|[1-9][0-9]+)\)$",
            RegexOptions.CultureInvariant);

        internal static HashSet<string> CandidateNames(IEnumerable<BackupArchiveEntry> entries)
        {
            var names = new HashSet<string>(ArchiveNames);
            foreach (var entry in entries)
            {
                names.Add(entry.Name);
                names.Add(NumberedSuffix.Replace(Path.GetFileNameWithoutExtension(entry.Name), "") +
                    Path.GetExtension(entry.Name));
            }
            return names;
        }

        public static IncrementalBackupPlan Plan(string sourceProfileId, string archiveProfileId,
            IEnumerable<BackupSourceEntry> source, IEnumerable<BackupArchiveEntry> archive,
            BackupHistory history, bool sourceScanComplete, bool archiveScanComplete, bool quick = false)
        {
            if (string.IsNullOrWhiteSpace(sourceProfileId) || string.IsNullOrWhiteSpace(archiveProfileId))
                throw new ArgumentException("Source and archive profile identifiers are required.");

            var sourceByPath = source.ToLookup(SourceKey);
            var archiveByName = archive.ToLookup(entry => entry.Name, ArchiveNames);
            // The source profile includes the device and the set of scanned folders.
            bool matchingProfile = history != null && history.SourceProfileId == sourceProfileId &&
                history.ArchiveProfileId == archiveProfileId;
            var records = matchingProfile ? history.Records : Array.Empty<BackupRecord>();
            bool reconcile = !quick && records.Count == 0 && archiveByName.Count > 0 &&
                !(matchingProfile && history.BaselineReconciled);
            if (reconcile || !sourceScanComplete || !archiveScanComplete)
            {
                return new IncrementalBackupPlan(reconcile, sourceByPath.SelectMany(group => group)
                    .Select(entry => new BackupPlanEntry(entry, BackupStatus.NeedsReview)).ToArray());
            }

            var inventory = archiveByName.SelectMany(group => group);
            var sizes = quick ? new HashSet<long?>(inventory.Select(item => item.Bytes)) : null;
            var names = quick ? CandidateNames(inventory) : null;
            var previousByPath = records.ToLookup(record => SourceKey(record.Source));
            var previousByTarget = records.Where(record => record.ReservedName != null)
                .ToLookup(record => record.ReservedName, ArchiveNames);
            var missingSourceSizes = new HashSet<(string Storage, long Bytes)>(records
                .Where(record => record.Source.Bytes > 0 && !sourceByPath.Contains(SourceKey(record.Source)))
                .Select(record => (record.Source.StorageId, record.Source.Bytes.Value)));
            var reserved = new HashSet<string>(archiveByName.Select(group => group.Key), ArchiveNames);
            reserved.UnionWith(previousByTarget.Select(group => group.Key));
            var originalNames = new HashSet<string>(sourceByPath.SelectMany(group => group)
                .Select(entry => entry.Name), ArchiveNames);

            var entries = new List<BackupPlanEntry>();
            foreach (var group in sourceByPath.OrderBy(group => group.Key.Storage, StringComparer.Ordinal)
                .ThenBy(group => group.Key.Path, StringComparer.Ordinal))
            {
                var previous = previousByPath[group.Key].ToArray();
                bool ambiguousSource = group.Count() > 1 || previous.Length > 1;
                foreach (var entry in group)
                {
                    if (ambiguousSource || !HasMetadata(entry.Bytes, entry.ModifiedUtc) || !IsValidMediaName(entry.Name))
                    {
                        entries.Add(new BackupPlanEntry(entry, BackupStatus.NeedsReview));
                        continue;
                    }

                    var record = previous.SingleOrDefault();
                    if (record?.RequiresReview == true)
                    {
                        entries.Add(new BackupPlanEntry(entry, BackupStatus.NeedsReview));
                        continue;
                    }
                    if (record?.VerifiedCopy != null)
                    {
                        string target = record.VerifiedCopy.Name;
                        var copies = archiveByName[target].ToArray();
                        var status = previousByTarget[target].Count() > 1 || copies.Length > 1 || !IsValidMediaName(target)
                            ? BackupStatus.NeedsReview
                            : CompareVerified(entry, record, copies.SingleOrDefault());
                        entries.Add(new BackupPlanEntry(entry, status, target));
                        continue;
                    }

                    // A size hit can be a renamed copy. Only a content check can resolve it.
                    if (quick && (record?.AttemptName == null || !archiveByName.Contains(record.AttemptName)) &&
                        (names.Contains(entry.Name) || sizes.Contains(entry.Bytes)))
                    {
                        var matches = archiveByName[entry.Name];
                        var status = matches.Count() == 1 && matches.Single().Bytes == entry.Bytes
                            ? BackupStatus.UnverifiedMatch : BackupStatus.PossibleMatch;
                        entries.Add(new BackupPlanEntry(entry, status));
                        continue;
                    }

                    if (record?.AttemptName != null)
                    {
                        string target = record.AttemptName;
                        var status = BackupStatus.NeedsReview;
                        if (previousByTarget[target].Count() == 1 && IsValidMediaName(target) &&
                            entry.Bytes == record.Source.Bytes && entry.ModifiedUtc == record.Source.ModifiedUtc)
                        {
                            var copies = archiveByName[target];
                            if (!copies.Any())
                                status = BackupStatus.Pending;
                            else if (copies.Count() == 1)
                            {
                                var copy = copies.Single();
                                if (copy.Bytes == entry.Bytes && copy.ModifiedUtc?.Kind == DateTimeKind.Utc &&
                                    copy.ModifiedUtc != record.AttemptMismatchUtc)
                                    status = BackupStatus.RecoverableAttempt;
                            }
                        }
                        entries.Add(new BackupPlanEntry(entry, status, target));
                        continue;
                    }

                    if (record == null && missingSourceSizes.Contains((entry.StorageId, entry.Bytes.Value)))
                    {
                        entries.Add(new BackupPlanEntry(entry, BackupStatus.PossibleMove));
                        continue;
                    }

                    string name = ReserveName(entry.Name, originalNames, reserved);
                    entries.Add(new BackupPlanEntry(entry, record == null ? BackupStatus.New : BackupStatus.Pending, name));
                }
            }

            return new IncrementalBackupPlan(false, entries.ToArray());
        }

        private static (string Storage, string Path) SourceKey(BackupSourceEntry entry) =>
            (entry.StorageId, entry.RelativePath);

        private static bool HasMetadata(long? bytes, DateTime? modifiedUtc) =>
            bytes > 0 && modifiedUtc?.Kind == DateTimeKind.Utc;

        private static BackupStatus CompareVerified(BackupSourceEntry source, BackupRecord record,
            BackupArchiveEntry archive)
        {
            var previous = record.Source;
            var copy = record.VerifiedCopy;
            if (!HasMetadata(previous.Bytes, previous.ModifiedUtc))
                return BackupStatus.NeedsReview;
            if (source.Bytes != previous.Bytes || source.ModifiedUtc != previous.ModifiedUtc)
                return BackupStatus.SourceChanged;
            if (archive == null)
                return BackupStatus.ArchiveMissing;
            if (!HasMetadata(archive.Bytes, archive.ModifiedUtc) || !HasMetadata(copy.Bytes, copy.ModifiedUtc) ||
                copy.Bytes != previous.Bytes)
                return BackupStatus.NeedsReview;
            return archive.Bytes == copy.Bytes && archive.ModifiedUtc == copy.ModifiedUtc
                ? BackupStatus.UnchangedMetadata : BackupStatus.ArchiveChanged;
        }

        private static bool IsValidMediaName(string name)
        {
            try
            {
                CopyDestination.FilePath("", name);
                return true;
            }
            catch (CopyException)
            {
                return false;
            }
        }

        private static string ReserveName(string name, HashSet<string> originalNames, HashSet<string> reserved)
        {
            if (reserved.Add(name))
                return name;

            string stem = Path.GetFileNameWithoutExtension(name);
            string extension = Path.GetExtension(name);
            for (int suffix = 2; ; suffix++)
            {
                string candidate = stem + " (" + suffix.ToString(CultureInfo.InvariantCulture) + ")" + extension;
                if (!originalNames.Contains(candidate) && reserved.Add(candidate))
                    return candidate;
            }
        }
    }
}
