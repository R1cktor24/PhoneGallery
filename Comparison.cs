using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace PhoneGallery
{
    internal sealed class Difference
    {
        public string Status { get; set; }
        public string Path { get; set; }
        public string Phone { get; set; }
        public string Computer { get; set; }
    }

    // This compares two inventories, never the contents of media files.
    internal sealed class Comparison
    {
        public int ImageCount { get; private set; }
        public int VideoCount { get; private set; }
        public int Matched { get; private set; }
        public int Missing { get; private set; }
        public int Extra { get; private set; }
        public int Changed { get; private set; }
        public int UnknownSize { get; private set; }
        public bool FullAccess { get; private set; }
        public List<Difference> Differences { get; } = new List<Difference>();

        [DataContract]
        sealed class Manifest
        {
            [DataMember(Name = "version", IsRequired = true)] public int Version { get; set; }
            [DataMember(Name = "complete")] public bool Complete { get; set; }
            [DataMember(Name = "items", IsRequired = true)] public Record[] Items { get; set; }
        }

        [DataContract]
        sealed class Record
        {
            [DataMember(Name = "folder", IsRequired = true)] public string Folder { get; set; }
            [DataMember(Name = "name", IsRequired = true)] public string Name { get; set; }
            [DataMember(Name = "kind", IsRequired = true)] public string Kind { get; set; }
            [DataMember(Name = "bytes", IsRequired = true)] public long? Bytes { get; set; }
        }

        static Manifest Load(Stream input)
        {
            const int limit = 500000;
            if (input.Length > 128L * 1024 * 1024)
                throw new InvalidDataException("Перелік перевищує 128 МіБ. Експортуй менше папок за один раз.");
            if (input.ReadByte() != 0xef || input.ReadByte() != 0xbb || input.ReadByte() != 0xbf)
                input.Position = 0;
            var quotas = new XmlDictionaryReaderQuotas
            {
                MaxArrayLength = limit, MaxDepth = 16, MaxStringContentLength = 16384
            };
            var serializer = new DataContractJsonSerializer(typeof(Manifest),
                new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = 6 * limit + 100 });
            try
            {
                using (var reader = JsonReaderWriterFactory.CreateJsonReader(input, Encoding.UTF8, quotas, null))
                {
                    var data = (Manifest)serializer.ReadObject(reader);
                    if (data == null || data.Version != 1 || data.Items == null)
                        throw new InvalidDataException("Потрібен перелік Phone Gallery у форматі JSON версії 1.");
                    if (data.Items.Length > limit)
                        throw new InvalidDataException("Забагато записів. Обери до 500 000 файлів за один раз.");
                    return data;
                }
            }
            catch (Exception ex) when (ex is SerializationException || ex is XmlException ||
                ex is FormatException || ex is OverflowException || ex is ArgumentException)
            {
                throw new InvalidDataException("Не вдалося прочитати перелік. Повтори експорт JSON на телефоні.", ex);
            }
        }

        readonly struct Media
        {
            public readonly string Path;
            public readonly MediaKind Kind;
            public readonly long? Bytes;

            public Media(string folder, string name, MediaKind kind, long? bytes)
            {
                Path = string.IsNullOrEmpty(folder) || folder == "/" ? name :
                    folder.EndsWith("/", StringComparison.Ordinal) ? folder + name : folder + "/" + name;
                Kind = kind;
                Bytes = bytes;
            }

            public string Description => (Kind == MediaKind.Image ? "Фото" : "Відео") + " · " +
                (Bytes.HasValue ? Bytes.Value.ToString("N0") + " Б" : "розмір невідомий");

            public static int ByPath(Media a, Media b) => string.CompareOrdinal(a.Path, b.Path);
            public static int ByKind(Media a, Media b)
            {
                int path = ByPath(a, b);
                return path != 0 ? path : ((int)a.Kind).CompareTo((int)b.Kind);
            }
            public static int BySize(Media a, Media b)
            {
                int kind = ByKind(a, b);
                return kind != 0 ? kind : Nullable.Compare(a.Bytes, b.Bytes);
            }
        }

        public static Comparison Read(string file, Catalog catalog)
        {
            using (var stream = File.OpenRead(file)) return Read(stream, catalog);
        }

        public static Comparison Read(Stream stream, Catalog catalog)
        {
            var data = Load(stream);
            var result = new Comparison { FullAccess = data.Complete };
            var phone = new List<Media>(data.Items.Length);
            foreach (var row in data.Items)
            {
                if (row == null || row.Folder == null || string.IsNullOrEmpty(row.Name) ||
                    row.Name.Contains("/") || row.Bytes < 0 ||
                    (row.Kind != "image" && row.Kind != "video"))
                    throw new InvalidDataException($"Некоректний запис №{phone.Count + 1} у переліку телефона.");
                var kind = row.Kind == "image" ? MediaKind.Image : MediaKind.Video;
                if (kind == MediaKind.Image) result.ImageCount++;
                else result.VideoCount++;
                phone.Add(new Media(row.Folder, row.Name, kind, row.Bytes));
            }
            var computer = new List<Media>(catalog.Items.Count);
            foreach (var item in catalog.Items)
                computer.Add(new Media(item.RelativeFolder, item.Name, item.Kind, item.Bytes));

            // Match exact records first so a different size cannot consume an exact pair.
            // Each successive key is a prefix of the previous one, preserving sort order.
            phone.Sort(Media.BySize);
            computer.Sort(Media.BySize);
            result.Pair(phone, computer, Media.BySize);
            result.Pair(phone, computer, Media.ByKind);
            result.Pair(phone, computer, Media.ByPath);

            result.Missing = phone.Count;
            result.Extra = computer.Count;
            foreach (var item in phone)
                result.Differences.Add(new Difference { Status = "Лише на телефоні", Path = item.Path,
                    Phone = item.Description, Computer = "—" });
            foreach (var item in computer)
                result.Differences.Add(new Difference { Status = "Лише у скануванні ПК", Path = item.Path,
                    Phone = "—", Computer = item.Description });
            return result;
        }

        // A merge pass consumes each entry at most once and keeps unpaired entries in place.
        void Pair(List<Media> phone, List<Media> computer, System.Comparison<Media> order)
        {
            int i = 0, j = 0, keepPhone = 0, keepComputer = 0;
            while (i < phone.Count && j < computer.Count)
            {
                var a = phone[i];
                var b = computer[j];
                int cmp = order(a, b);
                if (cmp < 0) { phone[keepPhone++] = a; i++; continue; }
                if (cmp > 0) { computer[keepComputer++] = b; j++; continue; }
                i++;
                j++;
                string status;
                if (a.Kind != b.Kind) { Changed++; status = "Різний тип"; }
                else if (!a.Bytes.HasValue || !b.Bytes.HasValue) { UnknownSize++; status = "Невідомий розмір"; }
                else if (a.Bytes != b.Bytes) { Changed++; status = "Різний розмір"; }
                else { Matched++; continue; }
                Differences.Add(new Difference { Status = status, Path = a.Path,
                    Phone = a.Description, Computer = b.Description });
            }
            phone.RemoveRange(keepPhone, i - keepPhone);
            computer.RemoveRange(keepComputer, j - keepComputer);
        }
    }
}
