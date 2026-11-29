# 3) Yayımlanmış programdan (release\SilkroadRStudio.exe) tek dosyalık kurulum programı üretir: release\SilkroadRStudio-Kurulum-<sürüm>.exe
# Kurulum programı kullanıcı klasörüne kurar (yönetici izni gerekmez), kısayol koyar, Windows'a kaldırma kaydı yazar.
# Örnek: .\tools\3-kurulum-uret.ps1            (önce 2-yayin-hazirla.ps1 ile release\SilkroadRStudio.exe üretilmiş olmalı)
#        .\tools\3-kurulum-uret.ps1 -Exe test-build\SilkroadRStudio-test70.exe
param(
    [string]$Exe = '',
    [string]$Out = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
if (-not $Exe) { $Exe = Join-Path $root 'release\SilkroadRStudio.exe' }
if (-not (Test-Path -LiteralPath $Exe)) { throw "Program dosyası yok: $Exe (önce tools\2-yayin-hazirla.ps1)" }
$version = (Get-Item -LiteralPath $Exe).VersionInfo.FileVersion
if ($version -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw "Program sürümü okunamadı: $version" }
if (-not $Out) { $Out = Join-Path $root "release\SilkroadRStudio-Kurulum-$version.exe" }
$work = Join-Path $root 'build\installer'
New-Item -ItemType Directory -Force $work | Out-Null
[IO.File]::WriteAllText((Join-Path $work 'version.txt'), $version, (New-Object Text.UTF8Encoding($false)))
$asm = @"
using System.Reflection;
[assembly: AssemblyTitle("Silkroad R Studio Kurulum")]
[assembly: AssemblyProduct("Silkroad R Studio")]
[assembly: AssemblyCompany("Silkroad R Studio")]
[assembly: AssemblyVersion("$version")]
[assembly: AssemblyFileVersion("$version")]
"@
[IO.File]::WriteAllText((Join-Path $work 'AssemblyInfo.g.cs'), $asm, (New-Object Text.UTF8Encoding($true)))
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319/csc.exe'
New-Item -ItemType Directory -Force (Split-Path -Parent $Out) | Out-Null
& $compiler /nologo /target:winexe /platform:x86 /optimize+ /utf8output "/out:$Out" '/win32icon:assets/SilkroadRStudio.ico' `
    "/resource:$Exe,app.exe" "/resource:$work\version.txt,version.txt" `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll `
    installer\Setup.cs "$work\AssemblyInfo.g.cs"
if ($LASTEXITCODE -ne 0) { throw 'Kurulum programı derlenemedi.' }
$item = Get-Item -LiteralPath $Out
Write-Output ("Hazır: {0} ({1:N1} MB, program sürümü {2})" -f $item.FullName, ($item.Length / 1MB), $version)
