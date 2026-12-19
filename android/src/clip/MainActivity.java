package clip;

import android.app.Activity;
import android.app.DatePickerDialog;
import android.app.Dialog;
import android.content.BroadcastReceiver;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.text.InputType;
import android.view.Gravity;
import android.view.View;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.Switch;
import android.widget.TextView;
import android.widget.Toast;
import java.time.LocalDate;
import java.time.ZoneId;
import rikka.shizuku.Shizuku;

public final class MainActivity extends Activity {
    private static final int IMAGE = 31, MEDIA = 32, NOTICE = 33, CAPTURE = 35, CAPTURE_OVERLAY = 36;
    private SharedPreferences prefs;
    private ClipboardManager clipboard;
    private TextView status, mediaHint, authorize, bannerPermission;
    private EditText host, pair;
    private View statusDot;
    private TextView hostAddress, hostCode;
    private Switch media, internet, auto, screenshotBubble;
    private boolean updating, configuredMode, capturePermissionPending;
    private final java.util.Set<Dialog> dialogs = new java.util.LinkedHashSet<>();
    private HistoryDialog historyDialog;
    private EditText draft;
    private ClipHistory.Entry editing;
    private java.util.concurrent.CompletableFuture<String> pendingSave;

    // Keep potentially large drafts in memory, outside the saved-state Binder transaction.
    private static final class ScreenState {
        HistoryDialog.State history;
        String text;
        ClipHistory.Entry entry;
        java.util.concurrent.CompletableFuture<String> pending;
    }

    @Override public Object onRetainNonConfigurationInstance() {
        ScreenState state = new ScreenState();
        if (historyDialog != null) state.history = historyDialog.state();
        if (draft != null) {
            state.text = draft.getText().toString();
            state.entry = editing;
            state.pending = pendingSave;
        }
        return state;
    }

    @Override protected void onDestroy() {
        for (Dialog dialog : new java.util.ArrayList<>(dialogs)) dialog.dismiss();
        dialogs.clear();
        super.onDestroy();
    }

    private void track(Dialog dialog) {
        dialog.setOwnerActivity(this);
        dialog.getWindow().getDecorView().addOnAttachStateChangeListener(new View.OnAttachStateChangeListener() {
            @Override public void onViewAttachedToWindow(View view) { dialogs.add(dialog); }
            @Override public void onViewDetachedFromWindow(View view) { dialogs.remove(dialog); }
        });
    }
    private final ClipboardManager.OnPrimaryClipChangedListener clipChanges = this::captureFocused;
    private final BroadcastReceiver statusChanges = new BroadcastReceiver() {
        @Override public void onReceive(Context context, Intent intent) {
            if (SyncService.HISTORY.equals(intent.getAction())) {
                if (refreshHistory != null) refreshHistory.run();
                return;
            }
            refreshStatus();
            if (refreshDeviceList != null) refreshDeviceList.run();
            captureFocused();
        }
    };

    @Override public void onCreate(Bundle savedState) {
        super.onCreate(savedState);
        prefs = Prefs.get(this);
        capturePermissionPending = savedState != null && savedState.getBoolean("capturePermissionPending");
        clipboard = getSystemService(ClipboardManager.class);
        configuredMode = prefs.getBoolean(Prefs.INTERNET, false);
        buildScreen();
        ScreenState previous = (ScreenState)getLastNonConfigurationInstance();
        if (savedState == null) {
            findViewById(android.R.id.content).post(() -> {
                if (!isFinishing() && !isDestroyed()) openAction(getIntent());
            });
        } else if (previous != null) {
            if (previous.history != null) showHistory(previous.history);
            if (previous.text != null) {
                if (previous.entry == null) {
                    sendText();
                    draft.setText(previous.text);
                } else if (SyncService.running != null) {
                    previewHistoryText(SyncService.running, previous.entry, previous.text, previous.pending);
                }
            }
        }
    }

    @Override protected void onSaveInstanceState(Bundle state) {
        state.putBoolean("capturePermissionPending", capturePermissionPending);
        super.onSaveInstanceState(state);
    }

