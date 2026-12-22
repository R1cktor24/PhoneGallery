using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PhoneGallery
{
    internal enum BatchState { Pending, Existing, Copied, Matched, Blocked, Failed }

    internal sealed class BatchRow
    {
        internal readonly MediaItem Item;
        internal BatchState State;
        public string Source => Item.Folder + Item.Name;
        public string Target { get; internal set; }
        public string Size => Item.Size;
        public string Result { get; internal set; } = "До копіювання";
        public bool DateWarning { get; internal set; }
        public bool Verified => State == BatchState.Copied || State == BatchState.Matched;
        public bool Problem => State == BatchState.Blocked || State == BatchState.Failed || DateWarning;

        public BatchRow(MediaItem item) { Item = item; Target = item.Name; }
    }

    internal sealed class BatchPlan
    {
        public readonly List<BatchRow> Rows = new List<BatchRow>();
        public long Required { get; private set; }
        public long Available { get; private set; }
        public long Total { get; private set; }
        public int Renamed { get; private set; }
        public int Existing { get; private set; }
        public int Blocked { get; private set; }
        public int Copied { get; private set; }
        public int Matched { get; private set; }
        public bool CanRun => Total > 0 && Required <= Available;
        readonly string root;
        bool started;

        public BatchPlan(MediaItem[] files, string folder, CancellationToken token)
        {
            var drive = CopyDestination.CheckDrive(folder);
            root = Path.GetFullPath(folder);
            var reserved = new HashSet<string>(files.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
            var next = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            // Reserve real names first so a generated suffix never takes another item's name.
            foreach (var item in files.OrderBy(f => f.Folder, StringComparer.Ordinal)
                .ThenBy(f => f.Name, StringComparer.Ordinal).ThenBy(f => f.Id, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                var row = new BatchRow(item);
                Rows.Add(row);
                try
                {
                    if (!(item.Bytes > 0)) throw new CopyException("Невідомий розмір або порожній файл.");
                    string path = CopyDestination.FilePath(root, item.Name);
                    if (next.TryGetValue(item.Name, out int suffix))
                    {
                        string stem = Path.GetFileNameWithoutExtension(item.Name);
                        string extension = Path.GetExtension(item.Name);
                        do { row.Target = $"{stem} ({suffix++}){extension}"; } while (!reserved.Add(row.Target));
                        path = CopyDestination.FilePath(root, row.Target);
                        next[item.Name] = suffix;
                        Renamed++;
                    }
                    else next[item.Name] = 2;
                    if (string.Equals(item.Id, path, StringComparison.OrdinalIgnoreCase))
                        throw new CopyException("Це сам оригінал. Вибери іншу папку.");
                    if (Directory.Exists(path)) throw new CopyException("Ім’я зайняте папкою.");
                    if (File.Exists(path))
                    {
                        var info = new FileInfo(path);
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length != item.Bytes)
                            throw new CopyException("Ім’я зайняте. Вибери іншу папку.");
                        row.State = BatchState.Existing;
                        row.Result = "Звірити наявний файл";
                        Existing++;
                    }
                    else Required = checked(Required + item.Bytes.Value);
                    Total = checked(Total + item.Bytes.Value);
                }
                catch (Exception ex) when (Catalog.Recoverable(ex))
                {
                    row.State = BatchState.Blocked;
                    row.Result = ex is CopyException ? ex.Message : "Перевір назву й доступ до папки.";
                    Blocked++;
                }
            }
            // Freeze target names before ordering the queue by source date.
            Rows = Rows.OrderByDescending(row => row.Item.GalleryUtc).ToList();
            Available = drive.AvailableFreeSpace;
        }

        public void Run(IContentReader reader, CancellationToken token,
            Action<int, BatchRow, CopyStage, long, double> progress)
        {
            if (started || !CanRun) throw new InvalidOperationException();
            started = true;
            if (CopyDestination.CheckDrive(root).AvailableFreeSpace < Required)
                throw new CopyException("Недостатньо місця для всього вибору. Вибери інший диск.");
            long processed = 0;
            int consecutiveFailures = 0;
            for (int i = 0; i < Rows.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var row = Rows[i];
                if (row.State == BatchState.Blocked) continue;
                bool checkingExisting = row.State == BatchState.Existing;
                long length = row.Item.Bytes.Value;
                void Report(CopyStage stage, long bytes)
                {
                    double current = (stage == CopyStage.Verifying ? length * 0.5 : 0) + bytes * 0.5;
                    progress(i + 1, row, stage, bytes, processed + current);
                }
                try
                {
                    if (checkingExisting)
                    {
                        VerifiedCopy.VerifyExisting(reader, row.Item, root, row.Target, token, Report);
                        row.State = BatchState.Matched;
                        row.Result = "Уже є · SHA-256 збігається";
                        Matched++;
                    }
                    else
                    {
                        var copy = VerifiedCopy.Run(reader, row.Item, root, token, Report, row.Target);
                        row.State = BatchState.Copied;
                        row.DateWarning = copy.DateWarning != null;
                        row.Result = row.DateWarning ? "SHA-256 збігається · " + copy.DateWarning :
                            "Перевірено · " + MediaDates.Display(copy.GalleryUtc);
                        Copied++;
                    }
                    consecutiveFailures = 0;
                }
                catch (OperationCanceledException) { row.Result = "Зупинено"; throw; }
                catch (Exception ex)
                {
                    row.State = BatchState.Failed;
                    row.Result = ex is CopyException ? ex.Message : $"Помилка читання або запису · 0x{ex.HResult:X8}";
                    // Do not keep sending requests to a disconnected phone or a failing disk.
                    if (!(ex is CopyException) || ex.InnerException != null) throw;
                    if (!checkingExisting && ++consecutiveFailures >= 3)
                        throw new CopyException("Три помилки запису або звірки поспіль. Перевір телефон і диск.", ex);
                }
                processed += length;
            }
        }
    }
}
