<#
  ControlHub 完整性标签修复（需要管理员）。

  现象：重新发布后，用「计划任务 / 管理员身份」启动，令牌变了、配置变成 app\config\config.json。
  原因：D:\DSH 这一层带了 Low Mandatory Level（完整性标签），
        发布到 app\ 的 ControlHub.exe 继承了 Low；
        Windows 对 Low 标签的可执行文件会把进程压到 Low IL，
        于是写不进默认（Medium）的 ..\config，只能落到自己旁边的 app\config，生成新令牌。
  修复：给 exe 打 Medium 标签（icacls /setintegritylevel Medium）。
        以后每次重新发布 app\ControlHub.exe 后都要再跑一次本脚本。

  用法（管理员 PowerShell）：
    & D:\DSH\Software\control-hub\tools\fix-integrity.ps1
#>
param([string]$Exe = (Join-Path $PSScriptRoot '..\app\ControlHub.exe'))

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
$isAdmin = ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host '需要管理员权限，正在请求 UAC…'
    Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File',"`"$PSCommandPath`""
    exit
}

if (-not (Test-Path -LiteralPath $Exe)) { Write-Host "找不到 $Exe"; exit 1 }
$exe = (Resolve-Path -LiteralPath $Exe).Path
& icacls.exe $exe /setintegritylevel Medium | Out-Null
$label = (icacls.exe $exe | Select-String 'Mandatory').Line
if ($label) { Write-Host "已设置：$($label.Trim())" } else { Write-Host '未检测到完整性标签（无标签即默认 Medium，也可用）' }
Write-Host "完成。重启 ControlHub 后生效：$exe"
