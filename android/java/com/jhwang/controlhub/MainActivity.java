package com.jhwang.controlhub;

import android.app.Activity;
import android.app.AlertDialog;
import android.app.admin.DevicePolicyManager;
import android.content.BroadcastReceiver;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.SharedPreferences;
import android.content.pm.ActivityInfo;
import android.graphics.Color;
import android.os.BatteryManager;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.text.InputType;
import android.util.DisplayMetrics;
import android.view.View;
import android.view.WindowManager;
import android.view.inputmethod.EditorInfo;
import android.webkit.JavascriptInterface;
import android.webkit.WebChromeClient;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

public class MainActivity extends Activity implements LockButtonView.Listener {

    private static final String PREFS = "controlhub";
    private static final String K_URL = "url";
    private static final String K_ROOT = "use_root";
    private static final String K_BATTERY = "battery_threshold";
    private static final String DEFAULT_URL = "http://192.168.2.5:8080/?t=p5n594";

    private final Handler ui = new Handler(Looper.getMainLooper());
    private WebView web;
    private LockButtonView lock;
    private FrameLayout root;
    private SharedPreferences prefs;
    private boolean pendingAdminLock;

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        prefs = getSharedPreferences(PREFS, MODE_PRIVATE);
        registerScreenReceiver();

        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        getWindow().setFlags(WindowManager.LayoutParams.FLAG_FULLSCREEN,
                WindowManager.LayoutParams.FLAG_FULLSCREEN);
        // 全面屏（挖孔/刘海）机型：允许画面画进摄像头那一侧，否则横屏时左边会留一条黑边
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            WindowManager.LayoutParams cut = getWindow().getAttributes();
            cut.layoutInDisplayCutoutMode =
                    WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES;
            getWindow().setAttributes(cut);
        }
        hideSystemBars();
        setRequestedOrientation(ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE);

        root = new FrameLayout(this);
        root.setBackgroundColor(Color.BLACK);

        web = new WebView(this);
        web.setBackgroundColor(Color.BLACK);
        WebSettings s = web.getSettings();
        s.setJavaScriptEnabled(true);
        s.setDomStorageEnabled(true);
        s.setDatabaseEnabled(true);
        s.setMediaPlaybackRequiresUserGesture(false);
        s.setCacheMode(WebSettings.LOAD_DEFAULT);
        s.setUseWideViewPort(false);
        web.setWebViewClient(new WebViewClient());
        web.setWebChromeClient(new WebChromeClient());
        web.addJavascriptInterface(new NativeBridge(this), "ControlHubNative");
        root.addView(web, new FrameLayout.LayoutParams(-1, -1));

        int size = mmToPx(10f);
        lock = new LockButtonView(this);
        lock.setListener(this);
        FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(size, size);
        root.addView(lock, lp);
        lock.post(() -> {
            // 初始位置：右侧偏下，避开常见按钮区
            lock.setX(root.getWidth() - size - dp(12));
            lock.setY(root.getHeight() * 0.62f);
        });

        setContentView(root);

        String url = prefs.getString(K_URL, null);
        if (url == null || url.trim().isEmpty()) {
            web.loadUrl(DEFAULT_URL);
            ui.postDelayed(this::showSettings, 400);
        } else {
            web.loadUrl(url);
        }
    }

    @Override public void onWindowFocusChanged(boolean hasFocus) {
        super.onWindowFocusChanged(hasFocus);
        if (hasFocus) hideSystemBars();
    }

    // ---- 亮屏后强制刷新 ----
    // 息屏时 WebView 会被系统挂起，亮屏解锁后才开始连 WS、拉数据，看起来就是"从锁屏开始加载"。
    // 这里监听亮屏广播（只能动态注册），一亮屏就 reload，解锁时页面已经是热的。
    private BroadcastReceiver screenReceiver;
    private long lastReloadAt;
    private boolean wasPaused;

    /** 亮屏广播的接收器：单独写成一个静态嵌套类，避免 d8 处理匿名类时崩溃。 */
    private static final class ScreenOnReceiver extends BroadcastReceiver {
        private final MainActivity activity;
        ScreenOnReceiver(MainActivity activity) { this.activity = activity; }
        @Override public void onReceive(Context context, Intent intent) {
            if (Intent.ACTION_SCREEN_ON.equals(intent.getAction())) activity.reloadPage("亮屏");
        }
    }

    private void registerScreenReceiver() {
        if (screenReceiver != null) return;
        screenReceiver = new ScreenOnReceiver(this);
        registerReceiver(screenReceiver, new IntentFilter(Intent.ACTION_SCREEN_ON));
    }

    private void unregisterScreenReceiver() {
        if (screenReceiver == null) return;
        try { unregisterReceiver(screenReceiver); } catch (Exception ignored) { }
        screenReceiver = null;
    }

    /** 刷新网页：3 秒内只刷一次，免得亮屏和解锁两个回调叠在一起连刷。 */
    void reloadPage(String why) {
        if (web == null) return;
        long now = System.currentTimeMillis();
        if (now - lastReloadAt < 3000) return;
        lastReloadAt = now;
        try { web.reload(); } catch (Exception ignored) { }
    }

    @Override protected void onResume() {
        super.onResume();
        hideSystemBars();
        if (wasPaused) {           // 从息屏/后台回来：补一次刷新（有的机型不发 SCREEN_ON）
            wasPaused = false;
            reloadPage("回到前台");
        }
        if (pendingAdminLock) {
            pendingAdminLock = false;
            DevicePolicyManager dpm = (DevicePolicyManager) getSystemService(DEVICE_POLICY_SERVICE);
            ComponentName cn = new ComponentName(this, LockAdminReceiver.class);
            if (dpm != null && dpm.isAdminActive(cn)) dpm.lockNow();
        }
    }

    @Override protected void onPause() {
        wasPaused = true;
        super.onPause();
    }

    @Override protected void onDestroy() {
        unregisterScreenReceiver();
        super.onDestroy();
    }

    @Override public void onBackPressed() {
        if (web != null && web.canGoBack()) web.goBack();
        else super.onBackPressed();
    }

    private void hideSystemBars() {
        View d = getWindow().getDecorView();
        d.setSystemUiVisibility(View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
                | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                | View.SYSTEM_UI_FLAG_FULLSCREEN
                | View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY);
    }

    private int dp(float v) {
        return Math.round(v * getResources().getDisplayMetrics().density);
    }

    /** 10mm 换算成像素：优先用屏幕物理 dpi，拿不到就退回 densityDpi。 */
    private int mmToPx(float mm) {
        DisplayMetrics dm = getResources().getDisplayMetrics();
        float dpi = dm.xdpi > 0 ? dm.xdpi : dm.densityDpi;
        int px = Math.round(mm / 25.4f * dpi);
        return Math.max(px, dp(28));
    }

    // ---- 锁屏 ----

    @Override public void onLock() {
        if (prefs.getBoolean(K_ROOT, true)) {
            new Thread(() -> {
                boolean ok = rootLock();
                if (!ok) ui.post(this::adminLock);
            }).start();
        } else {
            adminLock();
        }
    }

    private boolean rootLock() {
        // Magisk / SuperSU 的 su 位置不统一，逐个试；都没授权就返回 false 交给设备管理员
        String[][] cmd = {
                {"su", "-c", "input keyevent 26"},
                {"/system/bin/su", "-c", "input keyevent 26"},
                {"/system/xbin/su", "-c", "input keyevent 26"},
                {"/sbin/su", "-c", "input keyevent 26"},
        };
        for (String[] c : cmd) {
            try {
                Process p = Runtime.getRuntime().exec(c);
                if (p.waitFor() == 0) return true;
            } catch (Exception ignored) {
            }
        }
        return false;
    }

    private void adminLock() {
        DevicePolicyManager dpm = (DevicePolicyManager) getSystemService(DEVICE_POLICY_SERVICE);
        ComponentName cn = new ComponentName(this, LockAdminReceiver.class);
        if (dpm == null) { toast("这台设备不支持设备管理员锁屏"); return; }
        if (dpm.isAdminActive(cn)) {
            dpm.lockNow();
            return;
        }
        pendingAdminLock = true;
        toast("请允许 ControlHub 成为设备管理员，之后即可一键锁屏");
        Intent i = new Intent(DevicePolicyManager.ACTION_ADD_DEVICE_ADMIN);
        i.putExtra(DevicePolicyManager.EXTRA_DEVICE_ADMIN, cn);
        i.putExtra(DevicePolicyManager.EXTRA_ADD_EXPLANATION, "悬浮按钮需要它来执行锁屏");
        startActivity(i);
    }

    // ---- 设置 ----

    @Override public void onSettings() { showSettings(); }

    private void showSettings() {
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        int pad = dp(16);
        box.setPadding(pad, pad, pad, pad);

        EditText url = new EditText(this);
        url.setInputType(InputType.TYPE_TEXT_VARIATION_URI);
        url.setHint("http://192.168.2.5:8080/?t=p5n594");
        url.setText(prefs.getString(K_URL, DEFAULT_URL));
        url.setSingleLine(true);
        url.setImeOptions(EditorInfo.IME_ACTION_DONE);
        box.addView(url);

        CheckBox useRoot = new CheckBox(this);
        useRoot.setText("优先用 root 锁屏（失败时自动用设备管理员）");
        useRoot.setChecked(prefs.getBoolean(K_ROOT, true));
        box.addView(useRoot);

        TextView batLabel = new TextView(this);
        batLabel.setText("手机电量低于该值时，电脑弹通知（%）");
        batLabel.setPadding(0, dp(12), 0, dp(2));
        box.addView(batLabel);

        EditText bat = new EditText(this);
        bat.setInputType(InputType.TYPE_CLASS_NUMBER);
        bat.setSingleLine(true);
        bat.setHint("30");
        bat.setText(String.valueOf(prefs.getInt(K_BATTERY, 30)));
        box.addView(bat);

        new AlertDialog.Builder(this)
                .setTitle("服务器地址")
                .setView(box)
                .setPositiveButton("保存并加载", (d, w) -> {
                    String v = url.getText().toString().trim();
                    if (v.isEmpty()) v = DEFAULT_URL;
                    int th = 30;
                    try {
                        th = Integer.parseInt(bat.getText().toString().trim());
                    } catch (Exception ignored) { }
                    if (th < 1) th = 1;
                    if (th > 100) th = 100;
                    prefs.edit()
                            .putString(K_URL, v)
                            .putBoolean(K_ROOT, useRoot.isChecked())
                            .putInt(K_BATTERY, th)
                            .apply();
                    web.loadUrl(v);
                })
                .setNegativeButton("取消", null)
                .setNeutralButton("立即刷新", (d, w) -> {
                    lastReloadAt = 0;          // 手动刷新不受 3 秒节流限制
                    reloadPage("手动");
                })
                .show();
    }

    private void toast(String s) { Toast.makeText(this, s, Toast.LENGTH_SHORT).show(); }

    // ---- 给网页用的桥：电量 + 阈值（网页每次连上电脑时读一次） ----
    // 注意：d8（R8 8.2.2）解析「非静态内部类 + JavascriptInterface」会抛
    // NullPointerException，"<parameter1>" is null。改成静态嵌套类就绕开了。
    public static class NativeBridge {

        private final MainActivity act;

        NativeBridge(MainActivity act) { this.act = act; }

        @JavascriptInterface public int batteryLevel() {
            try {
                BatteryManager bm = (BatteryManager) act.getSystemService(BATTERY_SERVICE);
                if (bm != null) {
                    int p = bm.getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY);
                    if (p >= 0 && p <= 100) return p;
                }
            } catch (Exception ignored) { }
            try {
                Intent it = act.registerReceiver(null, new IntentFilter(Intent.ACTION_BATTERY_CHANGED));
                if (it != null) {
                    int lvl = it.getIntExtra(BatteryManager.EXTRA_LEVEL, -1);
                    int scale = it.getIntExtra(BatteryManager.EXTRA_SCALE, 100);
                    if (lvl >= 0 && scale > 0) return Math.round(lvl * 100f / scale);
                }
            } catch (Exception ignored) { }
            return -1;
        }

        @JavascriptInterface public boolean batteryCharging() {
            try {
                Intent it = act.registerReceiver(null, new IntentFilter(Intent.ACTION_BATTERY_CHANGED));
                if (it != null) {
                    int st = it.getIntExtra(BatteryManager.EXTRA_STATUS, -1);
                    return st == BatteryManager.BATTERY_STATUS_CHARGING
                            || st == BatteryManager.BATTERY_STATUS_FULL;
                }
            } catch (Exception ignored) { }
            return false;
        }

        @JavascriptInterface public int batteryThreshold() {
            return act.batteryThreshold();
        }
    }

    /** 供 LockButtonView 之外的地方读取当前阈值（目前只有桥在用）。 */
    int batteryThreshold() { return prefs.getInt(K_BATTERY, 30); }
}