    @Override protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        openAction(intent);
    }

    @Override protected void onStart() {
        super.onStart();
        clipboard.addPrimaryClipChangedListener(clipChanges);
        IntentFilter filter = new IntentFilter(SyncService.STATUS);
        filter.addAction(SyncService.HISTORY);
        if (Build.VERSION.SDK_INT >= 33) registerReceiver(statusChanges, filter, Context.RECEIVER_NOT_EXPORTED);
        else registerReceiver(statusChanges, filter);
        if (refreshHistory != null) refreshHistory.run();
    }

    @Override protected void onResume() {
        super.onResume();
        SyncService.start(this);
        refreshStatus();
        updating = true;
        media.setChecked(prefs.getBoolean(Prefs.MEDIA, false) && Prefs.canReadMedia(this));
        updating = false;
        refreshBannerPermission();
        refreshScreenshotSwitch();
    }

    @Override protected void onStop() {
        clipboard.removePrimaryClipChangedListener(clipChanges);
        unregisterReceiver(statusChanges);
        super.onStop();
    }

    @Override public void onWindowFocusChanged(boolean hasFocus) {
        super.onWindowFocusChanged(hasFocus);
        if (hasFocus) captureFocused();
    }

    private void captureFocused() {
        SyncService service = SyncService.running;
        if (service != null) service.readFocusedClipboard(hasWindowFocus());
    }

    private void buildScreen() {
        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.setBackgroundColor(Style.BACKGROUND);
        scroll.setOnApplyWindowInsetsListener((view, insets) -> {
            if (Build.VERSION.SDK_INT >= 30) {
                android.graphics.Insets safe = insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout() | WindowInsets.Type.ime());
                view.setPadding(safe.left, safe.top, safe.right, safe.bottom);
            }
            return insets;
        });
        if (Build.VERSION.SDK_INT >= 30) {
            getWindow().setDecorFitsSystemWindows(false);
        } else {
            getWindow().setStatusBarColor(Style.INK);
            getWindow().setNavigationBarColor(Color.BLACK);
        }
        int width = getResources().getConfiguration().screenWidthDp;
        boolean wide = width >= 720;
        boolean narrow = width < 360;
        LinearLayout root = Style.column(this);
        int side = dp(wide ? 26 : narrow ? 12 : 16);
        root.setPadding(side, dp(18), side, dp(10));
        root.setFocusableInTouchMode(true);
        android.widget.FrameLayout.LayoutParams content = new android.widget.FrameLayout.LayoutParams(
                width > 1000 ? dp(1000) : -1, -2, Gravity.TOP | Gravity.CENTER_HORIZONTAL);
        scroll.addView(root, content);

        LinearLayout header = new LinearLayout(this);
        header.setGravity(Gravity.CENTER_VERTICAL);
        android.widget.ImageView logo = new android.widget.ImageView(this);
        logo.setImageResource(getResources().getIdentifier("clip_icon", "drawable", getPackageName()));
        int dimension = dp(narrow ? 34 : 42);
        header.addView(logo, dimension, dimension);
        LinearLayout identity = Style.column(this);
        identity.setPadding(dp(9), 0, dp(4), 0);
        TextView title = Style.label(this, "跨设备剪贴板", narrow ? 19 : 22, Style.INK, true);
        title.setSingleLine();
        title.setAutoSizeTextTypeUniformWithConfiguration(14, narrow ? 19 : 22, 1, android.util.TypedValue.COMPLEX_UNIT_SP);
        identity.addView(title);
        LinearLayout connectionState = new LinearLayout(this);
        connectionState.setGravity(Gravity.CENTER_VERTICAL);
        statusDot = new View(this);
        statusDot.setBackground(Style.surface(this, 0xffde9631, 4));
        connectionState.addView(statusDot, dp(7), dp(7));
        status = Style.label(this, "等待连接", 13, Style.MUTED, false);
        status.setPadding(dp(6), 0, 0, 0);
        status.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        connectionState.addView(status);
        add(identity, connectionState, 2, -2);
        header.addView(identity, new LinearLayout.LayoutParams(0, -2, 1));
        TextView help = Style.action(this, "如何上手", false, this::showHelp);
        help.setTextColor(Style.MUTED);
        help.setTextSize(13);
        help.setBackground(Style.ripple(this, Color.TRANSPARENT, 10));
        help.setPadding(dp(6), 0, dp(4), 0);
        if (!narrow) Style.icon(help, "help", Style.MUTED, 16);
        header.addView(help, -2, dp(44));
        add(root, header, 0, -2);

        LinearLayout sending = new LinearLayout(this);
        equal(sending, Style.shortcut(this, "发送文字", "send", true, this::sendText));
        equal(sending, Style.shortcut(this, "选择图片", "image", false, this::selectImage));
        equal(sending, Style.shortcut(this, "历史记录", "history", false, this::showHistory));
        add(root, sending, 18, dp(76));
        LinearLayout devices = new LinearLayout(this);
        TextView online = Style.action(this, "在线设备", false, this::showDevices);
        TextView refresh = Style.action(this, "刷新记录", false, () -> {
            SyncService service = SyncService.running;
            Toast.makeText(this, service == null ? "同步服务正在启动" : service.refreshHistory(), Toast.LENGTH_SHORT).show();
        });
        Style.centerIcon(online, "device");
        Style.centerIcon(refresh, "refresh");
        equal(devices, online);
        equal(devices, refresh);
        add(root, devices, 8, dp(44));

        LinearLayout sections = wide ? new LinearLayout(this) : Style.column(this);
        add(root, sections, 0, -2);
        LinearLayout connection = card(sections, "连接", "link");
        boolean isHost = prefs.getBoolean(Prefs.HOST, false);
        Switch role = toggle(connection, "作为主机", isHost);
        LinearLayout clientFields = Style.column(this);
        add(connection, clientFields, 0, -2);
        LinearLayout hostFields = Style.column(this);
        add(connection, hostFields, 0, -2);
        hostAddress = Style.label(this, "正在获取主机地址…", 15, Style.INK, true);
        add(hostFields, hostAddress, 9, -2);
        hostCode = Style.action(this, "复制配对码", false, () -> {
            SyncService service = SyncService.running;
            if (service == null || service.hostPairingCode().isEmpty()) return;
            ClipboardManager clipboard = getSystemService(ClipboardManager.class);
            android.content.ClipData clip = android.content.ClipData.newPlainText(getPackageName() + ".received", service.hostPairingCode());
            android.os.PersistableBundle extras = new android.os.PersistableBundle();
            extras.putBoolean("android.content.extra.IS_SENSITIVE", true);
            clip.getDescription().setExtras(extras);
            clipboard.setPrimaryClip(clip);
            Toast.makeText(this, "已复制配对码", Toast.LENGTH_SHORT).show();
        });
        add(hostFields, hostCode, 10, dp(44));
        java.util.function.Consumer<Boolean> displayRole = enabled -> {
            clientFields.setVisibility(enabled ? View.GONE : View.VISIBLE);
            hostFields.setVisibility(enabled ? View.VISIBLE : View.GONE);
        };
        displayRole.accept(isHost);
        role.setOnCheckedChangeListener((button, enabled) -> {
            displayRole.accept(enabled);
            prefs.edit().putBoolean(Prefs.HOST, enabled).apply();
            refreshStatus();
        });
        internet = toggle(clientFields, "公网模式", configuredMode);
        host = field(connectionHint(configuredMode),
                prefs.getString(configuredMode ? Prefs.WAN : Prefs.LAN, ""));
        host.setSingleLine(true);
        host.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        add(clientFields, host, 7, dp(48));
        pair = field("主机配对码", prefs.getString(Prefs.PAIR, ""));
        pair.setSingleLine(true);
        pair.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD);
        add(clientFields, pair, 9, dp(48));
        add(clientFields, Style.action(this, "保存连接", true, this::saveConnection), 12, dp(46));
        internet.setOnCheckedChangeListener((button, enabled) -> {
            prefs.edit().putString(configuredMode ? Prefs.WAN : Prefs.LAN, host.getText().toString().trim())
                    .putString(Prefs.PAIR, pair.getText().toString().trim())
                    .putBoolean(Prefs.INTERNET, enabled).apply();
            configuredMode = enabled;
            host.setHint(connectionHint(enabled));
            host.setText(prefs.getString(enabled ? Prefs.WAN : Prefs.LAN, ""));
        });

        LinearLayout options = card(sections, "同步与历史", "settings");
        Switch saveImages = toggle(options, "历史记录保存图片",
                prefs.getBoolean(ClipHistory.SAVE_IMAGES, false));
        saveImages.setOnCheckedChangeListener((button, enabled) ->
                prefs.edit().putBoolean(ClipHistory.SAVE_IMAGES, enabled).apply());
        Switch compress = toggle(options, "发送前压缩图片", prefs.getBoolean(Prefs.COMPRESS, false));
        compress.setOnCheckedChangeListener((button, enabled) ->
                prefs.edit().putBoolean(Prefs.COMPRESS, enabled).apply());
        auto = toggle(options, "打开软件时自动发送剪贴板", prefs.getBoolean(Prefs.AUTO, false));
        authorize = Style.action(this, "授权 Shizuku 后台同步", false, this::requestBackgroundAccess);
        add(options, authorize, 4, dp(42));
        auto.setOnCheckedChangeListener((button, enabled) -> {
            SharedPreferences.Editor settings = prefs.edit().putBoolean(Prefs.AUTO, enabled);
            if (enabled) settings.putLong(Prefs.AUTO_SINCE, System.currentTimeMillis());
            settings.apply();
            refreshStatus();
        });
        screenshotBubble = toggle(options, "截屏发送悬浮窗",
                prefs.getBoolean(Prefs.SCREENSHOT_BUBBLE, false) && android.provider.Settings.canDrawOverlays(this));
        screenshotBubble.setOnCheckedChangeListener((button, enabled) -> {
            if (updating) return;
            if (enabled && !android.provider.Settings.canDrawOverlays(this)) {
                Intent settings = new Intent(android.provider.Settings.ACTION_MANAGE_OVERLAY_PERMISSION,
                        Uri.parse("package:" + getPackageName()));
                try { startActivityForResult(settings, CAPTURE_OVERLAY); }
                catch (android.content.ActivityNotFoundException unavailable) {
                    refreshScreenshotSwitch();
                    Toast.makeText(this, "请在系统设置中允许显示悬浮窗", Toast.LENGTH_SHORT).show();
                }
            } else prefs.edit().putBoolean(Prefs.SCREENSHOT_BUBBLE, enabled).apply();
        });
        media = toggle(options, "自动发送截图与拍照", false);
        media.setOnCheckedChangeListener((button, enabled) -> {
            if (updating) return;
            if (enabled && !Prefs.canReadMedia(this)) {
                if (Build.VERSION.SDK_INT >= 34) {
                    requestPermissions(new String[]{Prefs.mediaPermission(),
                            android.Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED}, MEDIA);
                } else requestPermissions(new String[]{Prefs.mediaPermission()}, MEDIA);
            } else enableMedia(enabled);
        });
        if (SyncService.useImageNotification()) {
            bannerPermission = Style.action(this, "允许显示底部发送提示", false, this::openBannerPermission);
            add(options, bannerPermission, 6, dp(42));
            refreshBannerPermission();
        }
        mediaHint = Style.label(this, "✓ 已开启截图与拍照同步", 13, Style.BLUE, true);
        mediaHint.setVisibility(View.GONE);
        options.addView(mediaHint);
        TextView github = Style.label(this, "github页", 14, Style.BLUE, false);
        github.setGravity(Gravity.CENTER);
        github.setPaintFlags(github.getPaintFlags() | android.graphics.Paint.UNDERLINE_TEXT_FLAG);
        github.setFocusable(true);
        github.setOnClickListener(view -> openLink("https://github.com/TuYun0906/ClipboardBridge"));
        add(root, github, 8, dp(44));
        setContentView(scroll);
        if (Build.VERSION.SDK_INT >= 30) scroll.post(() -> {
            WindowInsetsController controller = scroll.getWindowInsetsController();
            if (controller != null) {
                int appearance = WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS |
                        WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS;
                controller.setSystemBarsAppearance(appearance, appearance);
            }
        });
        root.requestFocus();
    }

    private void saveConnection() {
        String address = host.getText().toString().trim();
        if (!address.isEmpty() && Endpoint.parse(address, Prefs.PORT) == null) {
            host.setError("填写 IP 或域名，可加端口，例如 example.com:50001");
            return;
        }
        getSystemService(android.view.inputmethod.InputMethodManager.class)
                .hideSoftInputFromWindow(host.getWindowToken(), 0);
        host.clearFocus();
        pair.clearFocus();
        prefs.edit().putString(configuredMode ? Prefs.WAN : Prefs.LAN, address)
                .putString(Prefs.PAIR, pair.getText().toString().trim()).apply();
        if (Build.VERSION.SDK_INT >= 33 &&
                checkSelfPermission(android.Manifest.permission.POST_NOTIFICATIONS) != android.content.pm.PackageManager.PERMISSION_GRANTED &&
                !prefs.getBoolean("askedNotice", false)) {
            prefs.edit().putBoolean("askedNotice", true).apply();
            requestPermissions(new String[]{android.Manifest.permission.POST_NOTIFICATIONS}, NOTICE);
        }
    }

    private static String connectionHint(boolean publicMode) {
        return publicMode ? "Tailscale 地址或映射地址及端口" : "主机的局域网地址";
    }

    private void refreshBannerPermission() {
        if (bannerPermission == null) return;
        boolean needed = media.isChecked() && !android.provider.Settings.canDrawOverlays(this);
        bannerPermission.setVisibility(needed ? View.VISIBLE : View.GONE);
    }

    private void openBannerPermission() {
        Intent settings = new Intent(android.provider.Settings.ACTION_MANAGE_OVERLAY_PERMISSION,
                Uri.parse("package:" + getPackageName()));
        try { startActivity(settings); }
        catch (android.content.ActivityNotFoundException unavailable) {
            Toast.makeText(this, "请在系统设置中允许跨设备剪贴板显示悬浮窗", Toast.LENGTH_LONG).show();
        }
    }

    private void enableMedia(boolean enabled) {
        prefs.edit().putBoolean(Prefs.MEDIA, enabled).apply();
        updating = true;
        media.setChecked(enabled);
        updating = false;
        refreshBannerPermission();
        if (!enabled) return;
        mediaHint.animate().cancel();
        mediaHint.setVisibility(View.VISIBLE);
        mediaHint.setAlpha(0);
        mediaHint.setTranslationY(dp(7));
        mediaHint.animate().alpha(1).translationY(0).setDuration(175).start();
        mediaHint.postDelayed(() -> mediaHint.animate().alpha(0).setDuration(180)
                .withEndAction(() -> mediaHint.setVisibility(View.GONE)).start(), 850);
    }

    @Override public void onRequestPermissionsResult(int code, String[] permissions, int[] grants) {
        super.onRequestPermissionsResult(code, permissions, grants);
        if (code == MEDIA) {
            boolean granted = Prefs.canReadMedia(this);
            enableMedia(granted);
            if (!granted) Toast.makeText(this, "自动发送需要完整的照片权限", Toast.LENGTH_SHORT).show();
        }
    }

    private void refreshScreenshotSwitch() {
        updating = true;
        screenshotBubble.setChecked(prefs.getBoolean(Prefs.SCREENSHOT_BUBBLE, false) &&
                android.provider.Settings.canDrawOverlays(this));
        updating = false;
    }

    private void openAction(Intent intent) {
        String mode = intent.getStringExtra("mode");
        if ("text".equals(mode)) sendText();
        if ("image".equals(mode)) selectImage();
        intent.removeExtra("mode");
        if ("capture-permission".equals(mode) && !capturePermissionPending && prefs.getBoolean(Prefs.SCREENSHOT_BUBBLE, false) &&
                android.provider.Settings.canDrawOverlays(this)) {
            android.media.projection.MediaProjectionManager manager =
                    getSystemService(android.media.projection.MediaProjectionManager.class);
            Intent consent = Build.VERSION.SDK_INT >= 34
                    ? manager.createScreenCaptureIntent(android.media.projection.MediaProjectionConfig.createConfigForDefaultDisplay())
                    : manager.createScreenCaptureIntent();
            capturePermissionPending = true;
            startActivityForResult(consent, CAPTURE);
        }
    }

    private void sendText() {
        EditText entry = field("输入要发送的文字", "");
        entry.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_MULTI_LINE);
        entry.setMinLines(3);
        entry.setMaxLines(8);
        LinearLayout body = dialogBody("发送文字");
        body.addView(entry, new LinearLayout.LayoutParams(-1, -2, 1));
        Dialog dialog = appDialog(body);
        trackDraft(dialog, entry, null);
        dialogActions(body, dialog, "取消", "发送", () -> {
            String text = entry.getText().toString();
            if (text.isEmpty()) { entry.setError("请输入文字"); return; }
            submit(java.util.Collections.singletonList(text), false);
            dialog.dismiss();
        });
        showDialog(dialog, body);
    }

    private void trackDraft(Dialog dialog, EditText input, ClipHistory.Entry entry) {
        draft = input;
        editing = entry;
        dialog.setOnDismissListener(ignored -> {
            if (draft == input) { draft = null; editing = null; }
        });
    }

    private void selectImage() {
        Intent intent = new Intent(Intent.ACTION_OPEN_DOCUMENT).setType("image/*")
                .addCategory(Intent.CATEGORY_OPENABLE).putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true);
        startActivityForResult(intent, IMAGE);
    }

    @Override protected void onActivityResult(int code, int result, Intent data) {
        super.onActivityResult(code, result, data);
        if (code == CAPTURE_OVERLAY) {
            prefs.edit().putBoolean(Prefs.SCREENSHOT_BUBBLE, android.provider.Settings.canDrawOverlays(this)).apply();
            refreshScreenshotSwitch();
            return;
        }
        if (code == CAPTURE) {
            capturePermissionPending = false;
            if (result == RESULT_OK && data != null && prefs.getBoolean(Prefs.SCREENSHOT_BUBBLE, false)) {
                SyncService.authorizeCapture(this, result, data);
                moveTaskToBack(true);
            }
            return;
        }
        if (code != IMAGE || result != RESULT_OK || data == null) return;
        android.content.ClipData selection = data.getClipData();
        java.util.List<Object> images = new java.util.ArrayList<>();
        if (selection == null) {
            if (data.getData() != null) images.add(data.getData());
        } else {
            for (int i = 0; i < selection.getItemCount(); i++) {
                Uri image = selection.getItemAt(i).getUri();
                if (image != null) images.add(image);
            }
        }
        submit(images, true);
    }

    private Runnable refreshDeviceList;

    private void showDevices() {
        LinearLayout body = dialogBody("在线设备");
        LinearLayout list = Style.column(this);
        ScrollView scroll = new ScrollView(this);
        scroll.addView(list);
        add(body, scroll, 4, Math.min(dp(280), getResources().getDisplayMetrics().heightPixels / 3));
        Runnable refresh = () -> {
            SyncService service = SyncService.running;
            String devices = service == null ? "" : service.devices();
            list.removeAllViews();
            if (devices.isEmpty()) {
                add(list, Style.label(this, "暂无连接", 15, Style.MUTED, false), 6, -2);
                return;
            }
            String[] names = devices.split("\n");
            for (int i = 0; i < names.length; i++)
                add(list, Style.label(this, names[i] + (i == 0 ? "（主机）" : ""), 15,
                        i == 0 ? Style.BLUE : Style.INK, i == 0), 8, -2);
        };
        refreshDeviceList = refresh;
        refresh.run();
        Dialog dialog = appDialog(body);
        dialog.setOnDismissListener(ignored -> { if (refreshDeviceList == refresh) refreshDeviceList = null; });
        add(body, Style.action(this, "关闭", false, dialog::dismiss), 16, dp(44));
        showDialog(dialog, body);
    }

    private void submit(java.util.List<Object> contents, boolean images) {
        SyncService service = SyncService.running;
        if (service != null) service.sendManual(contents, images);
        else Toast.makeText(this, "同步服务正在启动", Toast.LENGTH_SHORT).show();
    }

    private Runnable refreshHistory;

    private void showHelp() {
        ScrollView scroll = new ScrollView(this);
        LinearLayout body = Style.column(this);
        scroll.addView(body);
        helpSection(body, "局域网配对", "让电脑和安卓设备连接同一个局域网。在电脑「设置」查看地址并复制配对码，在安卓端填写两项并点「保存连接」。");
        helpSection(body, "Android 当主机", "在同一 Wi-Fi 下开启「作为主机」，查看地址并复制配对码。Windows 在「设置」勾选「连接到 Android 主机」，或在另一台安卓设备填写这两项，然后保存。");
        helpSection(body, "Shizuku 后台同步", "安装 Shizuku。Android 10 用 USB 和电脑上的 ADB 启动。Android 11 及以上可在 Shizuku 里使用无线调试配对并启动。回到剪贴板，开启自动发送并授权 Shizuku。");
        helpLink(body, "查看 Shizuku 启动步骤", "https://shizuku.rikka.app/guide/setup/");
        helpSection(body, "Tailscale 公网连接", "让两端加入同一个 Tailscale 网络。电脑勾选「使用 Tailscale 监听」，安卓开启公网模式。把 Windows 设置中显示的 Tailscale 地址和原配对码填到安卓端，再保存连接。");
        helpSection(body, "内网映射连接", "电脑关闭「使用 Tailscale 监听」。同一台电脑上的映射工具可把公网 TCP 端口转发到 127.0.0.1:47832。安卓开启公网模式，填入映射的公网 IP 或域名及端口，再用原配对码保存。");
        helpLink(body, "查看 Tailscale 安装说明", "https://tailscale.com/download");
        LinearLayout panel = dialogBody("如何上手");
        add(panel, scroll, 0, Math.min(dp(360), getResources().getDisplayMetrics().heightPixels / 2));
        Dialog dialog = appDialog(panel);
        dialogActions(panel, dialog, "关闭", null, null);
        showDialog(dialog, panel);
    }

    private void helpSection(LinearLayout body, String title, String instructions) {
        add(body, Style.label(this, title, 16, Style.INK, true), 12, -2);
        TextView text = Style.label(this, instructions, 14, Style.MUTED, false);
        text.setLineSpacing(dp(4), 1);
        add(body, text, 5, -2);
    }

    private void helpLink(LinearLayout body, String title, String url) {
        add(body, Style.action(this, title, false, () -> openLink(url)), 8, dp(44));
    }

    private void openLink(String url) {
        try { startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(url))); }
        catch (android.content.ActivityNotFoundException error) {
            Toast.makeText(this, "无法打开浏览器", Toast.LENGTH_SHORT).show();
        }
    }

    private void showHistory() { showHistory(null); }

    private void showHistory(HistoryDialog.State saved) {
        SyncService service = SyncService.running;
        if (service == null) {
            Toast.makeText(this, "同步服务正在启动", Toast.LENGTH_SHORT).show();
            return;
        }
        HistoryDialog history = new HistoryDialog(this, service);
        refreshHistory = history::reload;
        Runnable current = refreshHistory;
        historyDialog = history;
        history.open(saved, () -> {
            if (refreshHistory == current) { refreshHistory = null; historyDialog = null; }
        });
    }

    TextView historyDateButton(String title, int index, LocalDate[] bounds, ZoneId zone, Runnable refresh) {
        TextView button = Style.action(this, title, false, () -> {});
        button.setPadding(dp(4), 0, dp(4), 0);
        button.setSingleLine(true);
        button.setOnClickListener(view -> {
            LocalDate other = bounds[1 - index];
            LocalDate selected = bounds[index];
            if (selected == null) selected = other == null ? LocalDate.now(zone) : other;
            DatePickerDialog picker = new DatePickerDialog(this, (widget, year, month, day) -> {
                LocalDate date = LocalDate.of(year, month + 1, day);
                bounds[index] = date;
                button.setText(date.toString());
                refresh.run();
            }, selected.getYear(), selected.getMonthValue() - 1, selected.getDayOfMonth());
            picker.setTitle(title);
            if (other != null) {
                long limit = other.atStartOfDay(zone).toInstant().toEpochMilli();
                if (index == 0) picker.getDatePicker().setMaxDate(limit);
                else picker.getDatePicker().setMinDate(limit);
            }
            track(picker);
            picker.show();
        });
        return button;
    }

    LinearLayout dialogBody(String title) {
        LinearLayout body = Style.column(this);
        body.setPadding(dp(16), dp(15), dp(16), dp(14));
        body.setBackground(Style.surface(this, Style.BACKGROUND, 22));
        body.setFocusableInTouchMode(true);
        TextView heading = Style.label(this, title, 20, Style.INK, true);
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(-1, -2);
        params.bottomMargin = dp(12);
        body.addView(heading, params);
        return body;
    }

    private Dialog appDialog(LinearLayout body) {
        return appDialog(body, null);
    }

    Dialog appDialog(LinearLayout body, Runnable close) {
        Dialog dialog = close == null ? new Dialog(this) : new Dialog(this) {
            @Override public void onBackPressed() { close.run(); }
        };
        dialog.requestWindowFeature(android.view.Window.FEATURE_NO_TITLE);
        dialog.setContentView(body);
        dialog.getWindow().setBackgroundDrawableResource(android.R.color.transparent);
        dialog.getWindow().setSoftInputMode(android.view.WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE |
                android.view.WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_HIDDEN);
        return dialog;
    }

    void showDialog(Dialog dialog, LinearLayout body) {
        track(dialog);
        dialog.show();
        int width = getResources().getDisplayMetrics().widthPixels;
        int padding = width < dp(360) ? dp(16) : dp(30);
        dialog.getWindow().setLayout(Math.min(dp(560), width - padding), -2);
        body.requestFocus();
    }

    private void dialogActions(LinearLayout body, Dialog dialog, String cancel, String confirm, Runnable action) {
        LinearLayout buttons = new LinearLayout(this);
        equal(buttons, Style.action(this, cancel, false, dialog::dismiss));
        if (confirm != null) {
            TextView positive = Style.action(this, confirm, true, action);
            if ("删除".equals(confirm)) positive.setBackground(Style.ripple(this, Style.DANGER, 12));
            equal(buttons, positive);
        }
        add(body, buttons, 12, dp(44));
    }

    void confirmHistoryDelete(SyncService service, java.util.List<String> keys) {
        LinearLayout body = dialogBody("删除所选 " + keys.size() + " 条记录？");
        add(body, Style.label(this, "删除会同步到其他设备。", 14, Style.MUTED, false), 0, -2);
        Dialog dialog = appDialog(body);
        dialogActions(body, dialog, "取消", "删除", () -> {
            service.deleteHistory(keys);
            dialog.dismiss();
        });
        showDialog(dialog, body);
    }

    void previewHistoryText(SyncService service, ClipHistory.Entry entry) {
        previewHistoryText(service, entry, entry.text, null);
    }

    private void previewHistoryText(SyncService service, ClipHistory.Entry entry, String textDraft,
            java.util.concurrent.CompletableFuture<String> savingDraft) {
        LinearLayout body = dialogBody("文字预览");
        EditText input = field("输入文字", entry.text);
        input.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_MULTI_LINE);
        input.setGravity(Gravity.TOP | Gravity.START);
        input.setBackground(Style.field(this, Style.WHITE));
        body.addView(input, new LinearLayout.LayoutParams(-1, dp(160), 1));
        LinearLayout actions = new LinearLayout(this);
        add(body, actions, 12, dp(44));

        class Editor {
            Dialog dialog;
            View save;
            boolean saving;

            void save() {
                if (saving) return;
                String text = input.getText().toString();
                if (text.isEmpty()) { input.setError("请输入文字"); return; }
                if (text.equals(entry.text)) { dialog.dismiss(); return; }
                if (text.getBytes(java.nio.charset.StandardCharsets.UTF_8).length > Wire.TEXT_LIMIT) {
                    input.setError("文字超过大小限制");
                    return;
                }
                java.util.concurrent.CompletableFuture<String> result = new java.util.concurrent.CompletableFuture<>();
                observe(result);
                service.editHistory(entry, text, result::complete);
            }

            void observe(java.util.concurrent.CompletableFuture<String> result) {
                pendingSave = result;
                saving = true;
                input.setEnabled(false);
                save.setEnabled(false);
                // Service completes on the main thread, including after a configuration change.
                result.thenAccept(error -> {
                    if (!dialog.isShowing() || pendingSave != result) return;
                    pendingSave = null;
                    if (error == null) { dialog.dismiss(); return; }
                    saving = false;
                    input.setEnabled(true);
                    save.setEnabled(true);
                    input.setError(error);
                });
            }

            void close() {
                if (saving) return;
                if (entry.text.contentEquals(input.getText())) { dialog.dismiss(); return; }
                LinearLayout prompt = dialogBody("保存更改");
                add(prompt, Style.label(MainActivity.this, "你编辑了这条信息，是否保存更改？",
                        14, Style.MUTED, false), 0, -2);
                Dialog confirmation = appDialog(prompt);
                LinearLayout buttons = new LinearLayout(MainActivity.this);
                equal(buttons, Style.action(MainActivity.this, "否", false, () -> {
                    confirmation.dismiss();
                    dialog.dismiss();
                }));
                equal(buttons, Style.action(MainActivity.this, "是", true, () -> {
                    confirmation.dismiss();
                    save();
                }));
                add(prompt, buttons, 12, dp(44));
                showDialog(confirmation, prompt);
            }
        }
        Editor editor = new Editor();
        editor.dialog = appDialog(body, editor::close);
        editor.dialog.setCanceledOnTouchOutside(false);
        trackDraft(editor.dialog, input, entry);
        equal(actions, Style.action(this, "关闭", false, editor::close));
        editor.save = Style.action(this, "保存", true, editor::save);
        equal(actions, editor.save);
        editor.save.setVisibility(View.GONE);
        input.addTextChangedListener(new android.text.TextWatcher() {
            @Override public void beforeTextChanged(CharSequence s, int start, int count, int after) { }
            @Override public void onTextChanged(CharSequence s, int start, int before, int count) {
                editor.save.setVisibility(entry.text.contentEquals(s) ? View.GONE : View.VISIBLE);
            }
            @Override public void afterTextChanged(android.text.Editable value) { }
        });
        if (!entry.text.equals(textDraft)) input.setText(textDraft);
        showDialog(editor.dialog, body);
        if (savingDraft != null) editor.observe(savingDraft);
    }

    private void refreshStatus() {
        SyncService service = SyncService.running;
        if (hostAddress != null && service != null && prefs.getBoolean(Prefs.HOST, false)) {
            hostAddress.setText(service.hostAddress());
            boolean ready = !service.hostPairingCode().isEmpty();
            hostCode.setEnabled(ready);
            hostCode.setAlpha(ready ? 1f : 0.5f);
        }
        if (status != null && service != null) {
            String value = service.status();
            if (!value.contentEquals(status.getText())) {
                status.setText(value);
                statusDot.setBackground(Style.surface(this, service.capturePeerConnected() ? 0xff129d76 : 0xffde9631, 4));
            }
        }
        if (auto == null || authorize == null) return;
        boolean ready = service != null && service.backgroundReady();
        auto.setText(ready ? "自动发送剪贴板" : "打开软件时自动发送剪贴板");
        authorize.setVisibility(auto.isChecked() && !ready ? View.VISIBLE : View.GONE);
    }

    private void requestBackgroundAccess() {
        if (BackgroundClipboard.granted()) {
            SyncService.start(this);
            Toast.makeText(this, "正在连接 Shizuku 服务", Toast.LENGTH_SHORT).show();
            return;
        }
        if (Shizuku.pingBinder()) {
            try {
                if (Shizuku.shouldShowRequestPermissionRationale())
                    Toast.makeText(this, "请在 Shizuku 的已授权应用中允许剪贴板", Toast.LENGTH_LONG).show();
                else Shizuku.requestPermission(34);
                return;
            } catch (RuntimeException ignored) { }
        }
        Toast.makeText(this, "请先安装并启动 Shizuku，再点此授权", Toast.LENGTH_LONG).show();
        Intent launch = getPackageManager().getLaunchIntentForPackage("moe.shizuku.privileged.api");
        if (launch != null) startActivity(launch);
    }

    private LinearLayout card(LinearLayout root, String title, String icon) {
        LinearLayout box = Style.column(this);
        box.setBackground(Style.outline(this, Style.WHITE, Style.LINE, 18));
        box.setPadding(dp(16), dp(16), dp(16), dp(16));
        TextView header = Style.label(this, title, 17, Style.INK, true);
        Style.icon(header, icon, Style.BLUE, 19);
        box.addView(header);
        boolean wide = root.getOrientation() == LinearLayout.HORIZONTAL;
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(wide ? 0 : -1, -2, wide ? 1 : 0);
        params.topMargin = dp(14);
        if (wide && root.getChildCount() > 0) params.leftMargin = dp(16);
        root.addView(box, params);
        return box;
    }

    private Switch toggle(LinearLayout root, String title, boolean checked) {
        Switch item = new Switch(this);
        item.setText(title);
        item.setTextSize(15);
        item.setTextColor(Style.INK);
        int[][] states = {new int[]{android.R.attr.state_checked}, new int[]{}};
        android.graphics.drawable.GradientDrawable thumb = Style.surface(this, Style.WHITE, 10);
        thumb.setSize(dp(18), dp(18));
        item.setThumbDrawable(new android.graphics.drawable.InsetDrawable(thumb, 0, dp(3), 0, dp(3)));
        item.setShowText(false);
        android.graphics.drawable.GradientDrawable track = Style.surface(this, Style.BLUE, 12);
        track.setSize(dp(42), dp(24));
        track.setPadding(dp(3), dp(3), dp(3), dp(3));
        item.setTrackDrawable(track);
        item.setThumbTintList(android.content.res.ColorStateList.valueOf(Style.WHITE));
        item.setTrackTintList(new android.content.res.ColorStateList(states, new int[]{Style.BLUE, 0xffacb9cc}));
        item.setSplitTrack(false);
        item.setSwitchMinWidth(dp(42));
        item.setSwitchPadding(dp(8));
        item.setMinHeight(dp(48));
        item.setChecked(checked);
        item.setGravity(Gravity.CENTER_VERTICAL);
        root.addView(item, new LinearLayout.LayoutParams(-1, -2));
        return item;
    }

    EditText field(String hint, String value) {
        EditText entry = new EditText(this);
        entry.setHint(hint);
        entry.setText(value);
        entry.setTextColor(Style.INK);
        entry.setHintTextColor(Style.MUTED);
        entry.setTextSize(15);
        entry.setPadding(dp(13), dp(8), dp(13), dp(8));
        entry.setBackground(Style.field(this, Style.BACKGROUND));
        return entry;
    }

    void equal(LinearLayout row, View child) {
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, -1, 1);
        if (row.getChildCount() > 0) lp.leftMargin = dp(8);
        row.addView(child, lp);
    }

    void add(LinearLayout parent, View child, int margin, int height) {
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-1, height);
        lp.topMargin = dp(margin);
        parent.addView(child, lp);
    }

    int dp(int value) { return Style.dp(this, value); }
}
