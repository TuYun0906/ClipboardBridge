package clip;

import android.app.Dialog;
import android.content.res.ColorStateList;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.drawable.RippleDrawable;
import android.graphics.drawable.StateListDrawable;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.Looper;
import android.text.Editable;
import android.text.TextUtils;
import android.text.TextWatcher;
import android.util.LruCache;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.BaseAdapter;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.TextView;
import android.widget.Toast;
import java.io.IOException;
import java.time.Instant;
import java.time.LocalDate;
import java.time.ZoneId;
import java.time.format.DateTimeFormatter;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;

final class HistoryDialog extends BaseAdapter {
    private static final int[] SIZES = {10, 25, 50, 100};
    private static final DateTimeFormatter TIME = DateTimeFormatter.ofPattern("uuuu-MM-dd HH:mm:ss", Locale.ROOT);
    private final MainActivity ui;
    private final SyncService service;
    private final ZoneId zone = ZoneId.systemDefault();
    private final LocalDate[] bounds = new LocalDate[2];
    private final Set<String> selected = new HashSet<>();
    private final Handler main = new Handler(Looper.getMainLooper());
    private final HandlerThread searchThread = new HandlerThread("history-filter", android.os.Process.THREAD_PRIORITY_BACKGROUND);
    private final HandlerThread imageThread = new HandlerThread("history-images", android.os.Process.THREAD_PRIORITY_BACKGROUND);
    private final Handler search, images;
    private final LruCache<String, Bitmap> cache = new LruCache<String, Bitmap>(3 * 1024 * 1024) {
        @Override protected int sizeOf(String key, Bitmap value) { return value.getAllocationByteCount(); }
    };
    private final Dialog dialog;
    private final LinearLayout body, selectionBar;
    private final ListView list;
    private final TextView size, previous, next, pageLabel, feedback, preview, delete, empty;
    private final EditText query;
    private final TextView type, startDate, endDate;
    private State restored;

    static final class State {
        String term, expanded;
        int page, kind, copies, first, offset;
        LocalDate start, end;
        Set<String> selection;
    }

    State state() {
        State state = new State();
        state.term = query.getText().toString();
        state.page = page;
        state.kind = kind;
        state.copies = copies;
        state.start = bounds[0];
        state.end = bounds[1];
        state.selection = new HashSet<>(selected);
        state.expanded = expanded;
        state.first = list.getFirstVisiblePosition();
        if (list.getChildCount() > 0) state.offset = list.getChildAt(0).getTop();
        return state;
    }
    private List<ClipHistory.Entry> matches = Collections.emptyList();
    private List<ClipHistory.Entry> visible = Collections.emptyList();
    private String expanded;
    private int page, pageSize, kind, copies, revision;
    private boolean resetPosition;
    private volatile boolean closed;

