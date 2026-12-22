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
        public string Id, Name, PersistentId;
        public bool Container, Hidden;
        public MediaKind Hint;
        public long? Bytes;
        public MediaDates Dates;
    }

    internal interface ISource : IDisposable
    {
        string Root { get; }
        IEnumerable<Entry> Children(string id, Action<string> warn, CancellationToken token);
        BitmapSource Preview(string id);
    }

    internal interface IContentReader
    {
        long ReadContent(MediaItem item, Stream sink, CancellationToken token);
    }

    internal sealed class MediaItem
    {
        internal string Id;
        internal string StorageId;
        internal MediaKind Kind;
        public string Name { get; set; }
        public string Folder { get; set; }
        public string RelativeFolder { get; set; }
        public long? Bytes { get; set; }
        internal MediaDates Dates;
        public DateTime? GalleryUtc => Dates.GalleryUtc;
        public string DateLabel => MediaDates.Display(GalleryUtc);
        public bool Marked { get; set; }
        public string Type => Kind == MediaKind.Image ? "Фото" : "Відео";
        public string Size => Bytes.HasValue ? Catalog.Format(Bytes.Value) : "Невідомо";
    }

    internal sealed class Album
    {
        public string Path { get; }
        public string Leaf { get; }
        public string RelativePath { get; }
        public bool InDcim => GalleryRules.InDcim(RelativePath);
        public bool DirectCamera => RelativePath.Equals("DCIM/Camera/", StringComparison.OrdinalIgnoreCase);
        public bool DefaultIncluded { get; }
        public bool Included { get; set; }
        public readonly List<MediaItem> Files = new List<MediaItem>();
        public int Count => Files.Count;
        public int ImageCount { get; private set; }
        public int VideoCount => Count - ImageCount;

        public Album(string path, string relative, string leaf, bool include)
        {
            Path = path;
            RelativePath = relative;
            Leaf = leaf;
            Included = DefaultIncluded = include;
        }

        public void Add(MediaItem item)
        {
            Files.Add(item);
            if (item.Kind == MediaKind.Image) ImageCount++;
        }
    }

    internal sealed class ExportFile
    {
        public string Id, Path;
        public long? Bytes;
        public override string ToString() => Path;
        public static bool Recognized(string path, string name) =>
            (path.Equals("Download/", StringComparison.OrdinalIgnoreCase) ||
             path.Equals("Downloads/", StringComparison.OrdinalIgnoreCase)) &&
            System.Text.RegularExpressions.Regex.IsMatch(name, @"^PhoneGallery(?: \([0-9]+\))?\.json\z",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    internal sealed class Catalog
    {
        public List<MediaItem> Items { get; private set; } = new List<MediaItem>();
        public readonly List<Album> Albums = new List<Album>();
        public readonly List<ExportFile> Reports = new List<ExportFile>();
        public int ExcludedFolders, ExcludedFiles;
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

        public void ApplySelection()
        {
            Items = Albums.Where(a => a.Included).SelectMany(a => a.Files).ToList();
            ImageCount = VideoCount = UnknownSizes = 0;
            ImageBytes = VideoBytes = 0;
            foreach (var item in Items)
            {
                if (!item.Bytes.HasValue) UnknownSizes++;
                if (item.Kind == MediaKind.Image) { ImageCount++; ImageBytes += item.Bytes ?? 0; }
                else { VideoCount++; VideoBytes += item.Bytes ?? 0; }
            }
        }

        public void Scan(ISource source, CancellationToken token, Action<int,int> progress)
        {
            // MediaStore paths omit the WPD storage name.
            bool local = source is FolderSource;
            var pending = new Stack<(string id, string path, string relative, string leaf, string storage)>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var storages = new HashSet<string>(StringComparer.Ordinal);
            string start = local ? new DirectoryInfo(source.Root).Name : "";
            string rootPath = start.Equals("DCIM", StringComparison.OrdinalIgnoreCase) ? start + "/" : "";
            pending.Push((source.Root, "", rootPath, start, local ? "folder" : null));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int consecutiveFailures = 0, selected = 0;
            try
            {
                while (pending.Count != 0)
                {
                    token.ThrowIfCancellationRequested();
                    var folder = pending.Pop();
                    string label = folder.path.Length == 0 ? "/" : folder.path;
                    if (!visited.Add(folder.id)) { Warn("Повторна папка · " + label); continue; }
                    bool root = folder.id == source.Root;
                    if (local && root && GalleryRules.SkipFolder("", start)) { ExcludedFolders++; continue; }
                    bool include = (local && root) || GalleryRules.IncludeByDefault(folder.relative, folder.leaf);
                    var album = new Album(label, folder.relative, folder.leaf, include);
                    var children = new List<Entry>();
                    var exports = new List<ExportFile>();
                    bool ignore = false;
                    try
                    {
                        // A .nomedia entry can arrive last and hide the entire subtree.
                        foreach (var e in source.Children(folder.id, msg => Warn(label + " · " + msg), token))
                        {
                            token.ThrowIfCancellationRequested();
                            Examined++;
                            if (e.Name.Equals(".nomedia", StringComparison.OrdinalIgnoreCase))
                            {
                                ignore = true;
                                break;
                            }
                            if (e.Container)
                            {
                                bool volume = !local && root;
                                if (!volume && (e.Hidden || GalleryRules.SkipFolder(folder.leaf, e.Name)))
                                    ExcludedFolders++;
                                else children.Add(e);
                            }
                            else if (e.Hidden || GalleryRules.SkipFile(e.Name)) ExcludedFiles++;
                            else
                            {
                                if (ExportFile.Recognized(folder.relative, e.Name))
                                {
                                    exports.Add(new ExportFile { Id = e.Id, Path = label + e.Name, Bytes = e.Bytes });
                                    continue;
                                }
                                var kind = Formats.Identify(e.Name, e.Hint);
                                if (kind != MediaKind.Other)
                                    album.Add(new MediaItem { Id = e.Id, Name = e.Name, Kind = kind,
                                        Folder = label, RelativeFolder = folder.relative, StorageId = folder.storage,
                                        Bytes = e.Bytes, Dates = e.Dates });
                            }
                            if (clock.ElapsedMilliseconds >= 180)
                            {
                                progress(Examined, selected + (include ? album.Count : 0));
                                clock.Restart();
                            }
                        }
                        Folders++;
                        consecutiveFailures = 0;
                        if (ignore) { ExcludedFolders++; continue; }
                        Reports.AddRange(exports);
                        if (album.Count > 0) Albums.Add(album);
                        if (include) selected += album.Count;
                        foreach (var child in children)
                        {
                            string relative = !local && root ? "" : folder.relative + child.Name + "/";
                            string storage = folder.storage;
                            if (!local && root)
                            {
                                storage = string.IsNullOrWhiteSpace(child.PersistentId)
                                    ? "name:" + child.Name : "wpd:" + child.PersistentId;
                                if (!storages.Add(storage) && source is PhoneSource)
                                    Warn("Не вдалося розрізнити два сховища телефона.");
                            }
                            pending.Push((child.Id, folder.path + child.Name + "/", relative, child.Name, storage));
                        }
                    }
                    catch (Exception ex) when (Recoverable(ex))
                    {
                        Warn(label + " · " + ex.Message);
                        if (++consecutiveFailures >= 8) { Stopped = true; break; }
                    }
                }
            }
            catch (OperationCanceledException) { Stopped = true; }
            finally { ApplySelection(); }
        }
    }

    internal sealed class FolderSource : ISource, IContentReader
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
                        Hidden = (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0,
                        Container = info is DirectoryInfo, Bytes = (info as FileInfo)?.Length,
                        Dates = new MediaDates(info.CreationTimeUtc, info.LastWriteTimeUtc) };
                }
                catch (Exception ex) when (Catalog.Recoverable(ex)) { warn(ex.Message); continue; }
                yield return entry;
            }
        }

        public long ReadContent(MediaItem item, Stream sink, CancellationToken token)
        {
            using (var input = File.OpenRead(item.Id))
            {
                if (input.Length != item.Bytes) throw new IOException("File size changed.");
                byte[] buffer = new byte[128 * 1024];
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    sink.Write(buffer, 0, n);
                }
                return input.Position;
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
