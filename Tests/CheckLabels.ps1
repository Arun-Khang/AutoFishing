# The test executable includes its own in-memory Desktop implementation.
param([switch]$Quick, [switch]$CompileOnly)
$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $src 'bin'
New-Item -ItemType Directory -Path $bin -Force | Out-Null
$exe = Join-Path $bin 'SkillCheckTest.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$options = @(
    '/nologo','/utf8output','/codepage:65001','/platform:x64','/langversion:5','/unsafe','/optimize+',
    "/out:$exe",'/r:System.Drawing.dll',"/resource:$src\Skill.png,Skill.png",
    "/resource:$src\SkillSquare.png,SkillSquare.png","$PSScriptRoot\SquareKeyTest.cs"
)
foreach ($name in 'KeyReader','IconFinder','SquareFinder','PotionFinder') {
    $options += "$src\$name.cs"
}
foreach ($n in 1..4) { $options += "/resource:$src\Recovery$n.png,Recovery$n.png" }
& $compiler @options
if ($LASTEXITCODE) { throw 'Skill icon test compilation failed.' }
if (-not $CompileOnly) {
    if ($Quick) { & $exe quick } else { & $exe }
    if ($LASTEXITCODE) { throw 'Skill icon tests failed.' }
}
