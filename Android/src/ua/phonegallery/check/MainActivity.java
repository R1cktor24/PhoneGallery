package ua.phonegallery.check;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ActivityNotFoundException;
import android.content.Context;
import android.content.Intent;
import android.graphics.Color;
import android.graphics.Insets;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.CancellationSignal;
import android.os.Handler;
import android.os.Looper;
import android.os.OperationCanceledException;
import android.provider.DocumentsContract;
import android.provider.Settings;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowInsets;
import android.widget.BaseAdapter;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.ListView;
import android.widget.TextView;

import java.io.IOException;
import java.text.NumberFormat;
import java.util.HashMap;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

public final class MainActivity extends Activity {
    private static final int REQUEST_MEDIA = 1, EXPORT_JSON = 2;
    private static final NumberFormat COUNT = NumberFormat.getIntegerInstance(new Locale("uk", "UA"));
    private final Rows rows = new Rows();
    private Session session;
    private Button action, refresh, reset, all, details;
    private TextView photos, videos, total, available, camera, status, message, folderCount;
    private View progress, permissions, folderBar;
    private boolean restored;

    /** Retain a pending document request and its exact selection through rotation, never on disk. */
    private static final class Session {
        final Context app;
        final Handler main = new Handler(Looper.getMainLooper());
        final ExecutorService worker = Executors.newSingleThreadExecutor();
        final Map<String,Boolean> choices = new HashMap<>();
        Runnable changed;
        Inventory result;
        CancellationSignal scan;
        boolean writing, picking, requested;
        String note;

        Session(Context app) { this.app = app; }
        boolean busy() { return scan != null || writing || picking; }
        void update() { if (changed != null) changed.run(); }

        void read() {
            if (writing || picking) return;
            if (scan != null) scan.cancel();
            result = null;
            note = null;
            int access = Inventory.access(app);
            scan = null;
            if (access == 0) { update(); return; }
            CancellationSignal signal = new CancellationSignal();
            scan = signal;
            update();
            worker.execute(() -> {
                try {
                    Inventory data = Inventory.read(app.getContentResolver(), access, signal);
                    main.post(() -> {
                        if (scan != signal || signal.isCanceled()) return;
                        scan = null;
                        if (Inventory.access(app) != access) { read(); return; }
                        for (Inventory.Album album : data.albums)
                            album.chosen = choices.getOrDefault(album.key, album.chosen);
                        result = data;
                        update();
                    });
                } catch (OperationCanceledException ignored) {
                    // A more recent request superseded this one.
                }
            });
        }

        void write(Uri target) {
            Inventory snapshot = result;
            if (snapshot == null || snapshot.access != Inventory.access(app)) {
                read();
                note = "Доступ змінився. Перевір папки й збережи список ще раз.";
                update();
                return;
            }
            writing = true;
            note = null;
            update();
            worker.execute(() -> {
                String text;
                try {
                    snapshot.export(app, target);
                    text = "Список збережено. На ПК запусти сканування, натисни «Звірити» й вибери список з USB.";
                } catch (IOException | RuntimeException ex) {
                    text = "Не вдалося записати файл. Перевір доступ, вільне місце й папку для збереження.";
                }
                String feedback = text;
                main.post(() -> {
                    writing = false;
                    if (snapshot.access != Inventory.access(app)) read();
                    note = feedback;
                    update();
                });
            });
        }
    }

    @Override public Object onRetainNonConfigurationInstance() { return session; }

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        Session previous = (Session)getLastNonConfigurationInstance();
        restored = previous != null;
        session = restored ? previous : new Session(getApplicationContext());
        if (Build.VERSION.SDK_INT >= 30) getWindow().setDecorFitsSystemWindows(false);
        else getWindow().getDecorView().setSystemUiVisibility(
                View.SYSTEM_UI_FLAG_LAYOUT_STABLE | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN |
                View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION | View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR |
                View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR);
        setContentView(R.layout.activity_main);
        View screen = findViewById(R.id.screen);
        screen.setOnApplyWindowInsetsListener((view, insets) -> {
            Insets padding;
            if (Build.VERSION.SDK_INT >= 30)
                padding = insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
            else padding = insets.getSystemWindowInsets();
            view.setPadding(padding.left, padding.top, padding.right, padding.bottom);
            return insets;
        });
        screen.requestApplyInsets();

