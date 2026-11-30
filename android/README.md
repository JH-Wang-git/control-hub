# ControlHub Android 壳（v1.0）

把现有的 ControlHub 手机网页包成一个横屏全屏 App，并加一个可拖动的悬浮锁屏按钮。
**电脑端（`D:\DSH\Software\control-hub`）没有任何改动**，手机端仍然访问同一个 8080 网页。

## 产物

`out\ControlHub-Android-1.0.apk`（约 89 KB，v2+v3 签名，minSdk 26 / targetSdk 34）

## 行为

| 项 | 做法 |
|---|---|
| 横屏 | `screenOrientation="sensorLandscape"`（左右两个横屏方向都行） |
| 隐藏状态栏 | `SYSTEM_UI_FLAG_IMMERSIVE_STICKY` 全家桶（状态栏 + 导航栏都隐藏，边缘上滑可临时唤出） |
| 不熄屏 | `FLAG_KEEP_SCREEN_ON` |
| 页面 | 全屏 `WebView`，加载 `http://192.168.2.5:8080/?t=p5n594`，可在设置里改 |
| 悬浮锁屏按钮 | 三层同心圆环，内 60% / 中 40% / 外 20% 白色，整体约 10mm；可拖动；**轻点锁屏**、**长按 0.6 秒开设置** |
| 锁屏方式 | 先试 root（`su -c "input keyevent 26"`，依次试 `su`、`/system/bin/su`、`/system/xbin/su`、`/sbin/su`）；root 不可用则回落到设备管理员 `DevicePolicyManager.lockNow()` |
| 明文 HTTP | `android:usesCleartextTraffic="true"`（否则 Android 9+ 连不上 http://…:8080） |
| 返回键 | WebView 能后退就后退，否则退出 |

## 构建

工具链（已装在 `D:\Software_AI\android`，不进系统 PATH）：

- JDK 21（Temurin）：`D:\Software_AI\android\jdk-21.0.13.1+2`
- Android SDK：`D:\Software_AI\android\sdk`（platform-tools、platforms;android-34、build-tools;34.0.0）

手工流水线（不依赖 Gradle，构建脚本是 `build.ps1`）：

```
aapt2 compile --dir res -o build\res.zip
aapt2 link   -o build\base.apk -I android.jar --manifest AndroidManifest.xml -R build\res.zip \
             --min-sdk-version 26 --target-sdk-version 34 --version-code 1 --version-name 1.0
javac -source 17 -target 17 -classpath android.jar -d build\classes java\**\*.java
d8    --lib android.jar --min-api 26 --output build\dex build\classes（先打成 jar）
（python zipfile 把 classes.dex 塞进 base.apk）
zipalign -f 4 …   apksigner sign --ks debug.keystore …
```

重跑一次：

```powershell
$env:JAVA_HOME="D:\Software_AI\android\jdk-21.0.13.1+2"
powershell -ExecutionPolicy Bypass -File D:\DSH\Software\control-hub-android\build.ps1
```

签名用的是自动生成的 `debug.keystore`（口令 `android`，alias `androiddebugkey`）。
**换签名会导致无法覆盖安装**，要长期用就保留这个 keystore。

## 坑（已经踩过，改代码时注意）

- `d8` 在「字段初始化器里的匿名内部类」上会抛 `NullPointerException: Cannot invoke "String.length()" because "<parameter1>" is null`
  （R8 读 `EnclosingMethod` 时方法名为空）。`LockButtonView.longPress` 因此写成 lambda、并且在构造函数里赋值。
- 实例字段初始化器里引用**后面才声明**的字段 → `javac` 报「非法的前向引用」。
- 本机 `curl.exe` / `Invoke-WebRequest` 的 schannel 拿不到凭证（`SEC_E_NO_CREDENTIALS`），下载要用 Python `urllib`。

## 已知限制

- 只在设计层面验证过（编译、签名、manifest、dex 内容），**没有在真机上跑过**——没有连接设备、也没装模拟器。
- MIUI 可能在「省电策略」里限制后台；这个 App 是前台应用，一般不受影响，但锁屏后回到前台的速度取决于系统。
- 锁定屏幕依赖 root 或设备管理员二选一；两者都没配好时会弹系统对话框提示授权。
