package com.jhwang.controlhub;

import android.app.admin.DeviceAdminReceiver;
import android.content.Context;
import android.content.Intent;

/** 只为拿到 lockNow() 的权限；激活时系统会弹一次确认。 */
public class LockAdminReceiver extends DeviceAdminReceiver {
    @Override public void onEnabled(Context context, Intent intent) { }
    @Override public void onDisabled(Context context, Intent intent) { }
}
