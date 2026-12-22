using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace PhoneGallery
{
    internal sealed class BackupIndex : IDisposable
    {
        private const int FormatVersion = 1;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly object gate = new object();
        private readonly FileStream stream;
        private readonly string sourceProfileId;
        private readonly string archiveProfileId;
        private readonly Dictionary<(string Storage, string Path), BackupRecord> records =
            new Dictionary<(string Storage, string Path), BackupRecord>();
        private readonly Dictionary<string, (string Storage, string Path)> targetOwners =
            new Dictionary<string, (string Storage, string Path)>(StringComparer.OrdinalIgnoreCase);
        private bool disposed;
        private bool writeFailed;
        private bool baselineReconciled;

        [DataContract]
        private sealed class Header
        {
            [DataMember(Name = "version", IsRequired = true)] public int Version;
            [DataMember(Name = "sourceProfile", IsRequired = true)] public string Source;
            [DataMember(Name = "archiveProfile", IsRequired = true)] public string Archive;
        }

        [DataContract]
        private sealed class EntryData
        {
            [DataMember(Name = "storage", IsRequired = true)] public string Storage;
            [DataMember(Name = "path", IsRequired = true)] public string Path;
            [DataMember(Name = "bytes", IsRequired = true)] public long? Bytes;
            [DataMember(Name = "modifiedUtc", IsRequired = true)] public long? Modified;
            [DataMember(Name = "verifiedCopy", IsRequired = true)] public CopyData Copy;
            [DataMember(Name = "review", EmitDefaultValue = false)] public bool Review;
            [DataMember(Name = "baseline", EmitDefaultValue = false)] public EntryData[] Baseline;
            [DataMember(Name = "attempt", EmitDefaultValue = false)] public string Attempt;
            [DataMember(Name = "attemptMismatchUtc", EmitDefaultValue = false)] public long? AttemptMismatch;
        }

        [DataContract]
        private sealed class CopyData
        {
            [DataMember(Name = "name", IsRequired = true)] public string Name;
            [DataMember(Name = "bytes", IsRequired = true)] public long? Bytes;
            [DataMember(Name = "modifiedUtc", IsRequired = true)] public long? Modified;
            [DataMember(Name = "sha256", IsRequired = true)] public string Sha256;
            [DataMember(Name = "verifiedUtc", IsRequired = true)] public long Verified;
        }

        private BackupIndex(FileStream stream, string sourceProfileId, string archiveProfileId)
        {
            this.stream = stream;
            this.sourceProfileId = sourceProfileId;
            this.archiveProfileId = archiveProfileId;
        }

        public static BackupIndex Open(string sourceProfileId, string archiveProfileId) =>
            Open(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PhoneGallery", "BackupIndex"), sourceProfileId, archiveProfileId);

        internal static BackupIndex Open(string directory, string sourceProfileId, string archiveProfileId)
        {
            if (string.IsNullOrWhiteSpace(sourceProfileId) || string.IsNullOrWhiteSpace(archiveProfileId))
                throw new ArgumentException("Source and archive profile identifiers are required.");

            var header = new Header { Version = FormatVersion, Source = sourceProfileId, Archive = archiveProfileId };
            directory = Directory.CreateDirectory(directory).FullName;
            CopyDestination.CheckDirectory(directory);
            // Length-prefix the first identifier so the pair has an unambiguous representation.
            string pair = sourceProfileId.Length.ToString(CultureInfo.InvariantCulture) + ":" + sourceProfileId + archiveProfileId;
            string fileName;
            using (var sha = SHA256.Create())
                fileName = BitConverter.ToString(sha.ComputeHash(Utf8.GetBytes(pair))).Replace("-", "") + ".jsonl";
            string path = Path.Combine(directory, fileName);
            if (!File.Exists(path))
                CreateJournal(path, header);

            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("A linked file cannot be used as a backup index.");
            var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            try
            {
                var index = new BackupIndex(file, sourceProfileId, archiveProfileId);
                index.Load();
                return index;
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        private static void CreateJournal(string path, Header header)
        {
            string temporary = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
            bool ownsTemporary = false;
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    ownsTemporary = true;
                    WriteLine(output, header);
                    output.Flush(true);
                }
                try
                {
                    File.Move(temporary, path);
                    ownsTemporary = false;
                }
                catch (IOException) when (File.Exists(path))
                {
                    // Another writer may have created the same profile.
                }
            }
            finally
            {
                if (ownsTemporary)
                    File.Delete(temporary);
            }
        }

        private void Load()
        {
            if (stream.Length == 0)
                throw new InvalidDataException("The backup index is empty.");
            stream.Seek(-1, SeekOrigin.End);
            if (stream.ReadByte() != '\n')
                throw new InvalidDataException("The backup index has an incomplete line.");
            stream.Position = 0;
            using (var reader = new StreamReader(stream, Utf8, false, 4096, leaveOpen: true))
            {
                long lineNumber = 1;
                try
                {
                    var header = ReadLine<Header>(reader.ReadLine());
                    if (header.Version != FormatVersion || header.Source != sourceProfileId || header.Archive != archiveProfileId)
                        throw new InvalidDataException("The backup index version or profile does not match.");
                    lineNumber++;
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        Replay(ReadLine<EntryData>(line));
                        lineNumber++;
                    }
                }
                catch (Exception ex) when (ex is SerializationException || ex is XmlException ||
                    ex is ArgumentException || ex is InvalidDataException || ex is CopyException)
                {
                    throw new InvalidDataException("Cannot load backup index at line " + lineNumber + ".", ex);
                }
            }
        }

        private void Replay(EntryData data)
        {
            if (data.Baseline != null)
            {
                if (data.Storage != null || data.Path != null || data.Bytes != null ||
                    data.Modified != null || data.Copy != null || data.Review || data.Attempt != null || data.AttemptMismatch != null)
                    throw new InvalidDataException("A baseline cannot also be a file record.");
                RequireEmptyHistory();
                var baseline = data.Baseline.Select(DecodeRecord).ToArray();
                ValidateBaseline(baseline);
                SaveBaselineInMemory(baseline);
                return;
            }

            var record = DecodeRecord(data);
            Validate(record);
            if (records.TryGetValue(SourceKey(record), out var previous) && record.VerifiedCopy == null &&
                (previous.VerifiedCopy != null || (previous.RequiresReview && !record.RequiresReview) ||
                    (previous.AttemptName != null && previous.AttemptName != record.AttemptName)))
                throw new InvalidDataException("A pending entry cannot replace a verified or unresolved record.");
            SaveInMemory(record);
        }

        private static BackupRecord DecodeRecord(EntryData data)
        {
            if (data == null || data.Baseline != null)
                throw new InvalidDataException("Expected a file record inside the backup history.");
            var source = new BackupSourceEntry(data.Storage, data.Path, data.Bytes, FromTicks(data.Modified));
            if (data.Copy == null)
                return new BackupRecord(source, requiresReview: data.Review, attemptName: data.Attempt,
                    attemptMismatchUtc: FromTicks(data.AttemptMismatch));
            var copy = new BackupArchiveEntry(data.Copy.Name, data.Copy.Bytes, FromTicks(data.Copy.Modified));
            return new BackupRecord(source, copy, data.Copy.Sha256,
                new DateTime(data.Copy.Verified, DateTimeKind.Utc), data.Review, data.Attempt, FromTicks(data.AttemptMismatch));
        }

        internal void RecordAttemptMismatch(BackupSourceEntry source, string target, DateTime modifiedUtc)
        {
            lock (gate)
            {
                RequireOpen();
                var record = new BackupRecord(source, attemptName: target, attemptMismatchUtc: modifiedUtc);
                if (!records.TryGetValue(SourceKey(record), out var previous) || previous.AttemptName != target ||
                    previous.AttemptName == null || previous.Source.Bytes != source.Bytes ||
                    previous.Source.ModifiedUtc != source.ModifiedUtc)
                    throw new InvalidOperationException("The attempted transfer has changed.");
                Append(record);
            }
        }

        public BackupHistory ReadHistory()
        {
            lock (gate)
            {
                RequireOpen();
                return new BackupHistory(sourceProfileId, archiveProfileId, records.Values, baselineReconciled);
            }
        }

        public void RecordPending(BackupSourceEntry source)
        {
            lock (gate)
            {
                RequireOpen();
                var record = new BackupRecord(source);
                if (records.TryGetValue(SourceKey(record), out var previous) &&
                    (previous.ReservedName != null || previous.RequiresReview || (previous.Source.Bytes == source.Bytes &&
                    previous.Source.ModifiedUtc == source.ModifiedUtc)))
                    return;
                Append(record);
            }
        }

        internal void RecordAttempt(BackupSourceEntry source, string target)
        {
            if (target == null)
                throw new ArgumentNullException(nameof(target));
            lock (gate)
            {
                RequireOpen();
                var record = new BackupRecord(source, attemptName: target);
                if (records.TryGetValue(SourceKey(record), out var previous))
                {
                    if (previous.RequiresReview || previous.VerifiedCopy != null)
                        throw new InvalidOperationException("The source does not have a pending transfer.");
                    if (previous.AttemptName != null)
                    {
                        if (previous.AttemptName != target || previous.Source.Bytes != source.Bytes ||
                            previous.Source.ModifiedUtc != source.ModifiedUtc)
                            throw new InvalidOperationException("The previous transfer attempt requires review.");
                        return;
                    }
                }
                Append(record);
            }
        }

        // Call after the final file exists and its contents have been verified.
        public void RecordVerified(BackupSourceEntry source, BackupArchiveEntry copy, string sha256, DateTime verifiedUtc)
        {
            if (copy == null)
                throw new ArgumentNullException(nameof(copy));
            lock (gate)
            {
                RequireOpen();
                Append(new BackupRecord(source, copy, sha256, verifiedUtc));
            }
        }

        private void Append(BackupRecord record)
        {
            Validate(record);
            AppendData(EncodeRecord(record));
            SaveInMemory(record);
        }

        // A complete baseline is one journal event. A canceled scan never publishes a partial baseline.
        internal void RecordBaseline(string sourceProfile, string archiveProfile, IReadOnlyList<BackupRecord> baseline)
        {
            lock (gate)
            {
                RequireOpen();
                if (sourceProfile != sourceProfileId || archiveProfile != archiveProfileId)
                    throw new InvalidOperationException("The baseline belongs to a different profile.");
                RequireEmptyHistory();
                var snapshot = baseline.ToArray();
                ValidateBaseline(snapshot);
                AppendData(new EntryData { Baseline = snapshot.Select(EncodeRecord).ToArray() });
                SaveBaselineInMemory(snapshot);
            }
        }

        private void RequireEmptyHistory()
        {
            if (baselineReconciled || records.Count != 0)
                throw new InvalidDataException("A baseline requires an index without earlier records.");
        }

        private void ValidateBaseline(IEnumerable<BackupRecord> baseline)
        {
            var sources = new HashSet<(string Storage, string Path)>();
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var record in baseline)
            {
                Validate(record);
                if (!sources.Add(SourceKey(record)) ||
                    record.AttemptName != null || (record.VerifiedCopy != null && !targets.Add(record.VerifiedCopy.Name)))
                    throw new InvalidDataException("The baseline contains duplicate source or archive identities.");
            }
        }

        private void SaveBaselineInMemory(IEnumerable<BackupRecord> baseline)
        {
            foreach (var record in baseline)
                SaveInMemory(record);
            baselineReconciled = true;
        }

        private static EntryData EncodeRecord(BackupRecord record)
        {
            var source = record.Source;
            var copy = record.VerifiedCopy;
            return new EntryData
            {
                Storage = source.StorageId, Path = source.RelativePath, Bytes = source.Bytes,
                Modified = source.ModifiedUtc?.Ticks,
                Review = record.RequiresReview,
                Attempt = record.AttemptName,
                AttemptMismatch = record.AttemptMismatchUtc?.Ticks,
                Copy = copy == null ? null : new CopyData
                {
                    Name = copy.Name, Bytes = copy.Bytes, Modified = copy.ModifiedUtc?.Ticks,
                    Sha256 = record.VerifiedSha256, Verified = record.VerifiedUtc.Value.Ticks
                }
            };
        }

        private void AppendData(EntryData data)
        {
            try
            {
                WriteLine(stream, data);
                stream.Flush(true);
            }
            catch (IOException)
            {
                writeFailed = true;
                throw;
            }
        }

        private void Validate(BackupRecord record)
        {
            var source = record.Source;
            if (source.Bytes < 0 || !IsUtcOrUnknown(source.ModifiedUtc))
                throw new InvalidDataException("The source metadata is invalid.");
            if (record.ReservedName != null)
            {
                CopyDestination.FilePath("", record.ReservedName);
                if (targetOwners.TryGetValue(record.ReservedName, out var owner) && !owner.Equals(SourceKey(record)))
                    throw new InvalidDataException("A target name belongs to a different source.");
            }
            if (record.AttemptName != null && (record.RequiresReview || record.VerifiedCopy != null ||
                !(source.Bytes > 0) || source.ModifiedUtc == null))
                throw new InvalidDataException("The transfer attempt metadata is invalid.");
            if (record.AttemptMismatchUtc != null &&
                (record.AttemptName == null || record.AttemptMismatchUtc.Value.Kind != DateTimeKind.Utc))
                throw new InvalidDataException("The transfer mismatch has no valid attempt metadata.");
            var copy = record.VerifiedCopy;
            if (copy == null)
                return;
            if (record.RequiresReview)
                throw new InvalidDataException("A verified pair cannot also require baseline review.");
            string hash = record.VerifiedSha256;
            if (!(source.Bytes > 0) || source.Bytes != copy.Bytes || !IsUtcOrUnknown(copy.ModifiedUtc) ||
                record.VerifiedUtc?.Kind != DateTimeKind.Utc || hash == null || hash.Length != 64)
                throw new InvalidDataException("The verified copy record is incomplete.");
            foreach (char digit in hash)
                if (!Uri.IsHexDigit(digit))
                    throw new InvalidDataException("The stored SHA-256 digest is invalid.");
        }

        private void SaveInMemory(BackupRecord record)
        {
            var key = SourceKey(record);
            if (records.TryGetValue(key, out var previous) && previous.ReservedName != null)
                targetOwners.Remove(previous.ReservedName);
            records[key] = record;
            if (record.ReservedName != null)
                targetOwners[record.ReservedName] = key;
        }

        private static (string Storage, string Path) SourceKey(BackupRecord record) =>
            (record.Source.StorageId, record.Source.RelativePath);

        private static bool IsUtcOrUnknown(DateTime? date) => date == null || date.Value.Kind == DateTimeKind.Utc;

        private static DateTime? FromTicks(long? ticks) =>
            ticks.HasValue ? new DateTime(ticks.Value, DateTimeKind.Utc) : (DateTime?)null;

        private static T ReadLine<T>(string line) where T : class
        {
            line = line?.Trim(' ', '\t', '\r');
            RequireSingleObject(line);
            using (var reader = JsonReaderWriterFactory.CreateJsonReader(Utf8.GetBytes(line), XmlDictionaryReaderQuotas.Max))
            {
                return (T)CreateSerializer<T>().ReadObject(reader);
            }
        }

        private static void RequireSingleObject(string line)
        {
            // The framework JSON reader can ignore bytes after the first root object.
            if (string.IsNullOrEmpty(line) || line[0] != '{')
                throw new InvalidDataException("Expected a backup index record.");
            int depth = 1;
            bool quoted = false;
            for (int i = 1; i < line.Length; i++)
            {
                char character = line[i];
                if (quoted && character == '\\')
                    i++;
                else if (character == '"')
                    quoted = !quoted;
                else if (!quoted && character == '{')
                    depth++;
                else if (!quoted && character == '}' && --depth == 0)
                {
                    if (i == line.Length - 1)
                        return;
                    break;
                }
            }
            throw new InvalidDataException("Expected one complete backup index record per line.");
        }

        private static void WriteLine<T>(Stream output, T value)
        {
            using (var buffer = new MemoryStream())
            {
                CreateSerializer<T>().WriteObject(buffer, value);
                buffer.WriteByte((byte)'\n');
                buffer.Position = 0;
                buffer.CopyTo(output);
            }
        }

        private static DataContractJsonSerializer CreateSerializer<T>() =>
            new DataContractJsonSerializer(typeof(T),
                new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = 2000000 });

        private void RequireOpen()
        {
            if (disposed)
                throw new ObjectDisposedException(nameof(BackupIndex));
            if (writeFailed)
                throw new IOException("The backup index could not be written. Close and reopen it before continuing.");
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed)
                    return;
                disposed = true;
                stream.Dispose();
            }
        }
    }
}
