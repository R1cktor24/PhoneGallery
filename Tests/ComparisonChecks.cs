using System;
using System.IO;
using System.Linq;
using System.Text;
using PhoneGallery;

internal static class ComparisonChecks
{
    const string Image = "{\"folder\":\"DCIM/Camera/\",\"name\":\"a.jpg\",\"kind\":\"image\",\"bytes\":20}";

    static MediaItem Pc(string folder, string name, MediaKind kind, long? bytes) =>
        new MediaItem { Folder = "Storage/" + folder, RelativeFolder = folder, Name = name, Kind = kind, Bytes = bytes };

    public static void Run(Action<bool, string> check)
    {
        string file = Path.Combine(Path.GetTempPath(), "PhoneGallery-" + Guid.NewGuid().ToString("N") + ".json");
        var catalog = new Catalog();
        Comparison Read(string text)
        {
            File.WriteAllText(file, text, new UTF8Encoding(false));
            return Comparison.Read(file, catalog);
        }
        bool Reject(string text)
        {
            try { Read(text); return false; }
            catch (InvalidDataException) { return true; }
        }

        try
        {
            var empty = Read("{\"version\":1,\"items\":[]}");
            check(!empty.FullAccess && empty.Matched == 0 && empty.Differences.Count == 0,
                "Absent access declaration cannot certify a complete scan");

            catalog.Items.Add(Pc("DCIM/Camera/", "a.jpg", MediaKind.Image, 20));
            catalog.Items.Add(Pc("Movies/", "ніч.mp4", MediaKind.Video, 6000000000));
            var result = Read("{\"version\":1,\"complete\":true,\"note\":\"optional\",\"items\":[" +
                "{\"folder\":\"Movies/\",\"name\":\"ніч.mp4\",\"kind\":\"video\",\"bytes\":6000000000}," + Image + "]}");
            check(result.Matched == 2 && result.FullAccess && result.ImageCount == 1 && result.VideoCount == 1 &&
                result.Differences.Count == 0, "Relative media paths, reordered UTF-8 entries and 64-bit sizes");

            catalog.Items.Clear();
            catalog.Items.Add(Pc("DCIM/Camera/", "a.jpg", MediaKind.Image, 20));
            catalog.Items.Add(Pc("DCIM/Camera/", "a.jpg", MediaKind.Image, 21));
            catalog.Items.Add(Pc("DCIM/Camera/", "a.jpg", MediaKind.Video, 20));
            catalog.Items.Add(Pc("DCIM/Camera/", "A.jpg", MediaKind.Image, 20));
            catalog.Items.Add(Pc("Pictures/", "a.jpg", MediaKind.Image, null));
            result = Read("{\"version\":1,\"complete\":false,\"items\":[" +
                Image.Replace(":20", ":10") + "," + Image + "," + Image + "," +
                Image.Replace("DCIM/Camera", "Movies") + "," +
                Image.Replace("DCIM/Camera", "Pictures") + "]}");
            check(!result.FullAccess && result.Matched == 1 && result.Changed == 2 &&
                result.UnknownSize == 1 && result.Missing == 1 && result.Extra == 1 &&
                result.Differences.Count == 5 && result.Differences.Any(d => d.Path == "Movies/a.jpg"),
                "Equal counts can hide differences in path, case, type, size and multiplicity");

            catalog.Items.Clear();
            catalog.Items.Add(Pc("", "a.jpg", MediaKind.Image, 20));
            result = Read("{\"version\":1,\"complete\":true,\"items\":[" +
                Image.Replace("DCIM/Camera/", "").Replace(":20", ":null") + "]}");
            check(result.Matched == 0 && result.UnknownSize == 1 && result.Differences[0].Path == "a.jpg",
                "Unknown Android size is never a verified match");
            check(Reject("not a manifest") && Reject("{\"version\":2,\"items\":[]}") &&
                Reject("{\"version\":1,\"items\":[") && Reject("{\"version\":1,\"items\":[null]}") &&
                Reject("{\"version\":1,\"items\":[" + Image.Replace(":20", ":-20") + "]}"),
                "Reject malformed, unsupported and truncated inventories");

            catalog.Items.Clear();
            const int count = 100001;
            using (var writer = new StreamWriter(file, false, new UTF8Encoding(false)))
            {
                writer.Write("{\"version\":1,\"complete\":true,\"items\":[");
                for (int i = 0; i < count; i++)
                {
                    if (i != 0) writer.Write(',');
                    writer.Write(Image);
                    catalog.Items.Add(Pc("DCIM/Camera/", "a.jpg", MediaKind.Image, 20));
                }
                writer.Write("]}");
            }
            result = Comparison.Read(file, catalog);
            check(result.Matched == count && result.Differences.Count == 0,
                "100001 equal records retain multiplicity and exceed default serializer quotas");
        }
        finally { File.Delete(file); }
    }
}
