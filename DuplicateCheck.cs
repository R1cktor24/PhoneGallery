using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace PhoneGallery
{
    internal interface IContentReader
    {
        long ReadContent(MediaItem item, Stream sink, CancellationToken token);
    }

    // Only compare physical files within the same folder and media kind.
    // The catalog remains intact even when two streams have identical bytes.
    internal sealed class DuplicateCheck
    {
        private readonly List<MediaItem[]> candidates;
        public int Count { get; }
        public long Bytes { get; }
        public int Uncheckable { get; }
        public int Failed { get; private set; }
        public int Read { get; private set; }
        public int Copies { get; private set; }
        public List<MediaItem[]> Groups { get; } = new List<MediaItem[]>();

        public DuplicateCheck(IEnumerable<MediaItem> selected)
        {
            var files = selected.ToList();
            Uncheckable = files.Count(f => !(f.Bytes > 0));
            candidates = files.Where(f => f.Bytes > 0)
                .GroupBy(f => new { f.Folder, f.Kind, f.Bytes })
                .Where(g => g.Count() > 1).Select(g => g.ToArray()).ToList();
            Count = candidates.Sum(g => g.Length);
            Bytes = candidates.Sum(g => g.Sum(f => f.Bytes.Value));
        }

        static string Digest(IContentReader source, MediaItem item, CancellationToken token)
        {
            using (var hash = SHA256.Create())
            using (var sink = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
            {
                if (source.ReadContent(item, sink, token) != item.Bytes.Value)
                    throw new IOException("Media changed during scan.");
                sink.FlushFinalBlock();
                return Convert.ToBase64String(hash.Hash);
            }
        }

        public void Run(IContentReader source, CancellationToken token, Action<int> progress)
        {
            Groups.Clear();
            Copies = Read = Failed = 0;
            foreach (var group in candidates)
            {
                var byHash = new Dictionary<string,List<MediaItem>>();
                foreach (var item in group)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var digest = Digest(source, item, token);
                        if (!byHash.TryGetValue(digest, out var matches))
                            byHash[digest] = matches = new List<MediaItem>();
                        matches.Add(item);
                        Read++;
                    }
                    catch (Exception ex) when (Catalog.Recoverable(ex) || ex is InvalidDataException || ex is CryptographicException)
                    {
                        Failed++;
                    }
                    progress(Read + Failed);
                }
                foreach (var matches in byHash.Values)
                {
                    if (matches.Count < 2) continue;
                    Groups.Add(matches.ToArray());
                    Copies += matches.Count - 1;
                }
            }
        }
    }
}
