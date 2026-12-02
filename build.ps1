# Builds VoiceWakeWidget with the C# compiler built into Windows and installs to %LOCALAPPDATA%\VoiceWakeWidget.
# Automatically downloads sherpa-onnx v2.0.3 Windows x64 runtime and 3.3M KWS model into deps\ if missing.
param([switch]$NoInstall, [switch]$Snapshot)
$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot
$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fw 'csc.exe'
$dest = Join-Path $env:LOCALAPPDATA 'VoiceWakeWidget'
$out = Join-Path $src 'bin'
$outModel = Join-Path $out 'model'
$destModel = Join-Path $dest 'model'
$dl = Join-Path $src 'deps'
New-Item -ItemType Directory -Force $out, $outModel, $dest, $destModel, $dl | Out-Null

# Download sherpa-onnx runtime DLLs if missing
$libDir = Get-ChildItem "$dl\sherpa-onnx-v2.0.3-*" -Directory -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $libDir) {
    $dllTar = Join-Path $dl 'sherpa-lib.tar.bz2'
    Write-Host 'Downloading sherpa-onnx v2.0.3 Windows x64 runtime...'
    curl.exe -sSL 'https://github.com/k2-fsa/sherpa-onnx/releases/download/v2.0.3/sherpa-onnx-v2.0.3-win-x64-shared-MT-MinSizeRel-no-tts-lib.tar.bz2' -o $dllTar
    tar.exe -xjf $dllTar -C $dl
    $libDir = Get-ChildItem "$dl\sherpa-onnx-v2.0.3-*" -Directory | Select-Object -First 1
}

# Download 3.3M gigaspeech KWS model if missing
$kwsDir = Join-Path $dl 'sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01'
if (-not (Test-Path $kwsDir)) {
    $kwsTar = Join-Path $dl 'kws-std.tar.bz2'
    Write-Host 'Downloading sherpa-onnx 3.3M KWS model...'
    curl.exe -sSL 'https://github.com/k2-fsa/sherpa-onnx/releases/download/kws-models/sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01.tar.bz2' -o $kwsTar
    tar.exe -xjf $kwsTar -C $dl
}

$refs = @(
    'WPF\PresentationFramework.dll',
    'WPF\PresentationCore.dll',
    'WPF\WindowsBase.dll',
    'WPF\UIAutomationClient.dll',
    'WPF\UIAutomationTypes.dll',
    'System.Xaml.dll',
    'System.Web.Extensions.dll'
) | ForEach-Object { "/r:$fw\$_" }

$version = (Get-Content "$src\VERSION").Trim()
Set-Content "$out\AppInfo.g.cs" "namespace Bwui { public static class AppInfo { public const string Version = `"$version`"; } }" -Encoding utf8
$files = @(
    "$src\Widget.cs",
    "$src\WakeEngine.cs",
    "$src\AudioGuard.cs",
    "$src\VoiceLauncher.cs",
    "$out\AppInfo.g.cs"
) + @(Get-ChildItem "$src\BWUI\*.cs" | ForEach-Object { $_.FullName })

& $csc /nologo /platform:x64 /codepage:65001 /optimize+ /target:winexe "/win32manifest:$src\BWUI\bwui.manifest" "/out:$out\VoiceWakeWidget.exe" @refs @files
if ($LASTEXITCODE) { throw 'VoiceWakeWidget build failed' }

Copy-Item (Join-Path $libDir.FullName 'lib\sherpa-onnx-c-api.dll'), (Join-Path $libDir.FullName 'lib\onnxruntime.dll') $out -Force
Copy-Item (Join-Path $kwsDir 'encoder-epoch-12-avg-2-chunk-16-left-64.int8.onnx'),
          (Join-Path $kwsDir 'decoder-epoch-12-avg-2-chunk-16-left-64.onnx'),
          (Join-Path $kwsDir 'joiner-epoch-12-avg-2-chunk-16-left-64.int8.onnx'),
          (Join-Path $kwsDir 'tokens.txt') $outModel -Force
Remove-Item (Join-Path $outModel 'encoder-epoch-12-avg-2-chunk-16-left-64.onnx') -ErrorAction SilentlyContinue
Copy-Item "$src\keywords.txt" $out -Force

if ($Snapshot) {
    New-Item -ItemType Directory -Force "$src\docs" | Out-Null
    Start-Process "$out\VoiceWakeWidget.exe" -ArgumentList @('--snapshot', "$src\docs\preview-light.png", 'light') -Wait
    Start-Process "$out\VoiceWakeWidget.exe" -ArgumentList @('--snapshot', "$src\docs\preview-dark.png", 'dark') -Wait
}

if ($NoInstall) { return }

Get-Process VoiceWakeWidget -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300
Remove-Item (Join-Path $destModel 'encoder-epoch-12-avg-2-chunk-16-left-64.onnx') -ErrorAction SilentlyContinue
Copy-Item "$out\VoiceWakeWidget.exe", "$out\sherpa-onnx-c-api.dll", "$out\onnxruntime.dll" $dest -Force
Copy-Item "$outModel\*" $destModel -Force
if (-not (Test-Path "$dest\keywords.txt")) { Copy-Item "$src\keywords.txt" $dest -Force }
"Built and installed to $dest"
