param(
    [string]$OutputDir = '',
    [string]$CheckSource = ''
)
$ErrorActionPreference = 'Stop'
$editor = Get-Variable -Name psISE -ValueOnly -ErrorAction SilentlyContinue
$buildRoot = $PSScriptRoot
if (-not $buildRoot -and $editor -and $editor.CurrentFile.FullPath) {
    $buildRoot = Split-Path -Parent $editor.CurrentFile.FullPath
}
if (-not $buildRoot) { throw 'Save Build.ps1 before running it.' }
if (-not $OutputDir) {
    $folder = if ($editor) { 'bin-test' } else { 'bin' }
    $OutputDir = Join-Path $buildRoot $folder
}
$fx = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$meta = Join-Path $env:SystemRoot 'System32\WinMetadata'
$csc = Join-Path $fx 'csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw 'Windows x64 with .NET Framework 4.8 is required.' }
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
$OutputDir = (Resolve-Path -LiteralPath $OutputDir).Path
$params = @(
    '/nologo','/utf8output','/optimize+','/unsafe','/platform:x64','/codepage:65001','/langversion:5',
    '/r:System.dll','/r:System.Core.dll','/r:System.Drawing.dll','/r:System.Windows.Forms.dll','/r:System.Xaml.dll',
    "/r:$fx\WPF\WindowsBase.dll","/r:$fx\WPF\PresentationFramework.dll","/r:$fx\WPF\PresentationCore.dll",
    '/r:System.Runtime.dll','/r:System.Runtime.WindowsRuntime.dll',
    "/r:$meta\Windows.Media.winmd","/r:$meta\Windows.Foundation.winmd","/r:$meta\Windows.Globalization.winmd",
    "/r:$meta\Windows.Graphics.winmd","/r:$meta\Windows.Storage.winmd",
    "/resource:$buildRoot\SearchIcon.png,SearchIcon.png","/resource:$buildRoot\SearchField.png,SearchField.png",
    "/resource:$buildRoot\Main.xaml,Main.xaml","/resource:$buildRoot\Skill.png,Skill.png","/resource:$buildRoot\SkillSquare.png,SkillSquare.png",
    "/resource:$buildRoot\GoldMark.dat,GoldMark.dat","/resource:$buildRoot\Overflow.dat,Overflow.dat",
    "/resource:$buildRoot\Fishing.png,Fishing.png",
    "/resource:$buildRoot\Recovery1.png,Recovery1.png","/resource:$buildRoot\Recovery2.png,Recovery2.png",
    "/resource:$buildRoot\Recovery3.png,Recovery3.png","/resource:$buildRoot\Recovery4.png,Recovery4.png"
)
if (Test-Path -LiteralPath "$buildRoot\Fishing.ico") { $params += "/win32icon:$buildRoot\Fishing.ico" }
if ($CheckSource) {
    $out = Join-Path $OutputDir 'CheckUI.exe'
    $params += @('/target:exe','/main:CheckUI')
} else {
    $out = Join-Path $OutputDir '당신이 잠든 사이에.exe'
    $params += @('/target:winexe',"/win32manifest:$buildRoot\PointKey.manifest")
}
$params += "/out:$out"
if ($CheckSource) { $params+=$CheckSource }
$params += (Get-ChildItem -LiteralPath $buildRoot -Filter '*.cs' -File).FullName
& $csc @params
if ($LASTEXITCODE) { throw 'Build failed.' }
Write-Output $out
