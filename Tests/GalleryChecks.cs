using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Media.Imaging;
using PhoneGallery;

internal static class GalleryChecks
{
    const string Storage = "Внутрішнє спільне сховище/";

    // Insertion order matters. A .nomedia marker can arrive after files and subfolders.
    sealed class Tree : ISource
    {
        readonly Dictionary<string, List<Entry>> nodes = new Dictionary<string, List<Entry>>();
        public readonly HashSet<string> Opened = new HashSet<string>();
        public string Root => "";
        public Tree() { nodes.Add(Root, new List<Entry>()); }

        public void Add(string path, long? bytes = 10, bool hidden = false, MediaKind hint = MediaKind.Other)
        {
            string[] parts = (Storage + path).Split('/');
            string parent = Root;
            foreach (string part in parts.Take(parts.Length - 1))
            {
                string folder = parent + part + "/";
                if (!nodes.ContainsKey(folder))
                {
                    nodes[parent].Add(new Entry { Id = folder, Name = part, Container = true });
                    nodes.Add(folder, new List<Entry>());
                }
                parent = folder;
            }
            nodes[parent].Add(new Entry { Id = Storage + path, Name = parts.Last(), Hidden = hidden, Bytes = bytes, Hint = hint });
        }

        public IEnumerable<Entry> Children(string id, Action<string> warn, CancellationToken token)
        {
            Opened.Add(id);
            return nodes[id];
        }
        public BitmapSource Preview(string id) => throw new InvalidOperationException("Scanning requested a preview");
        public void Dispose() { }
    }

    static Catalog Scan(Tree tree)
    {
        var catalog = new Catalog();
        catalog.Scan(tree, CancellationToken.None, (examined, included) => { });
        return catalog;
    }

