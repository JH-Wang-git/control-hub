# ControlHub Android 澹?鈥斺€?鎵嬪伐鏋勫缓锛坅apt2 鈫?javac 鈫?d8 鈫?zipalign 鈫?apksigner锛夛紝涓嶄緷璧?Gradle
# 鐢ㄦ硶锛?powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = "Stop"

$proj   = "D:\DSH\Software\control-hub-android"
$android = "D:\Software_AI\android"
$jdk    = "$android\jdk-21.0.13.1+2"
$sdk    = "$android\sdk"
$bt     = "$sdk\build-tools\34.0.0"
$androidJar = "$sdk\platforms\android-34\android.jar"

$build  = "$proj\build"
$out    = "$proj\out"

# d8.bat / apksigner.bat 闇€瑕佽兘璺?java锛氭妸 JDK 鏀惧埌 PATH 鏈€鍓嶉潰锛岄伩鍏嶄緷璧栫郴缁熺幆澧?$env:JAVA_HOME = $jdk
$env:PATH = "$jdk\bin;$env:PATH"

Write-Host "== 娓呯悊 ==" -ForegroundColor Cyan
Remove-Item $build -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$build\classes","$build\dex","$out" | Out-Null

Write-Host "== aapt2 compile 璧勬簮 ==" -ForegroundColor Cyan
& "$bt\aapt2.exe" compile --dir "$proj\res" -o "$build\res.zip"
if ($LASTEXITCODE -ne 0) { throw "aapt2 compile 澶辫触" }

Write-Host "== aapt2 link ==" -ForegroundColor Cyan
& "$bt\aapt2.exe" link -o "$build\base.apk" -I $androidJar --manifest "$proj\AndroidManifest.xml" `
    -R "$build\res.zip" --auto-add-overlay `
    --min-sdk-version 26 --target-sdk-version 34 --version-code 2 --version-name "1.1"
if ($LASTEXITCODE -ne 0) { throw "aapt2 link 澶辫触" }

Write-Host "== javac ==" -ForegroundColor Cyan
$srcs = Get-ChildItem "$proj\java" -Recurse -Filter *.java | ForEach-Object { $_.FullName }
# javac 浼氬線 stderr 鎵撱€屼娇鐢ㄤ簡杩囨椂鐨?API銆嶈繖绫绘敞璁帮紝PowerShell 鍦?Stop 妯″紡涓嬩細鎶婂畠褰撳紓甯革紱
# 杩欓噷涓存椂鏀惧锛屾敼鐢?$LASTEXITCODE 鍒ゆ垚璐ャ€?$prev = $ErrorActionPreference
$ErrorActionPreference = "Continue"
& "$jdk\bin\javac.exe" -encoding UTF-8 -source 17 -target 17 -nowarn `
    -classpath $androidJar -d "$build\classes" $srcs 2>$null
$javacRc = $LASTEXITCODE
$ErrorActionPreference = $prev
if ($javacRc -ne 0) { throw "javac 澶辫触" }

Write-Host "== d8 dex ==" -ForegroundColor Cyan
$classes = Get-ChildItem "$build\classes" -Recurse -Filter *.class | ForEach-Object { $_.FullName }
& "$bt\d8.bat" --lib $androidJar --min-api 26 --output "$build\dex" $classes
if ($LASTEXITCODE -ne 0) { throw "d8 澶辫触" }

Write-Host "== 鎶?classes.dex 濉炶繘 apk ==" -ForegroundColor Cyan
$py = "C:\Users\82084\.dsh\dsh-runtimes\dsh-next-primary-runtime\dependencies\python\python.exe"
$zipPy = @"
import zipfile, shutil, os
src = r'$build\base.apk'
dst = r'$build\with_dex.apk'
shutil.copyfile(src, dst)
with zipfile.ZipFile(dst, 'a', zipfile.ZIP_DEFLATED) as z:
    z.write(r'$build\dex\classes.dex', 'classes.dex')
print('ok', os.path.getsize(dst))
"@
Set-Content -Path "$build\zip_dex.py" -Value $zipPy -Encoding UTF8
& $py "$build\zip_dex.py"
if ($LASTEXITCODE -ne 0) { throw "鎵撳寘 dex 澶辫触" }

Write-Host "== zipalign ==" -ForegroundColor Cyan
& "$bt\zipalign.exe" -f 4 "$build\with_dex.apk" "$build\aligned.apk"
if ($LASTEXITCODE -ne 0) { throw "zipalign 澶辫触" }

Write-Host "== 绛惧悕 ==" -ForegroundColor Cyan
$ks = "$proj\debug.keystore"
if (-not (Test-Path $ks)) {
    & "$jdk\bin\keytool.exe" -genkeypair -keystore $ks -storepass android -alias androiddebugkey `
        -keypass android -dname "CN=Android Debug,O=Android,C=US" -keyalg RSA -keysize 2048 -validity 10000
    if ($LASTEXITCODE -ne 0) { throw "鐢熸垚 keystore 澶辫触" }
}
$apk = "$out\ControlHub-Android-1.1.apk"
& "$bt\apksigner.bat" sign --ks $ks --ks-pass pass:android --key-pass pass:android `
    --min-sdk-version 26 --out $apk "$build\aligned.apk"
if ($LASTEXITCODE -ne 0) { throw "apksigner 澶辫触" }

& "$bt\apksigner.bat" verify --print-certs $apk | Select-Object -First 4
Write-Host "== 浜х墿 ==" -ForegroundColor Green
Get-Item $apk | Select-Object FullName, Length, LastWriteTime | Format-List
