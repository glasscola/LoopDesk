param(
    [string]$FileName = '오토매크로v11.exe',
    # Optional Authenticode signing. Without a thumbprint the build is unsigned, as before.
    [string]$CertThumbprint = '',
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$output = Join-Path $PSScriptRoot '..\outputs'
New-Item -Path $output -ItemType Directory -Force | Out-Null
$refs = @('System.Drawing.dll','System.Windows.Forms.dll','System.Runtime.Serialization.dll','Microsoft.VisualBasic.dll','WindowsBase.dll','PresentationCore.dll','PresentationFramework.dll','System.Xaml.dll')
$options = @('/nologo','/target:winexe','/platform:x64','/optimize+','/codepage:65001',
    "/out:$output\$FileName",
    "/win32manifest:$PSScriptRoot\AutoMacro.manifest",
    "/resource:$PSScriptRoot\Desk.xaml,Desk.xaml",
    "/win32icon:$PSScriptRoot\AutoMacro.ico",
    "/resource:$PSScriptRoot\AutoMacro.ico,AutoMacro.ico",
    "/lib:$framework,$framework\WPF",
    "/reference:System.Runtime.dll")
$options += $refs | ForEach-Object { "/reference:$_" }
$options += Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' | ForEach-Object { $_.FullName }
& "$framework\csc.exe" @options
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }

$exe = Join-Path $output $FileName
if ($CertThumbprint) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $signtool) { throw 'signtool.exe was not found. Install the Windows SDK signing tools.' }
    & $signtool.FullName sign /sha1 $CertThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $exe
    if ($LASTEXITCODE -ne 0) { throw 'Signing failed.' }
    & $signtool.FullName verify /pa $exe
    if ($LASTEXITCODE -ne 0) { throw 'Signature verification failed.' }
}
# Publish this value with the release so readers can confirm the download.
$hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
Set-Content -LiteralPath "$exe.sha256" -Value "$hash  $FileName" -Encoding utf8
"SHA-256  $hash"
