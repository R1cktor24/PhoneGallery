package ua.phonegallery.check;

import android.Manifest;
import android.content.ContentResolver;
import android.content.Context;
import android.content.pm.PackageManager;
import android.database.Cursor;
import android.net.Uri;
import android.os.Build;
import android.os.CancellationSignal;
import android.os.OperationCanceledException;
import android.provider.MediaStore;
import android.provider.MediaStore.MediaColumns;
import android.util.JsonWriter;

import java.io.BufferedWriter;
import java.io.IOException;
import java.io.OutputStream;
import java.io.OutputStreamWriter;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

/** One read-only snapshot of the MediaStore rows visible to the app. */
final class Inventory {
    private static final int PHOTOS = 1, VIDEOS = 2, SELECTED = 4;
    static final int FULL = PHOTOS | VIDEOS;

    static String[] permissions() {
        if (Build.VERSION.SDK_INT < 33) return new String[]{Manifest.permission.READ_EXTERNAL_STORAGE};
        if (Build.VERSION.SDK_INT == 33) return new String[]{Manifest.permission.READ_MEDIA_IMAGES,
                Manifest.permission.READ_MEDIA_VIDEO};
        return new String[]{Manifest.permission.READ_MEDIA_IMAGES, Manifest.permission.READ_MEDIA_VIDEO,
                Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED};
    }

    private static boolean granted(Context app, String permission) {
        return app.checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED;
    }

    static int access(Context app) {
        if (Build.VERSION.SDK_INT < 33)
            return granted(app, Manifest.permission.READ_EXTERNAL_STORAGE) ? FULL : 0;
        int result = granted(app, Manifest.permission.READ_MEDIA_IMAGES) ? PHOTOS : 0;
        if (granted(app, Manifest.permission.READ_MEDIA_VIDEO)) result |= VIDEOS;
        if (result != FULL && Build.VERSION.SDK_INT >= 34 &&
                granted(app, Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED)) result |= SELECTED;
        return result;
    }

    private static final class Item {
        final String name;
        final boolean video;
        final long size;

        Item(String name, boolean video, long size) {
            this.name = name;
            this.video = video;
            this.size = size;
        }
    }

    static final class Album {
        final String key, path, label, title;
        final List<Item> items = new ArrayList<>();
        int photos, videos;
        boolean chosen;

        Album(String volume, String path) {
            this.path = path;
            key = volume + "/" + path;
            String name = path.isEmpty() ? "Головна папка" : path.substring(0, path.length() - 1);
            title = name.substring(name.lastIndexOf('/') + 1);
            label = (MediaStore.VOLUME_EXTERNAL_PRIMARY.equals(volume) ? "" : volume + " / ")
                    + (path.isEmpty() ? "/" : path);
            chosen = GalleryRules.includeByDefault(path);
        }
    }

    final List<Album> albums = new ArrayList<>();
    final int access;
    int photos, videos, unavailable, failures;
    int rows, hidden, service, unsupported, dcim, directCamera;

    private Inventory(int access) { this.access = access; }

    boolean complete() { return access == FULL && unavailable == 0 && failures == 0; }

    static Inventory read(ContentResolver resolver, int permissions, CancellationSignal cancel) {
        Inventory result = new Inventory(permissions);
        Map<String,Album> paths = new HashMap<>();
        if ((permissions & (PHOTOS | SELECTED)) != 0)
            result.scan(resolver, MediaStore.Images.Media.EXTERNAL_CONTENT_URI, false, paths, cancel);
        if ((permissions & (VIDEOS | SELECTED)) != 0)
            result.scan(resolver, MediaStore.Video.Media.EXTERNAL_CONTENT_URI, true, paths, cancel);
        result.albums.addAll(paths.values());
        result.albums.sort((a,b) -> {
            int byDefault = Boolean.compare(b.chosen, a.chosen);
            if (byDefault != 0) return byDefault;
            int byCount = Integer.compare(b.items.size(), a.items.size());
            return byCount != 0 ? byCount : a.key.compareToIgnoreCase(b.key);
        });
        return result;
    }

    private void scan(ContentResolver resolver, Uri source, boolean video,
                      Map<String,Album> paths, CancellationSignal cancel) {
        String[] columns = {MediaColumns.VOLUME_NAME, MediaColumns.RELATIVE_PATH,
                MediaColumns.DISPLAY_NAME, MediaColumns.SIZE};
        String where = MediaColumns.IS_PENDING + " = 0";
        if (Build.VERSION.SDK_INT >= 30) where += " AND " + MediaColumns.IS_TRASHED + " = 0";
        try (Cursor cursor = resolver.query(source, columns, where, null, null, cancel)) {
            if (cursor == null) { failures++; return; }
            int volumeColumn = cursor.getColumnIndexOrThrow(MediaColumns.VOLUME_NAME);
            int pathColumn = cursor.getColumnIndexOrThrow(MediaColumns.RELATIVE_PATH);
            int nameColumn = cursor.getColumnIndexOrThrow(MediaColumns.DISPLAY_NAME);
            int sizeColumn = cursor.getColumnIndexOrThrow(MediaColumns.SIZE);
            while (cursor.moveToNext()) {
                cancel.throwIfCanceled();
                rows++;
                String volume = cursor.getString(volumeColumn);
                String path = cursor.getString(pathColumn);
                String name = cursor.getString(nameColumn);
                if (path == null || name == null || name.isEmpty() || volume == null) {
                    unavailable++;
                    continue;
                }
                while (path.startsWith("/")) path = path.substring(1);
                if (!path.isEmpty() && !path.endsWith("/")) path += "/";
                GalleryRules.Skip skip = GalleryRules.exclusion(path, name);
                if (skip != null) {
                    switch (skip) {
                        case HIDDEN: hidden++; break;
                        case SERVICE: service++; break;
                        case EXTENSION: unsupported++; break;
                    }
                    continue;
                }
                if (GalleryRules.inDcim(path)) dcim++;
                if ("DCIM/Camera/".equalsIgnoreCase(path)) directCamera++;
                if (video) videos++; else photos++;
                String key = volume + "/" + path;
                Album album = paths.get(key);
                if (album == null) {
                    album = new Album(volume, path);
                    paths.put(key, album);
                }
                long bytes = cursor.isNull(sizeColumn) ? -1 : cursor.getLong(sizeColumn);
                album.items.add(new Item(name, video, bytes));
                if (video) album.videos++; else album.photos++;
            }
        } catch (OperationCanceledException ex) {
            throw ex;
        } catch (RuntimeException ex) {
            // Keep the readable rows, but prohibit a complete report for this snapshot.
            failures++;
        }
    }

    void export(Context app, Uri target) throws IOException {
        if (access != access(app)) throw new SecurityException();
        OutputStream output = app.getContentResolver().openOutputStream(target, "wt");
        if (output == null) throw new IOException("Unable to create the requested document");
        try (JsonWriter json = new JsonWriter(new BufferedWriter(
                new OutputStreamWriter(output, StandardCharsets.UTF_8)))) {
            json.beginObject().name("version").value(1).name("complete").value(complete());
            json.name("items").beginArray();
            for (Album album : albums) {
                if (!album.chosen) continue;
                for (Item item : album.items) {
                    json.beginObject().name("folder").value(album.path).name("name").value(item.name);
                    json.name("kind").value(item.video ? "video" : "image").name("bytes");
                    if (item.size < 0) json.nullValue(); else json.value(item.size);
                    json.endObject();
                }
            }
            // Do not finalize a valid-looking JSON file if a permission was revoked during export.
            if (access != access(app)) throw new SecurityException();
            json.endArray().endObject();
        }
    }
}
