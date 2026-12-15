using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media.Imaging;

namespace PhoneGallery
{
    internal enum MediaKind { Other, Image, Video }

    internal static class Formats
    {
        private static readonly HashSet<string> Pictures = Set(
            "jpg jpeg jpe jfif png webp gif heif heic avif bmp dib tif tiff dng raw arw cr2 cr3 nef nrw raf rw2 orf pef srw jxl hif heifs heics avifs mpo ico svg wbmp");
        private static readonly HashSet<string> Movies = Set(
            "mp4 m4v mov mkv webm 3gp 3gpp 3g2 3gpp2 avi mpg mpeg m2v mts m2ts ts vob wmv asf flv f4v ogv divx mxf");
        private static HashSet<string> Set(string words) =>
            new HashSet<string>(words.Split(' '), StringComparer.OrdinalIgnoreCase);

        public static MediaKind Identify(string name, MediaKind hint)
        {
            if (hint != MediaKind.Other) return hint;
            int dot = name.LastIndexOf('.');
            if (dot < 0) return MediaKind.Other;
            string extension = name.Substring(dot + 1);
            return Pictures.Contains(extension) ? MediaKind.Image :
                Movies.Contains(extension) ? MediaKind.Video : MediaKind.Other;
        }
    }

    internal sealed class Entry
    {
        public string Id, Name;
        public bool Container;
        public MediaKind Hint;
        public long? Bytes;
    }

    // Implementations own device-specific identifiers. The catalog only needs these two operations.
    internal interface ISource : IDisposable
    {
        string Root { get; }
        IEnumerable<Entry> Children(string id, Action<string> warn, CancellationToken token);
        BitmapSource Preview(string id);
    }

    internal sealed class MediaItem
    {
        internal string Id;
        internal MediaKind Kind;
        public string Name { get; set; }
        public string Folder { get; set; }
        public long? Bytes { get; set; }
        public string Type => Kind == MediaKind.Image ? "Фото" : "Відео";
        public string Size => Bytes.HasValue ? Catalog.Format(Bytes.Value) : "Невідомо";
    }

    internal sealed class Catalog
    {
        public readonly List<MediaItem> Items = new List<MediaItem>();
        public readonly List<string> Warnings = new List<string>();
        public int Folders, Skipped, UnknownSizes, Examined;
        public long ImageBytes, VideoBytes;
        public int ImageCount, VideoCount;
        public bool Stopped;

        public static string Format(long bytes)
        {
            string[] units = { "Б", "КБ", "МБ", "ГБ", "ТБ" };
            double size = bytes;
            int i = 0;
            while (size >= 1000 && i < units.Length - 1) { size /= 1000; i++; }
            return size.ToString("0.##") + " " + units[i];
        }

        public void Warn(string message)
        {
            Skipped++;
            if (Warnings.Count < 50) Warnings.Add(message);
        }

        internal static bool Recoverable(Exception e) => e is IOException ||
            e is UnauthorizedAccessException || e is COMException ||
            e is System.Security.SecurityException || e is ArgumentException ||
            e is NotSupportedException;

        public void Scan(ISource source, CancellationToken token, Action<int,int> progress)
        {
            var pending = new Stack<(string id, string path)>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            pending.Push((source.Root, ""));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int consecutiveFailures = 0;
            try
            {
                while (pending.Count != 0)
                {
                    token.ThrowIfCancellationRequested();
                    var folder = pending.Pop();
                    if (!visited.Add(folder.id)) { Warn("Повторна папка · " + folder.path); continue; }
                    try
                    {
                        foreach (var e in source.Children(folder.id, Warn, token))
                        {
                            token.ThrowIfCancellationRequested();
                            Examined++;
                            if (e.Container)
                                pending.Push((e.Id, folder.path + e.Name + "/"));
                            else
                            {
                                var kind = Formats.Identify(e.Name, e.Hint);
                                if (kind != MediaKind.Other)
                                {
                                    Items.Add(new MediaItem { Id = e.Id, Name = e.Name, Kind = kind,
                                        Folder = folder.path.Length == 0 ? "/" : folder.path, Bytes = e.Bytes });
                                    if (!e.Bytes.HasValue) UnknownSizes++;
                                    if (kind == MediaKind.Image) { ImageCount++; ImageBytes += e.Bytes ?? 0; }
                                    else { VideoCount++; VideoBytes += e.Bytes ?? 0; }
                                }
                            }
                            if (clock.ElapsedMilliseconds >= 180)
                            {
                                progress(Examined, Items.Count);
                                clock.Restart();
                            }
                        }
                        Folders++;
                        consecutiveFailures = 0;
                    }
                    catch (Exception ex) when (Recoverable(ex))
                    {
                        Warn(folder.path + " · " + ex.Message);
                        if (++consecutiveFailures >= 8) { Stopped = true; break; }
                    }
                }
            }
            catch (OperationCanceledException) { Stopped = true; }
        }
    }

    internal sealed class FolderSource : ISource
    {
        public string Root { get; }
        public FolderSource(string root) { Root = root; }
        public IEnumerable<Entry> Children(string id, Action<string> warn, CancellationToken token)
        {
            foreach (var info in new DirectoryInfo(id).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                Entry entry;
                try
                {
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        warn("Пропущено посилання · " + info.Name);
                        continue;
                    }
                    entry = new Entry { Id = info.FullName, Name = info.Name,
                        Container = info is DirectoryInfo, Bytes = (info as FileInfo)?.Length };
                }
                catch (Exception ex) when (Catalog.Recoverable(ex)) { warn(ex.Message); continue; }
                yield return entry;
            }
        }

        internal static BitmapSource Decode(Stream stream)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.DecodePixelWidth = 480;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }

        public BitmapSource Preview(string id)
        {
            if (Formats.Identify(id, MediaKind.Other) != MediaKind.Image) return null;
            using (var stream = File.OpenRead(id)) return Decode(stream);
        }
        public void Dispose() { }
    }
}
