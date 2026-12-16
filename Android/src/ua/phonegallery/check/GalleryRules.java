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
        "Camera", "DCIM", "Telegram", "Screenshots", "Instagram", "Viber", "WhatsApp", "WhatsApp Images", "WhatsApp Video", "Pictures", "Movies", "Download", "ChatGPT", "Background", "Background Eraser", "FacePic", "youcut", "Messenger");
    private static final Set<String> SERVICE = names(
        "cache", "caches", "app_cache", "image_cache", "imagecache", "video_cache", "videocache", "media_cache", "mediacache", "code_cache", "disk_cache", "diskcache", "thumbs", "thumbnails", "thumbnail", "thumbnailcache", "trash", "trash-store", "trash-storage", "trashed", "recycle", "recyclebin", "recycle bin", "$recycle.bin", "lost.dir", "tmp", "temp", "temporary", "кеш", "кошик", "корзина");
    private static final Set<String> IGNORE = names("part","tmp","temp","crdownload","download","cache","thumb","ico","svg");

    static boolean inDcim(String path) {
        return path != null && path.regionMatches(true, 0, "DCIM/", 0, 5);
    }

    static boolean includeByDefault(String relativeFolderPath) {
        if (relativeFolderPath == null) return false;
        String[] parts = relativeFolderPath.split("/");
        return inDcim(relativeFolderPath) || (parts.length > 0 && ALBUMS.contains(parts[parts.length - 1]));
    }

    enum Skip { HIDDEN, SERVICE, EXTENSION }

    static Skip exclusion(String relativeFolderPath, String fileName) {
        if (fileName == null || fileName.isEmpty() || fileName.startsWith(".")) return Skip.HIDDEN;
        int dot = fileName.lastIndexOf('.');
        if (dot >= 0 && IGNORE.contains(fileName.substring(dot+1))) return Skip.EXTENSION;
        String last = "";
        for (String part : (relativeFolderPath == null ? "" : relativeFolderPath).split("/")) {
            if (part.startsWith(".")) return Skip.HIDDEN;
            if (SERVICE.contains(part)) return Skip.SERVICE;
            if ("Android".equalsIgnoreCase(last) &&
                ("data".equalsIgnoreCase(part) || "obb".equalsIgnoreCase(part))) return Skip.SERVICE;
            last = part;
        }
        return null;
    }
}
