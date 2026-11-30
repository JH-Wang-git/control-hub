# ControlHub Android shell - manual build (aapt2 -> javac -> d8 -> zipalign -> apksigner), no Gradle.
# Usage: powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = "Stop"

$proj    = "D:\DSH\Software\control-hub-android"
$android = "D:\Software_AI\android"
$jdk     = "$android\jdk-21.0.13.1+2"
$sdk     = "$android\sdk"
$bt      = "$sdk\build-tools\34.0.0"
$androidJar = "$sdk\platforms\android-34\android.jar"

$build = "$proj\build"
$out   = "$proj\out"

# Version: keep in sync with versionCode / versionName in AndroidManifest.xml
$verCode = 3
$verName = "1.2"

# d8.bat / apksigner.bat need java on PATH
$env:JAVA_HOME = $jdk
$env:PATH = "$jdk\bin;$env:PATH"

Write-Host "== clean ==" -ForegroundColor Cyan
Remove-Item $build -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$build\classes", "$build\dex", "$out" | Out-Null

Write-Host "== aapt2 compile ==" -ForegroundColor Cyan
& "$bt\aapt2.exe" compile --dir "$proj\res" -o "$build\res.zip"
if ($LASTEXITCODE -ne 0) { throw "aapt2 compile failed" }

Write-Host "== aapt2 link ==" -ForegroundColor Cyan
& "$bt\aapt2.exe" link -o "$build\base.apk" -I $androidJar --manifest "$proj\AndroidManifest.xml" `
    -R "$build\res.zip" --auto-add-overlay `
    --min-sdk-version 26 --target-sdk-version 34 --version-code $verCode --version-name $verName
if ($LASTEXITCODE -ne 0) { throw "aapt2 link failed" }

Write-Host "== javac ==" -ForegroundColor Cyan
$srcs = Get-ChildItem "$proj\java" -Recurse -Filter *.java | ForEach-Object { $_.FullName }
# javac prints deprecation notes to stderr; with Stop preference that would throw.
$prev = $ErrorActionPreference
$ErrorActionPreference = "Continue"
& "$jdk\bin\javac.exe" -encoding UTF-8 -source 17 -target 17 -nowarn `
    -classpath $androidJar -d "$build\classes" $srcs 2>$null
$javacRc = $LASTEXITCODE
$ErrorActionPreference = $prev
if ($javacRc -ne 0) { throw "javac failed" }

Write-Host "== d8 ==" -ForegroundColor Cyan
$classes = Get-ChildItem "$build\classes" -Recurse -Filter *.class | ForEach-Object { $_.FullName }
& "$bt\d8.bat" --lib $androidJar --min-api 26 --output "$build\dex" $classes
if ($LASTEXITCODE -ne 0) { throw "d8 failed" }

Write-Host "== pack classes.dex ==" -ForegroundColor Cyan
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
if ($LASTEXITCODE -ne 0) { throw "pack dex failed" }

Write-Host "== zipalign ==" -ForegroundColor Cyan
& "$bt\zipalign.exe" -f 4 "$build\with_dex.apk" "$build\aligned.apk"
if ($LASTEXITCODE -ne 0) { throw "zipalign failed" }

Write-Host "== sign ==" -ForegroundColor Cyan
$ks = "$proj\debug.keystore"
if (-not (Test-Path $ks)) {
    & "$jdk\bin\keytool.exe" -genkeypair -keystore $ks -storepass android -alias androiddebugkey `
        -keypass android -dname "CN=Android Debug,O=Android,C=US" -keyalg RSA -keysize 2048 -validity 10000
    if ($LASTEXITCODE -ne 0) { throw "keytool failed" }
}
$apk = "$out\ControlHub-Android-$verName.apk"
& "$bt\apksigner.bat" sign --ks $ks --ks-pass pass:android --key-pass pass:android `
    --min-sdk-version 26 --out $apk "$build\aligned.apk"
if ($LASTEXITCODE -ne 0) { throw "apksigner failed" }

& "$bt\apksigner.bat" verify --print-certs $apk | Select-Object -First 4
Write-Host "== output ==" -ForegroundColor Green
Get-Item $apk | Select-Object FullName, Length, LastWriteTime | Format-List
