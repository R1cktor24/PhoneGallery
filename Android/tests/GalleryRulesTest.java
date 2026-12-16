package ua.phonegallery.check;

public final class GalleryRulesTest {
    private static void check(boolean valid, String label) {
        if (!valid) throw new AssertionError(label);
    }

    public static void main(String[] args) {
        String[] defaults = {
            "DCIM/", "DCIM/Camera/", "DCIM/Restored/2020/Trip/day/", "dcim/other/",
            "Pictures/Background Eraser/", "Android/media/app/WhatsApp Images/",
            "Android/media/app/WhatsApp Video/", "Pictures/Telegram/", "Download/Telegram/"
        };
        for (String folder : defaults) {
            check(GalleryRules.includeByDefault(folder), "Default album " + folder);
            check(GalleryRules.exclusion(folder, "image.JPG") == null, "Eligible " + folder);
        }
        check(!GalleryRules.includeByDefault("DCIM-backup/Saved/"), "Exact root");
        check(!GalleryRules.includeByDefault("Pictures/DCIM/Restored/"), "Nested name");
        check(!GalleryRules.includeByDefault("Pictures/Other/"), "Optional album");
        check(GalleryRules.exclusion("DCIM/Cache/Camera/", "photo.jpg") == GalleryRules.Skip.SERVICE, "Cache");
        check(GalleryRules.exclusion("DCIM/2020/Trash/", "old.jpg") == GalleryRules.Skip.SERVICE, "Trash");
        check(GalleryRules.exclusion("Android/data/app/Camera/", "a.jpg") == GalleryRules.Skip.SERVICE, "App data");
        check(GalleryRules.exclusion("DCIM/.hidden/Camera/", "a.jpg") == GalleryRules.Skip.HIDDEN, "Hidden folder");
        check(GalleryRules.exclusion("DCIM/Camera/", ".trashed-1-old.jpg") == GalleryRules.Skip.HIDDEN, "Hidden file");
        check(GalleryRules.exclusion("DCIM/Camera/", "vid.mp4.part") == GalleryRules.Skip.EXTENSION, "Incomplete file");
        System.out.println("Android gallery rules passed.");
    }
}
