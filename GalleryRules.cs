using System;
using System.Collections.Generic;

namespace PhoneGallery
{
    // Match only the direct parent. Folder identity still includes its entire path.
    internal static class GalleryRules
    {
        static readonly HashSet<string> Albums = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Camera", "DCIM", "Telegram", "Screenshots", "Instagram", "Viber", "WhatsApp", "Pictures", "Movies", "Download", "ChatGPT", "Background", "FacePic", "youcut", "Messenger"
        };

        static readonly HashSet<string> Service = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "cache", "caches", "app_cache", "image_cache", "imagecache", "video_cache", "videocache", "media_cache", "mediacache", "code_cache", "disk_cache", "diskcache", "thumbs", "thumbnails", "thumbnail", "thumbnailcache", "trash", "trash-store", "trash-storage", "trashed", "recycle", "recyclebin", "recycle bin", "$recycle.bin", "lost.dir", "tmp", "temp", "temporary", "кеш", "кошик", "корзина"
        };

        public static bool IncludeByDefault(string leaf) => Albums.Contains(leaf);

        public static bool SkipFolder(string parent, string leaf)
        {
            if (leaf.StartsWith(".", StringComparison.Ordinal) || Service.Contains(leaf)) return true;
            return parent.Equals("Android", StringComparison.OrdinalIgnoreCase) &&
                (leaf.Equals("data", StringComparison.OrdinalIgnoreCase) ||
                 leaf.Equals("obb", StringComparison.OrdinalIgnoreCase));
        }

        public static bool SkipFile(string name)
        {
            if (name.StartsWith(".", StringComparison.Ordinal)) return true;
            int dot = name.LastIndexOf('.');
            if (dot < 0) return false;
            switch (name.Substring(dot + 1).ToLowerInvariant())
            {
                case "part": case "tmp": case "temp": case "crdownload": case "download":
                case "cache": case "thumb": case "ico": case "svg": return true;
                default: return false;
            }
        }
    }
}
