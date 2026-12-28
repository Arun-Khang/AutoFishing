# Uses only the fake desktop class. No real user input or capture.
param([string]$ReferenceScreenshot = '')
$ErrorActionPreference='Stop'
$src=Split-Path -Parent $PSScriptRoot
$bin=Join-Path $src 'bin'
New-Item -Path $bin -ItemType Directory -Force | Out-Null
$exe=Join-Path $bin 'Integration.exe'
$csc=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$meta=Join-Path $env:SystemRoot 'System32\WinMetadata'
$params=@(
    '/r:System.Runtime.dll','/r:System.Runtime.WindowsRuntime.dll',
    "/r:$meta\Windows.Media.winmd","/r:$meta\Windows.Foundation.winmd","/r:$meta\Windows.Globalization.winmd",
    "/r:$meta\Windows.Graphics.winmd","/r:$meta\Windows.Storage.winmd",
    '/nologo','/codepage:65001','/utf8output','/langversion:5','/platform:x64','/optimize+','/unsafe','/r:System.Drawing.dll',
    "/resource:$src\Recovery1.png,Recovery1.png","/resource:$src\Recovery2.png,Recovery2.png",
    "/resource:$src\Recovery3.png,Recovery3.png","/resource:$src\Recovery4.png,Recovery4.png",
    "/out:$exe","/resource:$src\Skill.png,Skill.png","/resource:$src\SkillSquare.png,SkillSquare.png","/resource:$src\GoldMark.dat,GoldMark.dat",
    "$PSScriptRoot\Fake.cs","$PSScriptRoot\Integration.cs","$PSScriptRoot\MarkRules.cs","$PSScriptRoot\WaterScenes.cs","$src\Engine.cs","$src\OutcomeReader.cs","$src\OutcomeMonitor.cs","$src\Recovery.cs","$src\KoreanOcr.cs","$src\PotionFinder.cs","$src\Schedule.cs",
    "$src\TemplateMatcher.cs","$src\Exclamation.cs","$src\IconFinder.cs","$src\SquareFinder.cs","$src\KeyReader.cs"
)
& $csc @params
if ($LASTEXITCODE) { throw 'Test build failed.' }
if ($ReferenceScreenshot) { & $exe $ReferenceScreenshot } else { & $exe }
if ($LASTEXITCODE) { throw 'Integration test failed.' }
