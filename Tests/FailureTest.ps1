# Synthetic frames and fake key events only. Never compile the real Desktop.cs here.
param([string]$Scenario = '')
$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $src 'bin'
New-Item -ItemType Directory -Path $bin -Force | Out-Null
$exe = Join-Path $bin 'FailureTest.exe'
$meta = Join-Path $env:SystemRoot 'System32\WinMetadata'
$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$options = @(
    '/nologo','/utf8output','/codepage:65001','/langversion:5','/unsafe','/optimize+','/platform:x64',
    '/r:System.dll','/r:System.Core.dll','/r:System.Drawing.dll','/r:System.Runtime.WindowsRuntime.dll',
    '/r:System.Runtime.dll','/r:System.Runtime.InteropServices.WindowsRuntime.dll',
    "/r:$meta\Windows.Media.winmd","/r:$meta\Windows.Foundation.winmd","/r:$meta\Windows.Globalization.winmd",
    "/r:$meta\Windows.Graphics.winmd","/r:$meta\Windows.Storage.winmd",
    "/out:$exe","$PSScriptRoot\FailureTest.cs"
)
foreach ($file in 'Engine','Schedule','Recovery','KoreanOcr','PotionFinder','KeyReader','IconFinder','SquareFinder','Exclamation','TemplateMatcher') {
    $options += "$src\$file.cs"
}
$options += (Get-ChildItem -LiteralPath $src -Filter 'Outcome*.cs' -File).FullName
foreach ($name in 'GoldMark.dat','Skill.png','SkillSquare.png','Recovery1.png','Recovery2.png','Recovery3.png','Recovery4.png') {
    $options += "/resource:$src\$name,$name"
}
& $csc @options
if ($LASTEXITCODE) { throw 'Failure recognition test build failed.' }
if ($Scenario) { & $exe $Scenario } else { & $exe }
if ($LASTEXITCODE) { throw 'Failure recognition test failed.' }
