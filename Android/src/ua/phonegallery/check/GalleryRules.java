package ua.phonegallery.check;

import java.util.Arrays;
import java.util.Set;
import java.util.TreeSet;

final class GalleryRules {
    private static Set<String> names(String... input) {
        Set<String> values = new TreeSet<>(String.CASE_INSENSITIVE_ORDER);
        values.addAll(Arrays.asList(input));
        return values;
    }
    private static final Set<String> ALBUMS = names(
        "Camera", "DCIM", "Telegram", "Screenshots", "Instagram", "Viber", "WhatsApp", "Pictures", "Movies", "Download", "ChatGPT", "Background", "FacePic", "youcut", "Messenger");
    private static final Set<String> SERVICE = names(
        "cache", "caches", "app_cache", "image_cache", "imagecache", "video_cache", "videocache", "media_cache", "mediacache", "code_cache", "disk_cache", "diskcache", "thumbs", "thumbnails", "thumbnail", "thumbnailcache", "trash", "trash-store", "trash-storage", "trashed", "recycle", "recyclebin", "recycle bin", "$recycle.bin", "lost.dir", "tmp", "temp", "temporary", "кеш", "кошик", "корзина");
    private static final Set<String> IGNORE = names("part","tmp","temp","crdownload","download","cache","thumb","ico","svg");

    static boolean includeByDefault(String relativeFolderPath) {
        if (relativeFolderPath == null) return false;
        String[] parts = relativeFolderPath.split("/");
        return parts.length > 0 && ALBUMS.contains(parts[parts.length - 1]);
    }

    static boolean skip(String relativeFolderPath, String fileName) {
        if (fileName == null || fileName.isEmpty() || fileName.startsWith(".")) return true;
        int dot = fileName.lastIndexOf('.');
        if (dot >= 0 && IGNORE.contains(fileName.substring(dot+1))) return true;
        String last = "";
        for (String part : (relativeFolderPath == null ? "" : relativeFolderPath).split("/")) {
            if (part.startsWith(".") || SERVICE.contains(part)) return true;
            if ("Android".equalsIgnoreCase(last) &&
                ("data".equalsIgnoreCase(part) || "obb".equalsIgnoreCase(part))) return true;
            last = part;
        }
        return false;
    }
}
