package com.jhwang.controlhub;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.os.Handler;
import android.os.Looper;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewConfiguration;

/**
 * 悬浮锁屏按钮：三层同心圆环（内 60% / 中 40% / 外 20% 不透明度），
 * 可拖动位置；轻点锁屏；长按 0.6 秒打开设置。
 */
public class LockButtonView extends View {

    public interface Listener {
        void onLock();
        void onSettings();
    }

    private static final int[] ALPHA = {60, 40, 20};          // 内 → 外，百分比
    private static final float[] RADIUS = {0.46f, 0.70f, 0.92f}; // 相对半径（0..1 为半宽）

    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Runnable longPress;

    private Listener listener;
    private float downRawX, downRawY, startX, startY;
    private boolean dragging, longFired;
    private final int slop;

    public LockButtonView(Context c) {
        super(c);
        paint.setStyle(Paint.Style.STROKE);
        paint.setColor(Color.WHITE);
        paint.setStrokeCap(Paint.Cap.ROUND);
        slop = ViewConfiguration.get(c).getScaledTouchSlop();
        setClickable(true);
        longPress = () -> {
            if (dragging) return;
            longFired = true;
            if (listener != null) listener.onSettings();
        };
    }

    public void setListener(Listener l) { listener = l; }

    @Override protected void onDraw(Canvas canvas) {
        float w = getWidth(), h = getHeight();
        float cx = w / 2f, cy = h / 2f;
        float unit = Math.min(w, h) / 2f;
        float stroke = Math.max(2f, Math.min(w, h) * 0.045f);
        paint.setStrokeWidth(stroke);
        for (int i = 0; i < 3; i++) {
            paint.setAlpha(Math.round(255f * ALPHA[i] / 100f));
            canvas.drawCircle(cx, cy, unit * RADIUS[i], paint);
        }
    }

    @Override public boolean onTouchEvent(MotionEvent e) {
        switch (e.getActionMasked()) {
            case MotionEvent.ACTION_DOWN:
                downRawX = e.getRawX(); downRawY = e.getRawY();
                startX = getX(); startY = getY();
                dragging = false; longFired = false;
                handler.postDelayed(longPress, 600);
                setAlpha(0.75f);
                return true;

            case MotionEvent.ACTION_MOVE: {
                float dx = e.getRawX() - downRawX, dy = e.getRawY() - downRawY;
                if (!dragging && (Math.abs(dx) > slop || Math.abs(dy) > slop)) {
                    dragging = true;
                    handler.removeCallbacks(longPress);
                }
                if (dragging) {
                    setX(startX + dx);
                    setY(startY + dy);
                    clampIntoParent();
                }
                return true;
            }

            case MotionEvent.ACTION_UP:
            case MotionEvent.ACTION_CANCEL:
                handler.removeCallbacks(longPress);
                setAlpha(1f);
                if (dragging) { dragging = false; return true; }
                if (!longFired && e.getActionMasked() == MotionEvent.ACTION_UP && listener != null) {
                    listener.onLock();
                }
                return true;
        }
        return super.onTouchEvent(e);
    }

    private void clampIntoParent() {
        if (!(getParent() instanceof View)) return;
        View p = (View) getParent();
        float maxX = p.getWidth() - getWidth(), maxY = p.getHeight() - getHeight();
        if (getX() < 0) setX(0);
        if (getY() < 0) setY(0);
        if (getX() > maxX) setX(maxX);
        if (getY() > maxY) setY(maxY);
    }

    @Override protected void onDetachedFromWindow() {
        handler.removeCallbacks(longPress);
        super.onDetachedFromWindow();
    }
}