        ListView list = findViewById(R.id.albums);
        View header = getLayoutInflater().inflate(R.layout.header, list, false);
        list.addHeaderView(header, null, false);
        list.setAdapter(rows);
        photos = header.findViewById(R.id.photos);
        videos = header.findViewById(R.id.videos);
        total = header.findViewById(R.id.total);
        folderCount = header.findViewById(R.id.folderCount);
        available = header.findViewById(R.id.available);
        camera = header.findViewById(R.id.camera);
        details = header.findViewById(R.id.details);
        all = header.findViewById(R.id.all);
        status = header.findViewById(R.id.status);
        progress = header.findViewById(R.id.progress);
        permissions = header.findViewById(R.id.permissions);
        folderBar = header.findViewById(R.id.folderBar);
        reset = header.findViewById(R.id.reset);
        refresh = findViewById(R.id.refresh);
        action = findViewById(R.id.action);
        message = findViewById(R.id.message);
        refresh.setOnClickListener(v -> session.read());
        header.findViewById(R.id.grant).setOnClickListener(v -> requestMedia());
        header.findViewById(R.id.settings).setOnClickListener(v ->
                startActivity(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                        Uri.parse("package:" + getPackageName()))));
        details.setOnClickListener(v -> showCounts());
        all.setOnClickListener(v -> {
            if (session.busy() || session.result == null) return;
            for (Inventory.Album a : session.result.albums) {
                a.chosen = true;
                session.choices.put(a.key, true);
            }
            session.note = null;
            render();
        });
        reset.setOnClickListener(v -> {
            if (session.busy() || session.result == null) return;
            session.choices.clear();
            for (Inventory.Album a : session.result.albums) a.chosen = GalleryRules.includeByDefault(a.path);
            session.note = null;
            render();
        });
        list.setOnItemClickListener((parent, view, position, id) -> {
            int index = position - list.getHeaderViewsCount();
            if (session.busy() || index < 0 || index >= rows.getCount()) return;
            Inventory.Album album = rows.getItem(index);
            album.chosen = !album.chosen;
            session.choices.put(album.key, album.chosen);
            session.note = null;
            render();
        });
        action.setOnClickListener(v -> {
            if (session.busy()) return;
            if (Inventory.access(this) == 0) requestMedia();
            else if (session.result == null) session.read();
            else selectFile();
        });
        session.changed = this::render;
    }

    @Override protected void onResume() {
        super.onResume();
        // Selected-photo access can change in Settings even if the permission bits stay identical.
        if (!session.busy() && (!restored || session.result == null ||
                session.result.access != Inventory.access(this))) session.read();
        else render();
        restored = false;
    }

    @Override protected void onDestroy() {
        session.changed = null;
        if (!isChangingConfigurations()) {
            if (session.scan != null) session.scan.cancel();
            session.worker.shutdown();
        }
        super.onDestroy();
    }

    private void requestMedia() {
        if (session.busy()) return;
        session.requested = true;
        requestPermissions(Inventory.permissions(), REQUEST_MEDIA);
    }

    @Override public void onRequestPermissionsResult(int code, String[] names, int[] grants) {
        super.onRequestPermissionsResult(code, names, grants);
        if (code == REQUEST_MEDIA) session.read();
    }

    private void selectFile() {
        Intent output = new Intent(Intent.ACTION_CREATE_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE)
                .setType("application/json").putExtra(Intent.EXTRA_TITLE, "PhoneGallery.json")
                .putExtra(DocumentsContract.EXTRA_INITIAL_URI,
                        DocumentsContract.buildDocumentUri("com.android.externalstorage.documents", "primary:Download"));
        session.picking = true;
        render();
        try { startActivityForResult(output, EXPORT_JSON); }
        catch (ActivityNotFoundException ex) {
            session.picking = false;
            session.note = "На телефоні немає програми для збереження документів.";
            render();
        }
    }

    @Override protected void onActivityResult(int code, int resultCode, Intent intent) {
        super.onActivityResult(code, resultCode, intent);
        if (code != EXPORT_JSON) return;
        session.picking = false;
        if (resultCode != RESULT_OK || intent == null || intent.getData() == null) {
            render();
            return;
        }
        session.write(intent.getData());
    }

    private static String n(int count) { return COUNT.format(count); }
    private static String split(int p, int v) { return n(p) + " фото   ·   " + n(v) + " відео"; }

    private void showCounts() {
        Inventory r = session.result;
        if (r == null || session.busy()) return;
        int selected = 0;
        for (Inventory.Album a : r.albums) if (a.chosen) selected += a.items.size();
        String text = (r.complete() ? "" : "Доступ або сканування неповні.\n\n")
                + "Записи Android · " + n(r.rows)
                + "\nПриховані · " + n(r.hidden)
                + "\nСлужбові папки й кеш · " + n(r.service)
                + "\nВідсіяно за розширенням · " + n(r.unsupported)
                + "\nБез шляху чи назви · " + n(r.unavailable)
                + "\nПісля фільтрів · " + n(r.photos + r.videos)
                + "\nПоза вибором · " + n(r.photos + r.videos - selected)
                + "\nВибрано для ПК · " + n(selected)
                + "\n\nУвесь DCIM · " + n(r.dcim)
                + "\nПрямо в DCIM/Camera · " + n(r.directCamera)
                + "\nРешта DCIM · " + n(r.dcim - r.directCamera)
                + "\n\nDCIM уже входить у підсумок після фільтрів. До списку для ПК потрапляють тільки позначені папки."
                + "\n\nAndroid повертає доступні локальні записи. Кошик і незавершені записи виключаємо ще в запиті, якщо система це підтримує.";
        new AlertDialog.Builder(this).setTitle("Як пораховано").setMessage(text)
                .setPositiveButton("Закрити", null).show();
    }

    private void render() {
        Inventory result = session.result;
        int access = Inventory.access(this);
        boolean busy = session.busy();
        boolean limited = access != Inventory.FULL;
        boolean ready = result != null;
        int p = 0, v = 0, folders = 0;
        if (ready) {
            for (Inventory.Album album : result.albums) {
                if (!album.chosen) continue;
                p += album.photos;
                v += album.videos;
                folders++;
            }
        }
        photos.setText(ready ? n(p) : "—");
        videos.setText(ready ? n(v) : "—");
        total.setText(ready ? n(p + v) : "—");
        available.setText(ready ? "Після фільтрів · " + n(result.photos + result.videos)
                + "\n" + split(result.photos, result.videos) : "Лише локальні фото й відео");
        camera.setVisibility(ready ? View.VISIBLE : View.GONE);
        if (ready) camera.setText("Увесь DCIM · " + n(result.dcim)
                + "\nCamera · " + n(result.directCamera) + "    Решта · " + n(result.dcim - result.directCamera));
        details.setVisibility(ready ? View.VISIBLE : View.GONE);
        details.setEnabled(!busy);
        all.setEnabled(!busy && ready && folders < result.albums.size());
        folderCount.setText(ready ? "Папки · " + folders + " з " + result.albums.size() : "Папки");
        folderBar.setVisibility(ready && !result.albums.isEmpty() ? View.VISIBLE : View.GONE);
        progress.setVisibility(busy ? View.VISIBLE : View.GONE);
        permissions.setVisibility(limited && !busy && (session.requested || access != 0) ? View.VISIBLE : View.GONE);
        refresh.setEnabled(!busy);
        reset.setEnabled(!busy);
        refresh.setVisibility(access == 0 ? View.INVISIBLE : View.VISIBLE);
        action.setEnabled(!busy && (!ready || p + v > 0));
        action.setAlpha(action.isEnabled() ? 1f : .58f);
        action.setText(session.scan != null ? "Підрахунок…" : session.writing ? "Збереження…" :
                access == 0 ? "Дозволити доступ" : ready ? "Зберегти список для ПК" : "Порахувати");
        String explanation;
        if (access == 0)
            explanation = "Надай доступ до всіх фото й відео, щоб звірити папки з комп’ютером. " +
                    "Програма читає назви, папки та розміри файлів. Оригінали залишаються на телефоні.";
        else if (session.scan != null) explanation = "Читаю каталог медіа Android…";
        else if (limited) explanation = "Обмежений доступ. Підраховано лише дозволені файли. " +
                    "Для повної звірки надай доступ до всіх фото й відео.";
        else explanation = "Кожен шлях рахуємо окремо. Сума DCIM охоплює всі його підпапки.";
        if (ready && !result.complete()) {
            if (result.failures > 0) explanation += "\nНе вдалося прочитати частину каталогу. Онови список.";
            if (result.unavailable > 0) explanation += "\nБез назви або шляху · " + n(result.unavailable);
        } else if (ready && result.albums.isEmpty()) explanation = "Доступних папок із медіа не знайдено.";
        status.setText(explanation);
        status.setTextColor(Color.parseColor(ready && !result.complete() ? "#8F4305" : "#465C78"));
        message.setText(session.note != null ? session.note : ready && p + v == 0 ?
                "Вибери папку з файлами." : ready ?
                "Збережи JSON у «Завантаження». Він містить шляхи, назви, типи та розміри." :
                "Файли не надсилаються через інтернет.");
        rows.notifyDataSetChanged();
    }

    private final class Rows extends BaseAdapter {
        @Override public int getCount() { return session.result == null ? 0 : session.result.albums.size(); }
        @Override public Inventory.Album getItem(int i) { return session.result.albums.get(i); }
        @Override public long getItemId(int i) { return i; }

        @Override public View getView(int i, View view, ViewGroup parent) {
            if (view == null) view = getLayoutInflater().inflate(R.layout.album, parent, false);
            Inventory.Album a = getItem(i);
            ((TextView)view.findViewById(R.id.name)).setText(a.title);
            ((TextView)view.findViewById(R.id.path)).setText(a.label);
            ((TextView)view.findViewById(R.id.split)).setText(split(a.photos, a.videos));
            ((TextView)view.findViewById(R.id.count)).setText(n(a.items.size()));
            ((CheckBox)view.findViewById(R.id.chosen)).setChecked(a.chosen);
            view.setContentDescription(a.label + ", " + split(a.photos, a.videos) +
                    (a.chosen ? ", вибрано" : ", не вибрано"));
            return view;
        }
    }
}
