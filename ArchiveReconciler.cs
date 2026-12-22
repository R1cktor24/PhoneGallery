using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace PhoneGallery
{
    internal sealed class ArchiveSource
    {
        public BackupSourceEntry Entry { get; }
        internal MediaItem Media { get; }

        public ArchiveSource(string storageId, MediaItem item)
        {
            if (item == null)
                throw new ArgumentNullException(nameof(item));
            if (item.RelativeFolder == null || string.IsNullOrWhiteSpace(item.Name) ||
                string.IsNullOrWhiteSpace(item.Id) || item.Name.IndexOfAny(new[] { '/', '\\' }) >= 0)
                throw new ArgumentException("Source media requires an identifier, relative folder and file name.", nameof(item));

            string folder = item.RelativeFolder.TrimEnd('/');
            string path = folder.Length == 0 ? item.Name : folder + "/" + item.Name;
            Entry = new BackupSourceEntry(storageId, path, item.Bytes, item.Dates.ModifiedUtc);
            Media = new MediaItem
            {
                Id = item.Id, Name = item.Name, Folder = item.Folder, RelativeFolder = item.RelativeFolder,
                Bytes = item.Bytes, Kind = item.Kind, Dates = item.Dates
            };
        }
    }

    internal sealed class ArchiveReconciler
    {
        private static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;
        private static readonly Regex NumberedSuffix = new Regex(@" \((?:[2-9]|[1-9][0-9]+)\)$",
            RegexOptions.CultureInvariant);

        private readonly string root;
        private readonly string sourceProfile;
        private readonly string archiveProfile;
        private readonly ArchiveSource[] source;
        private readonly BackupArchiveEntry[] archive;
        private readonly ILookup<long, BackupArchiveEntry> archiveBySize;
        private readonly HashSet<string> candidateNames;

        public int SourceReads { get; }
        public long SourceBytes { get; }

        // Preparation reads metadata only. The caller can display the estimated USB reads before Run.
        public ArchiveReconciler(string root, string sourceProfile, string archiveProfile,
            IEnumerable<ArchiveSource> source, bool sourceScanComplete, CancellationToken token)
        {
            if (!sourceScanComplete)
                throw new InvalidOperationException("The initial backup reconciliation requires a complete source scan.");
            if (string.IsNullOrWhiteSpace(sourceProfile) || string.IsNullOrWhiteSpace(archiveProfile))
                throw new ArgumentException("Source and archive profile identifiers are required.");
            token.ThrowIfCancellationRequested();
            CopyDestination.CheckDrive(root);
            this.root = Path.GetFullPath(root);
            this.sourceProfile = sourceProfile;
            this.archiveProfile = archiveProfile;
            this.source = source.ToArray();
            if (this.source.GroupBy(item => (item.Entry.StorageId, item.Entry.RelativePath)).Any(group => group.Count() > 1))
                throw new InvalidDataException("A source storage and path appear more than once.");
            archive = ReadArchive(token);
            archiveBySize = archive.ToLookup(entry => entry.Bytes.Value);
            candidateNames = new HashSet<string>(archive.Select(entry => entry.Name), NameComparer);
            candidateNames.UnionWith(archive.Select(entry => NumberedSuffix.Replace(
                Path.GetFileNameWithoutExtension(entry.Name), "") + Path.GetExtension(entry.Name)));
            var toRead = this.source.Where(item => item.Entry.Bytes > 0 && archiveBySize.Contains(item.Entry.Bytes.Value)).ToArray();
            SourceReads = toRead.Length;
            SourceBytes = toRead.Sum(item => item.Entry.Bytes.Value);
        }

        public BackupHistory Run(IContentReader reader, BackupIndex index, CancellationToken token,
            Action<int, int> progress = null)
        {
            token.ThrowIfCancellationRequested();
            var history = index.ReadHistory();
            if (history.SourceProfileId != sourceProfile || history.ArchiveProfileId != archiveProfile)
                throw new InvalidOperationException("The backup index belongs to a different profile.");
            if (history.BaselineReconciled || history.Records.Count != 0)
                throw new InvalidOperationException("This backup profile already has history.");
            RequireSameArchive(token);

            var baseline = new List<BackupRecord>(source.Length);
            int readCount = 0;
            foreach (var group in source.GroupBy(item => item.Entry.Bytes))
            {
                token.ThrowIfCancellationRequested();
                if (!(group.Key > 0))
                {
                    baseline.AddRange(group.Select(item => new BackupRecord(item.Entry, requiresReview: true)));
                    continue;
                }

                var candidates = archiveBySize[group.Key.Value];
                if (!candidates.Any())
                {
                    baseline.AddRange(group.Select(item => Unmatched(item.Entry)));
                    continue;
                }

                // Compare an entire size group so two equal sources never claim one archive file.
                var originals = group.Select(item =>
                {
                    string hash = VerifiedCopy.HashSource(reader, item.Media, token);
                    progress?.Invoke(++readCount, SourceReads);
                    return (Source: item.Entry, Hash: hash);
                }).ToLookup(item => item.Hash, StringComparer.Ordinal);
                var copies = candidates.Select(entry => (Entry: entry, Hash: HashArchive(entry, token)))
                    .ToLookup(item => item.Hash, StringComparer.Ordinal);
                foreach (var matches in originals)
                {
                    var targets = copies[matches.Key];
                    if (matches.Count() == 1 && targets.Count() == 1)
                    {
                        baseline.Add(new BackupRecord(matches.Single().Source, targets.Single().Entry,
                            matches.Key, DateTime.UtcNow));
                    }
                    else if (targets.Any())
                    {
                        baseline.AddRange(matches.Select(item => new BackupRecord(item.Source, requiresReview: true)));
                    }
                    else
                    {
                        baseline.AddRange(matches.Select(item => Unmatched(item.Source)));
                    }
                }
            }

            RequireSameArchive(token);
            token.ThrowIfCancellationRequested();
            index.RecordBaseline(sourceProfile, archiveProfile, baseline);
            return index.ReadHistory();
        }

        private BackupRecord Unmatched(BackupSourceEntry entry) =>
            new BackupRecord(entry, requiresReview: candidateNames.Contains(entry.Name));

        private BackupArchiveEntry[] ReadArchive(CancellationToken token)
        {
            CopyDestination.CheckDirectory(root);
            var results = new List<BackupArchiveEntry>();
            foreach (var file in new DirectoryInfo(root).EnumerateFiles())
            {
                token.ThrowIfCancellationRequested();
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length <= 0 ||
                    Formats.Identify(file.Name, MediaKind.Other) == MediaKind.Other)
                    continue;
                CopyDestination.FilePath(root, file.Name);
                results.Add(new BackupArchiveEntry(file.Name, file.Length, file.LastWriteTimeUtc));
            }
            if (results.GroupBy(entry => entry.Name, NameComparer).Any(group => group.Count() > 1))
                throw new InvalidDataException("Archive file names differ only by case.");
            return results.OrderBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
        }

        private void RequireSameArchive(CancellationToken token)
        {
            var current = ReadArchive(token);
            if (current.Length != archive.Length || !current.Zip(archive, SameFile).All(equal => equal))
                throw new IOException("The archive changed. Scan it again before reconciling.");
        }

        private static bool SameFile(BackupArchiveEntry current, BackupArchiveEntry previous) =>
            current.Name == previous.Name && current.Bytes == previous.Bytes && current.ModifiedUtc == previous.ModifiedUtc;

        private string HashArchive(BackupArchiveEntry entry, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            CopyDestination.CheckDirectory(root);
            string path = CopyDestination.FilePath(root, entry.Name);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("An archive file became a link.");
            using (var input = File.OpenRead(path))
            {
                if (input.Length != entry.Bytes || File.GetLastWriteTimeUtc(path) != entry.ModifiedUtc)
                    throw new IOException("The archive file changed during reconciliation.");
                return VerifiedCopy.HashExisting(input, entry.Bytes.Value, token);
            }
        }
    }
}
