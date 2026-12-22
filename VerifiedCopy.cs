using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace PhoneGallery
{
    internal enum CopyStage { Writing, Verifying }

    internal sealed class VerifiedCopy
    {
        public string FilePath { get; }
        public string SourceHash { get; }
        public string CopyHash { get; }
        public DateTime? GalleryUtc { get; }
        public string DateWarning { get; }

        VerifiedCopy(string path, string sourceHash, string copyHash, (DateTime? date, string warning) dates)
        {
            FilePath = path;
            SourceHash = sourceHash;
            CopyHash = copyHash;
            GalleryUtc = dates.date;
            DateWarning = dates.warning;
        }

        sealed class HashingSink : CryptoStream
        {
            readonly long expected;
            readonly CancellationToken token;
            readonly Action<long> progress;
            long total;

            public HashingSink(Stream target, SHA256 hash, long expected, CancellationToken token, Action<long> progress)
                : base(target, hash, CryptoStreamMode.Write, leaveOpen: true)
            {
                this.expected = expected;
                this.token = token;
                this.progress = progress;
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                token.ThrowIfCancellationRequested();
                if (count > expected - total)
                    throw new CopyException("Отримано більше байтів, ніж очікувалося. Повтори сканування.");
                base.Write(buffer, offset, count);
                total += count;
                progress(total);
            }

            public void Complete()
            {
                token.ThrowIfCancellationRequested();
                if (total != expected)
                    throw new CopyException("Розмір файла не збігається. Перевір підключення та повтори сканування.");
                FlushFinalBlock();
            }
        }

        static string Digest(Stream target, long expected, CancellationToken token, Action<long> progress, Action<Stream> feed)
        {
            using (var hash = SHA256.Create())
            using (var sink = new HashingSink(target, hash, expected, token, progress))
            {
                feed(sink);
                sink.Complete();
                return BitConverter.ToString(hash.Hash).Replace("-", "");
            }
        }

        static string ReadSource(IContentReader source, MediaItem item, Stream output,
            CancellationToken token, Action<CopyStage, long> progress)
        {
            return Digest(output, item.Bytes.Value, token, n => progress(CopyStage.Writing, n), sink => {
                if (source.ReadContent(item, sink, token) != item.Bytes.Value)
                    throw new CopyException("Файл передано не повністю. Перевір підключення та повтори сканування.");
            });
        }

        internal static string HashSource(IContentReader source, MediaItem item, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return ReadSource(source, item, Stream.Null, token, (_, __) => { });
        }

        internal static string HashExisting(Stream input, long expected, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Digest(Stream.Null, expected, token, _ => { }, sink => input.CopyTo(sink, 128 * 1024));
        }

        internal static void VerifyExisting(IContentReader source, MediaItem item, string root, string targetName,
            CancellationToken token, Action<CopyStage, long> progress)
        {
            token.ThrowIfCancellationRequested();
            CopyDestination.CheckDrive(root);
            string path = CopyDestination.FilePath(root, targetName);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new CopyException("За цим шляхом є посилання. Файл пропущено.");
            using (var input = File.OpenRead(path))
            {
                if (input.Length != item.Bytes) throw new CopyException("Ім’я зайняте, розмір відрізняється.");
                progress(CopyStage.Writing, 0);
                var original = ReadSource(source, item, Stream.Null, token, progress);
                progress(CopyStage.Verifying, 0);
                var saved = Digest(Stream.Null, item.Bytes.Value, token, n => progress(CopyStage.Verifying, n),
                    sink => input.CopyTo(sink, 128 * 1024));
                if (original != saved) throw new CopyException("Ім’я зайняте, SHA-256 відрізняється. Вибери іншу папку.");
            }
        }

        public static VerifiedCopy Run(IContentReader source, MediaItem item, string root,
            CancellationToken token, Action<CopyStage, long> progress, string targetName = null,
            Action<VerifiedCopy> onSaved = null)
        {
            token.ThrowIfCancellationRequested();
            string path = CopyDestination.Prepare(root, item, targetName ?? item.Name);
            long expected = item.Bytes.Value;
            string folder = Path.GetDirectoryName(path);
            string temp = Path.Combine(folder, ".phonegallery-" + Guid.NewGuid().ToString("N") + ".part");
            bool ownsTemp = false;
            FileStream guard = null;
            try
            {
                progress(CopyStage.Writing, 0);
                token.ThrowIfCancellationRequested();
                string original;
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                {
                    ownsTemp = true;
                    // Keep the name locked across writer close and independent readback.
                    guard = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    original = ReadSource(source, item, output, token, progress);
                    output.Flush(true);
                }

                progress(CopyStage.Verifying, 0);
                token.ThrowIfCancellationRequested();
                CopyDestination.CheckDirectory(folder);
                if ((File.GetAttributes(temp) & FileAttributes.ReparsePoint) != 0)
                    throw new CopyException("Тимчасовий файл замінено посиланням. Перевір папку призначення.");
                var dates = item.Dates.Stamp(temp, guard, item.Name);
                token.ThrowIfCancellationRequested();
                // Deny writes until the verified file has its final name.
                using (var input = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (input.Length != expected)
                        throw new CopyException("Розмір записаної копії не збігається з оригіналом.");
                    string saved = Digest(Stream.Null, expected, token, n => progress(CopyStage.Verifying, n),
                        sink => input.CopyTo(sink, 128 * 1024));
                    if (original != saved)
                        throw new CopyException("SHA-256 не збігається. Копія не пройшла перевірку.");
                    CopyDestination.CheckDirectory(folder);
                    CopyDestination.RequireUnused(path);
                    token.ThrowIfCancellationRequested();
                    guard.Dispose();
                    File.Move(temp, path);
                    ownsTemp = false;
                    var result = new VerifiedCopy(path, original, saved, dates);
                    onSaved?.Invoke(result);
                    return result;
                }
            }
            finally
            {
                if (ownsTemp)
                {
                    try
                    {
                        guard?.Dispose();
                        CopyDestination.CheckDirectory(folder);
                        File.Delete(temp);
                    }
                    catch (Exception ex) when (Catalog.Recoverable(ex))
                    {
                        throw new CopyException("Не вдалося прибрати тимчасовий файл. Перевір його окремо — " + temp, ex);
                    }
                }
            }
        }
    }
}
