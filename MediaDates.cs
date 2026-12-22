using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace PhoneGallery
{
    internal readonly struct MediaDates
    {
        public readonly DateTime? CreatedUtc, ModifiedUtc, AuthoredUtc;
        public DateTime? GalleryUtc => AuthoredUtc ?? CreatedUtc ?? ModifiedUtc;

        public MediaDates(DateTime? created, DateTime? modified, DateTime? authored = null)
        {
            CreatedUtc = created;
            ModifiedUtc = modified;
            AuthoredUtc = authored;
        }

        internal static DateTime? Valid(DateTime utc) =>
            utc.Year < 1602 || utc == new DateTime(1970, 1, 1) ? (DateTime?)null : utc;

        internal static string Display(DateTime? time) =>
            time?.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) ?? "Невідомо";

        static string Tag(BitmapMetadata metadata, int id)
        {
            try { return (metadata.GetQuery("/app1/ifd/exif/{ushort=" + id + "}") as string)?.TrimEnd('\0', ' '); }
            catch (Exception e) when (e is NotSupportedException || e is ArgumentException || e is COMException) { return null; }
        }

        static DateTime? PhotoDate(Stream stream)
        {
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            if (!(decoder.Frames[0].Metadata is BitmapMetadata meta)) return null;
            string original = Tag(meta, 36867);
            if (DateTime.TryParseExact(original, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTime taken))
            {
                string fraction = Tag(meta, 37521);
                if (!string.IsNullOrEmpty(fraction) && fraction.Length <= 7 &&
                    int.TryParse(fraction.PadRight(7, '0'), NumberStyles.None, CultureInfo.InvariantCulture, out int ticks))
                    taken = taken.AddTicks(ticks);
                string offset = Tag(meta, 36881);
                if (offset != null && DateTimeOffset.TryParseExact(original + offset, "yyyy:MM:dd HH:mm:sszzz",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset absolute))
                    return Valid(absolute.UtcDateTime.AddTicks(taken.Ticks % TimeSpan.TicksPerSecond));
                return Valid(taken.ToUniversalTime());
            }
            return DateTime.TryParse(meta.DateTaken, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal,
                out var local) ? Valid(local.ToUniversalTime()) : null;
        }

        static uint Read32(BinaryReader reader) => unchecked((uint)IPAddress.NetworkToHostOrder(reader.ReadInt32()));

        // Seek past video data. Only the moov/mvhd header contains the movie creation time.
        static DateTime? MovieDate(Stream stream)
        {
            using (var reader = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true))
            {
                long end = stream.Length;
                bool inMovie = false;
                for (int i = 0; i < 2048 && end - stream.Position >= 8; i++)
                {
                    long start = stream.Position;
                    long size = Read32(reader);
                    uint type = Read32(reader);
                    if (size == 1) size = IPAddress.NetworkToHostOrder(reader.ReadInt64());
                    else if (size == 0) size = end - start;
                    if (size < stream.Position - start || size > end - start) return null;
                    if (!inMovie && type == 0x6D6F6F76) // moov
                    {
                        end = start + size;
                        inMovie = true;
                        continue;
                    }
                    if (inMovie && type == 0x6D766864) // mvhd
                    {
                        long remaining = start + size - stream.Position;
                        if (remaining < 8) return null;
                        uint version = Read32(reader) >> 24;
                        if (version > 1 || (version == 1 && remaining < 12)) return null;
                        long seconds = version == 0 ? Read32(reader) : IPAddress.NetworkToHostOrder(reader.ReadInt64());
                        if (seconds <= 0) return null;
                        return Valid(new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds));
                    }
                    stream.Position = start + size;
                }
            }
            return null;
        }

        static DateTime? Embedded(Stream stream, string name)
        {
            try
            {
                stream.Position = 0;
                switch (Path.GetExtension(name).ToLowerInvariant())
                {
                    case ".jpeg": case ".jpg": case ".jpe": case ".tif": case ".tiff":
                    case ".heic": case ".heif": case ".avif":
                        return PhotoDate(stream);
                    case ".mp4": case ".m4v": case ".mov": case ".3gp": case ".3gpp": case ".3g2":
                        return MovieDate(stream);
                    default: return null;
                }
            }
            catch (Exception ex) when (Catalog.Recoverable(ex) || ex is FormatException ||
                ex is InvalidOperationException || ex is OverflowException || ex is InvalidDataException)
            {
                return null;
            }
        }

        internal (DateTime? date, string warning) Stamp(string temp, Stream stream, string name)
        {
            DateTime? gallery = Embedded(stream, name) ?? GalleryUtc;
            if (!gallery.HasValue) return (null, "Джерело не надало дати.");
            DateTime modified = ModifiedUtc ?? gallery.Value;
            try
            {
                File.SetCreationTimeUtc(temp, gallery.Value);
                File.SetLastWriteTimeUtc(temp, modified);
                if (Math.Abs((File.GetCreationTimeUtc(temp) - gallery.Value).TotalSeconds) < 2 &&
                    Math.Abs((File.GetLastWriteTimeUtc(temp) - modified).TotalSeconds) < 2)
                    return (gallery, null);
            }
            catch (Exception ex) when (Catalog.Recoverable(ex)) { }
            return (gallery, "Не вдалося підтвердити дати на диску.");
        }
    }
}