    HistoryDialog(MainActivity ui, SyncService service) {
        this.ui = ui;
        this.service = service;
        searchThread.start();
        imageThread.start();
        search = new Handler(searchThread.getLooper());
        images = new Handler(imageThread.getLooper());
        body = ui.dialogBody("剪贴板历史");
        dialog = ui.appDialog(body, this::back);
        LinearLayout title = new LinearLayout(ui);
        title.setGravity(Gravity.CENTER_VERTICAL);
        View heading = body.getChildAt(0);
        body.removeView(heading);
        title.addView(heading, new LinearLayout.LayoutParams(0, -2, 1));
        title.addView(Style.action(ui, "关闭", false, dialog::dismiss), ui.dp(68), ui.dp(40));
        ui.add(body, title, 0, -2);

        LinearLayout searchRow = new LinearLayout(ui);
        query = ui.field("搜索文字或图片", "");
        query.setSingleLine(true);
        query.setBackground(Style.field(ui, Style.WHITE));
        Style.icon(query, "search", Style.MUTED, 16);
        searchRow.addView(query, new LinearLayout.LayoutParams(0, -1, 1));
        type = Style.action(ui, "全部", false, () -> {});
        type.setContentDescription("历史类型：全部");
        type.setOnClickListener(v -> {
            kind = kind == 0 ? Wire.TEXT : kind == Wire.TEXT ? Wire.IMAGE : 0;
            String name = kind == Wire.TEXT ? "文字" : kind == Wire.IMAGE ? "图片" : "全部";
            type.setText(name);
            type.setContentDescription("历史类型：" + name);
            filter(true, 0);
        });
        append(searchRow, type, 70);
        ui.add(body, searchRow, 12, ui.dp(44));

        LinearLayout dates = new LinearLayout(ui);
        TextView start = startDate = ui.historyDateButton("开始日期", 0, bounds, zone, () -> filter(true, 0));
        TextView end = endDate = ui.historyDateButton("结束日期", 1, bounds, zone, () -> filter(true, 0));
        ui.equal(dates, start);
        ui.equal(dates, end);
        TextView clear = Style.action(ui, "清除", false, () -> {
            bounds[0] = bounds[1] = null;
            start.setText("开始日期");
            end.setText("结束日期");
            filter(true, 0);
        });
        clear.setContentDescription("清除日期筛选");
        append(dates, clear, 52);
        ui.add(body, dates, 8, ui.dp(40));

        FrameLayout viewport = new FrameLayout(ui);
        list = new ListView(ui);
        list.setDivider(null);
        list.setDividerHeight(ui.dp(8));
        list.setSelector(android.R.color.transparent);
        list.setAdapter(this);
        list.setRecyclerListener(view -> ((Row)view).cancel());
        list.setOnItemClickListener((p, v, pos, id) -> tap(getItem(pos)));
        list.setOnItemLongClickListener((p, v, pos, id) -> {
            selected.add(getItem(pos).key);
            updateSelection();
            return true;
        });
        viewport.addView(list);
        empty = Style.label(ui, "正在读取历史记录…", 14, Style.MUTED, false);
        empty.setGravity(Gravity.CENTER);
        viewport.addView(empty);
        // Only the viewport shrinks when the keyboard or the selection bar needs space.
        LinearLayout.LayoutParams viewSize = new LinearLayout.LayoutParams(-1, ui.dp(470), 1);
        viewSize.topMargin = ui.dp(12);
        body.addView(viewport, viewSize);

        LinearLayout pager = new LinearLayout(ui);
        pageSize = Prefs.get(ui).getInt(Prefs.HISTORY_PAGE_SIZE, 50);
        if (Arrays.binarySearch(SIZES, pageSize) < 0) pageSize = 50;
        size = Style.action(ui, "每页 " + pageSize + " 条", false, () -> {
            pageSize = SIZES[(Arrays.binarySearch(SIZES, pageSize) + 1) % SIZES.length];
            Prefs.get(ui).edit().putInt(Prefs.HISTORY_PAGE_SIZE, pageSize).apply();
            changePage(0);
        });
        previous = Style.action(ui, "上一页", false, () -> changePage(page - 1));
        next = Style.action(ui, "下一页", false, () -> changePage(page + 1));
        pageLabel = Style.label(ui, "", 12, Style.MUTED, false);
        pageLabel.setGravity(Gravity.CENTER);
        pageLabel.setSingleLine();
        pageLabel.setAutoSizeTextTypeUniformWithConfiguration(9, 12, 1, android.util.TypedValue.COMPLEX_UNIT_SP);
        for (TextView button : new TextView[]{size, previous, next}) {
            button.setPadding(0, 0, 0, 0);
            button.setTextSize(13);
        }
        pager.addView(size, new LinearLayout.LayoutParams(0, -1, 1.35f));
        pager.addView(pageLabel, new LinearLayout.LayoutParams(0, -1, 1.05f));
        ui.equal(pager, previous);
        ui.equal(pager, next);
        ui.add(body, pager, 10, ui.dp(40));
        enabled(previous, false);
        enabled(next, false);

        feedback = Style.label(ui, "", 13, Style.BLUE, true);
        feedback.setGravity(Gravity.CENTER);
        feedback.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        feedback.setVisibility(View.GONE);
        ui.add(body, feedback, 6, ui.dp(24));
        selectionBar = new LinearLayout(ui);
        ui.add(body, selectionBar, 8, ui.dp(44));
        ui.equal(selectionBar, Style.action(ui, "取消多选", false, this::clearSelection));
        preview = Style.action(ui, "预览", false, this::previewSelected);
        delete = Style.action(ui, "删除", true, () -> ui.confirmHistoryDelete(service, new ArrayList<>(selected)));
        delete.setBackground(Style.ripple(ui, Style.DANGER, 12));
        ui.equal(selectionBar, preview);
        ui.equal(selectionBar, delete);
        selectionBar.setVisibility(View.GONE);
        query.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence s, int start, int count, int after) {}
            @Override public void onTextChanged(CharSequence s, int start, int before, int count) { filter(true, 100); }
            @Override public void afterTextChanged(Editable value) {}
        });
    }

    private void append(LinearLayout row, TextView button, int width) {
        button.setPadding(0, 0, 0, 0);
        LinearLayout.LayoutParams size = new LinearLayout.LayoutParams(ui.dp(width), -1);
        size.leftMargin = ui.dp(8);
        row.addView(button, size);
    }

    void open(State saved, Runnable dismissed) {
        if (saved != null) {
            restored = saved;
            query.setText(saved.term);
            page = saved.page;
            kind = saved.kind;
            type.setText(kind == Wire.TEXT ? "文字" : kind == Wire.IMAGE ? "图片" : "全部");
            type.setContentDescription("历史类型：" + type.getText());
            bounds[0] = saved.start;
            bounds[1] = saved.end;
            if (saved.start != null) startDate.setText(saved.start.toString());
            if (saved.end != null) endDate.setText(saved.end.toString());
            selected.addAll(saved.selection);
            expanded = saved.expanded;
            copies = saved.copies;
            if (copies > 0) feedback.setText(copies == 1 ? "已复制" : "已复制x" + copies);
            resetPosition = false;
        }
        dialog.setOnDismissListener(ignored -> {
            closed = true;
            search.removeCallbacksAndMessages(null);
            images.removeCallbacksAndMessages(null);
            main.removeCallbacksAndMessages(null);
            searchThread.quitSafely();
            imageThread.quitSafely();
            cache.evictAll();
            dismissed.run();
        });
        ui.showDialog(dialog, body);
        reload();
    }

    private void back() {
        if (selected.isEmpty()) dialog.dismiss();
        else clearSelection();
    }

    void reload() { filter(false, 0); }

    private void filter(boolean reset, int delay) {
        if (closed) return;
        resetPosition |= reset;
        int request = ++revision, filterKind = kind;
        String term = query.getText().toString();
        long start = bounds[0] == null ? 0 : bounds[0].atStartOfDay(zone).toInstant().toEpochMilli();
        long end = bounds[1] == null ? 0 : bounds[1].plusDays(1).atStartOfDay(zone).toInstant().toEpochMilli();
        search.removeCallbacksAndMessages(null);
        search.postDelayed(() -> {
            List<ClipHistory.Entry> snapshot = service.historySnapshot();
            if (snapshot == null || closed) return;
            List<ClipHistory.Entry> results = ClipHistory.filter(snapshot, term, filterKind, start, end);
            main.post(() -> {
                if (closed || revision != request || !dialog.isShowing()) return;
                matches = results;
                if (resetPosition) changePage(0);
                else display(false);
                if (restored != null && !resetPosition && restored.first < visible.size())
                    list.setSelectionFromTop(restored.first, restored.offset);
                restored = null;
                resetPosition = false;
            });
        }, delay);
    }

    private void changePage(int index) {
        page = index;
        selected.clear();
        expanded = null;
        display(true);
    }

    private static void enabled(TextView button, boolean value) {
        button.setEnabled(value);
        button.setAlpha(value ? 1f : 0.48f);
    }

    private void display(boolean top) {
        int count = Math.max(1, (matches.size() + pageSize - 1) / pageSize);
        page = Math.min(count - 1, Math.max(0, page));
        int start = page * pageSize;
        List<ClipHistory.Entry> rows = matches.subList(start, Math.min(matches.size(), start + pageSize));
        boolean changed = !visible.equals(rows);
        visible = rows;
        size.setText("每页 " + pageSize + " 条");
        pageLabel.setText((page + 1) + "/" + count);
        enabled(previous, page > 0);
        enabled(next, page + 1 < count);
        empty.setText(kind == 0 && query.length() == 0 && bounds[0] == null && bounds[1] == null
                ? "暂无历史记录" : "没有匹配的记录");
        empty.setVisibility(visible.isEmpty() ? View.VISIBLE : View.GONE);
        selected.removeIf(key -> visible.stream().noneMatch(entry -> entry.key.equals(key)));
        updateSelection();
        if (changed || top) notifyDataSetChanged();
        if (top) list.setSelection(0);
    }

    private void tap(ClipHistory.Entry entry) {
        if (!selected.isEmpty()) {
            if (!selected.remove(entry.key)) selected.add(entry.key);
            updateSelection();
            return;
        }
        service.copyHistory(entry, success -> {
            if (closed || !dialog.isShowing()) return;
            if (!success) {
                Toast.makeText(ui, "无法复制该记录", Toast.LENGTH_SHORT).show();
                return;
            }
            feedback.setText(++copies == 1 ? "已复制" : "已复制x" + copies);
            if (selected.isEmpty()) feedback.setVisibility(View.VISIBLE);
        });
    }

    private void clearSelection() {
        selected.clear();
        updateSelection();
    }

    private void updateSelection() {
        if (expanded != null && (selected.size() != 1 || !selected.contains(expanded))) {
            expanded = null;
            notifyDataSetChanged();
        }
        selectionBar.setVisibility(selected.isEmpty() ? View.GONE : View.VISIBLE);
        feedback.setVisibility(selected.isEmpty() && copies > 0 ? View.VISIBLE : View.GONE);
        preview.setVisibility(selected.size() == 1 ? View.VISIBLE : View.GONE);
        preview.setText(expanded == null ? "预览" : "收起");
        delete.setText("删除 (" + selected.size() + ")");
        for (int i = 0; i < list.getChildCount(); i++) {
            Row row = (Row)list.getChildAt(i);
            row.setActivated(selected.contains(row.key));
        }
    }

    private void previewSelected() {
        if (selected.size() != 1) return;
        for (int i = 0; i < visible.size(); i++) {
            ClipHistory.Entry entry = visible.get(i);
            if (!selected.contains(entry.key)) continue;
            if (entry.kind == Wire.TEXT) ui.previewHistoryText(service, entry);
            else {
                expanded = entry.key.equals(expanded) ? null : entry.key;
                updateSelection();
                notifyDataSetChanged();
                list.setSelectionFromTop(i, 0);
            }
            break;
        }
    }

    @Override public int getCount() { return visible.size(); }
    @Override public ClipHistory.Entry getItem(int position) { return visible.get(position); }
    @Override public long getItemId(int position) { return position; }

    @Override public View getView(int position, View convert, ViewGroup parent) {
        Row row = convert == null ? new Row() : (Row)convert;
        row.bind(getItem(position));
        return row;
    }

    private final class Row extends LinearLayout {
        final TextView label, time, source;
        final ImageView image;
        String key;
        Runnable pending;

        Row() {
            super(ui);
            setOrientation(VERTICAL);
            StateListDrawable surface = new StateListDrawable();
            surface.addState(new int[]{android.R.attr.state_activated}, Style.outline(ui, Style.TINT, Style.BLUE, 14));
            surface.addState(new int[0], Style.surface(ui, Style.WHITE, 14));
            setBackground(new RippleDrawable(ColorStateList.valueOf(0x203368ea), surface, null));
            setPadding(ui.dp(14), ui.dp(12), ui.dp(14), ui.dp(11));
            image = new ImageView(ui);
            image.setScaleType(ImageView.ScaleType.FIT_CENTER);
            image.setClipToOutline(true);
            image.setBackground(Style.surface(ui, Style.BACKGROUND, 10));
            addView(image, ui.dp(112), ui.dp(72));
            label = Style.label(ui, "", 15, Style.INK, false);
            label.setMaxLines(3);
            label.setEllipsize(TextUtils.TruncateAt.END);
            label.setLineSpacing(ui.dp(2), 1);
            ui.add(this, label, 0, -2);
            time = Style.label(ui, "", 12, Style.MUTED, false);
            source = Style.label(ui, "", 12, Style.MUTED, false);
            source.setSingleLine();
            source.setEllipsize(TextUtils.TruncateAt.END);
            ui.add(this, time, 6, -2);
            ui.add(this, source, 1, -2);
        }

        void bind(ClipHistory.Entry entry) {
            cancel();
            key = entry.key;
            setActivated(selected.contains(key));
            boolean photo = entry.kind == Wire.IMAGE;
            image.setVisibility(photo ? VISIBLE : GONE);
            image.setImageDrawable(null);
            label.setVisibility(photo && entry.compressionLabel == null ? GONE : VISIBLE);
            label.setTextColor(photo ? Style.BLUE : Style.INK);
            label.setTextSize(photo ? 12 : 15);
            label.setPadding(0, photo ? ui.dp(5) : 0, 0, 0);
            // Keep layout for a megabyte-long clip bounded. Copy and edit use the full text.
            String text = entry.text;
            if (text.length() > 512) text = text.substring(0, Character.isHighSurrogate(text.charAt(511)) ? 511 : 512) + "…";
            label.setText(photo ? entry.compressionLabel : text);
            time.setText(entry.copiedAt == 0 ? "复制时间未知" : TIME.format(Instant.ofEpochMilli(entry.copiedAt).atZone(zone)));
            source.setText("来自 " + (entry.source == null ? "未知设备" : entry.source));
            if (photo) showImage(entry);
        }

        void cancel() {
            if (pending != null) images.removeCallbacks(pending);
            pending = null;
        }

        void showImage(ClipHistory.Entry entry) {
            boolean large = key.equals(expanded);
            ViewGroup.LayoutParams params = image.getLayoutParams();
            params.width = large ? -1 : ui.dp(112);
            params.height = ui.dp(large ? 240 : 72);
            image.setContentDescription(large ? "图片预览" : "图片缩略图");
            Bitmap thumb = cache.get(key);
            image.setImageBitmap(thumb);
            if (thumb != null && !large) return;
            pending = new Runnable() {
                @Override public void run() {
                    if (closed) return;
                    Bitmap bitmap = decode(entry, large ? 1440 : 256);
                    main.post(() -> {
                        if (closed || pending != this || !entry.key.equals(key)) return;
                        pending = null;
                        if (bitmap == null) {
                            if (thumb == null) {
                                image.setVisibility(GONE);
                                label.setVisibility(VISIBLE);
                                label.setText("图片无法读取");
                            }
                            return;
                        }
                        if (!large) cache.put(entry.key, bitmap);
                        image.setImageBitmap(bitmap);
                    });
                }
            };
            images.post(pending);
        }
    }

    private static Bitmap decode(ClipHistory.Entry entry, int maxSide) {
        try {
            byte[] bytes = ClipHistory.read(entry.file).data;
            BitmapFactory.Options options = new BitmapFactory.Options();
            options.inJustDecodeBounds = true;
            BitmapFactory.decodeByteArray(bytes, 0, bytes.length, options);
            if (options.outWidth <= 0 || options.outHeight <= 0) return null;
            options.inJustDecodeBounds = false;
            options.inSampleSize = 1;
            while (Math.max(options.outWidth, options.outHeight) / options.inSampleSize > maxSide)
                options.inSampleSize *= 2;
            return BitmapFactory.decodeByteArray(bytes, 0, bytes.length, options);
        } catch (IOException | RuntimeException unavailable) { return null; }
    }
}