    internal static void Run(Action<bool, string> check)
    {
        var exports = new Tree();
        exports.Add("DCIM/Camera/a.jpg");
        exports.Add("Download/PhoneGallery.json");
        exports.Add("Download/PhoneGallery (3).json");
        exports.Add("Other/PhoneGallery.json");
        exports.Add("Download/PhoneGallery-other.json");
        exports.Add("Download/hide.json", hidden:true);
        var scanned = Scan(exports);
        check(scanned.Reports.Count==2 && scanned.Items.Single().RelativeFolder=="DCIM/Camera/",
            "Use the storage-relative path and only recognize inventory filenames in Download");
        var visible = new Tree();
        string[] paths = {
            "DCIM/Camera", "Pictures/Telegram", "Movies/Telegram", "Download/Telegram",
            "Pictures/Screenshots", "Pictures/Instagram", "Movies/Instagram",
            "Pictures/Viber", "Movies/Viber", "Pictures/WhatsApp", "Pictures", "Movies",
            "Download", "Pictures/ChatGPT", "Pictures/Background", "Pictures/FacePic",
            "Movies/youcut", "Pictures/Messenger", "Pictures/Background Eraser",
            "Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images", "Movies/WhatsApp Video"
        };
        foreach (string path in paths) visible.Add(path + "/same.JPG");
        visible.Add("Movies/Telegram/clip.mp4", 20);
        var gallery = Scan(visible);
        check(gallery.Albums.Count == paths.Length && paths.All(path =>
            gallery.Albums.Any(a => a.Path == Storage + path + "/" && a.DefaultIncluded && a.Included)),
            "Camera and all selected device albums preserve localized full paths");
        check(gallery.Items.Count == paths.Length + 1 &&
            gallery.Items.Count(i => i.Folder.EndsWith("/Telegram/") && i.Name == "same.JPG") == 3 &&
            gallery.Items.Count(i => i.Folder.EndsWith("/Instagram/")) == 2 &&
            gallery.Items.Count(i => i.Folder.EndsWith("/Viber/")) == 2,
            "Repeated leaf and file names stay distinct");
        var telegram = gallery.Albums.Single(a => a.Path == Storage + "Movies/Telegram/");
        check(telegram.Count == 2 && telegram.ImageCount == 1 && telegram.VideoCount == 1,
            "Album counts use the direct parent");
        telegram.Included = false;
        gallery.ApplySelection();
        check(gallery.ImageCount == paths.Length - 1 && gallery.VideoCount == 0 &&
            gallery.ImageBytes == (paths.Length - 1) * 10 && gallery.VideoBytes == 0 &&
            gallery.Items.Count(i => i.Folder.EndsWith("/Telegram/")) == 2 && telegram.DefaultIncluded,
            "Disabling one Telegram folder preserves the other two and its default");

        var excluded = new Tree();
        string[] blocked = { ".trash-store", ".trashed", "Android/data", "Android/obb",
            "Pictures/Cache", "DCIM/thumbnails", "Pictures/.thumbnails" };
        foreach (string path in blocked) excluded.Add(path + "/Telegram/junk.jpg");
        excluded.Add("Pictures/.trashed-123-deleted.jpg", hint: MediaKind.Image);
        excluded.Add("Pictures/.pending-456-recording.mp4", hint: MediaKind.Video);
        excluded.Add("Pictures/invisible.jpg", hidden: true, hint: MediaKind.Image);
        excluded.Add("Pictures/TrashDay.jpg");
        excluded.Add("Pictures/Screenshots/first.jpg");
        excluded.Add("Pictures/Screenshots/Telegram/second.mp4");
        excluded.Add("Pictures/Screenshots/.nomedia", 0, hidden: true);
        var clean = Scan(excluded);
        check(blocked.All(path => !excluded.Opened.Contains(Storage + path + "/")),
            "Skip system, trash, cache and thumbnail subtrees before enumeration");
        check(!excluded.Opened.Contains(Storage + "Pictures/Screenshots/Telegram/") &&
            !clean.Albums.Any(a => a.Path.Contains("/Screenshots/")),
            "Late hidden .nomedia blocks files and descendants");
        check(clean.Items.Count == 1 && clean.Items[0].Name == "TrashDay.jpg" &&
            clean.Albums.Count == 1 && clean.Albums[0].Count == 1 && clean.Skipped == 0,
            "WPD type hints cannot expose hidden files and exclusions are not scan errors");

        var archive = new Tree();
        archive.Add("DCIM/Camera/a.jpg");
        archive.Add("DCIM/Camera/Imported/item.jpg");
        archive.Add("DCIM/Restored/2020/Trip/day/file.mp4");
        archive.Add("DCIM/Restored/2020/Trip/day/Cache/ignore.jpg");
        archive.Add("DCIM/Restored/2020/Trip/.hidden/test.png");
        archive.Add("DCIM/Restored/2020/Trip/Trash/test.png");
        archive.Add("dcim/other/one.JPG");
        archive.Add("DCIM/pic.jpg");
        archive.Add("DCIM-backup/Saved/other.jpg");
        archive.Add("Pictures/DCIM/Restored/file.mov");
        var nested = Scan(archive);
        check(nested.Albums.Count == 7 && nested.Items.Count == 5 && nested.VideoCount == 1 &&
            nested.Albums.Where(a=>a.InDcim).Sum(a=>a.Count) == 5 &&
            nested.Albums.Where(a=>a.DirectCamera).Sum(a=>a.Count) == 1,
            "Count the entire DCIM tree once, separate direct Camera and reject similar prefixes");
        check(nested.Items.All(i=>!i.Name.StartsWith("ignore")) &&
            nested.Albums.Count(a=>a.Included)==5 && nested.ExcludedFolders==3,
            "Recursive camera selection still prunes hidden, cache and trash directories");
        var choices = new Tree();
        choices.Add("Pictures/keep.png", 30);
        choices.Add("Pictures/TelegramBackup/item.jpg");
        choices.Add("Pictures/Other/item.mp4");
        choices.Add("Android/media/app/Other/photo.jpg", 50);
        choices.Add("Android/media/app/Other/second.jpg", null);
        var optional = Scan(choices);
        check(optional.Albums.Count == 4 && optional.Items.Count == 1 && optional.Items[0].Name == "keep.png",
            "Allowed parents do not include arbitrary children or partial album name matches");
        var alias = optional.Albums.Single(a => a.Path.EndsWith("/app/Other/"));
        check(!alias.DefaultIncluded && !alias.Included && alias.Count == 2,
            "Android/media remains available for explicit opt-in");
        alias.Included = true;
        optional.ApplySelection();
        optional.ApplySelection();
        check(optional.Items.Count == 3 && optional.ImageCount == 3 && optional.ImageBytes == 80 &&
            optional.UnknownSizes == 1 && optional.VideoCount == 0,
            "Applying the same selection twice preserves file, size and unknown-size totals");
        alias.Included = false;
        optional.ApplySelection();
        check(optional.Items.Count == 1 && optional.ImageBytes == 30 && optional.UnknownSizes == 0 &&
            optional.Albums.Count == 4 && alias.Count == 2,
            "Removing an optional album restores totals and retains its inventory");
    }
}
