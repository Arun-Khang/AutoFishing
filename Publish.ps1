# Build and test a release. Only this release command updates the three desktop copies.
param(
    [string]$OutputDir = (Join-Path $PSScriptRoot 'bin\release'),
    [switch]$NoDesktop
)
$ErrorActionPreference = 'Stop'
$name = '당신이 자는 사이에'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
$run = Join-Path $PSScriptRoot "bin\publish-$stamp"
$bundle = Join-Path $run 'bundle'
$package = Join-Path $run 'source\NightFishing'
New-Item -ItemType Directory -Path $bundle, (Join-Path $package 'Tests') -Force | Out-Null
$public = @("$name.exe", "$name-사용법.txt", "$name-소스.zip")
# Source archive contains the build inputs only. No binaries, local options, or backup data.
Get-ChildItem -LiteralPath $PSScriptRoot -File | Where-Object {
    $_.Extension -in '.cs','.manifest','.xaml','.dat','.png','.ps1','.txt' -or $_.Name -eq 'Fishing.ico'
} | Copy-Item -Destination $package
Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Tests') -File | Where-Object {
    $_.Extension -in '.cs','.ps1'
} | Copy-Item -Destination (Join-Path $package 'Tests')
Compress-Archive -LiteralPath $package -DestinationPath (Join-Path $bundle $public[2])
& (Join-Path $package 'Build.ps1') -OutputDir $bundle
Copy-Item -LiteralPath (Join-Path $package '사용법.txt') -Destination (Join-Path $bundle $public[1])
foreach ($script in 'Run.ps1','RefillTest.ps1','FailureTest.ps1','CheckLabels.ps1') {
    & (Join-Path $package "Tests\$script")
    if ($LASTEXITCODE) { throw "Test failed $script" }
}

function Install-NightFishingFiles([string]$destination, [string]$saveAs) {
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    $root = (Resolve-Path -LiteralPath $destination).Path
    $safety = Join-Path $run "backup-$saveAs"
    $files = foreach ($leaf in $public) {
        $src = Join-Path $bundle $leaf
        $dest = Join-Path $root $leaf
        $backup = Join-Path $safety $leaf
        $before = $null
        if (Test-Path -LiteralPath $dest) {
            $item = Get-Item -LiteralPath $dest -Force
            if ($item.PSIsContainer -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
                throw "Cannot replace link or folder $dest"
            }
            $before = (Get-FileHash -LiteralPath $dest).Hash
            New-Item -ItemType Directory -Path $safety -Force | Out-Null
            Copy-Item -LiteralPath $dest -Destination $backup
            if ((Get-FileHash -LiteralPath $backup).Hash -ne $before) { throw "Backup failed $dest" }
        }
        [pscustomobject]@{ From=$src; To=$dest; Backup=$backup; Before=$before; After=(Get-FileHash -LiteralPath $src).Hash }
    }
    $completed = @()
    try {
        foreach ($entry in $files) {
            if ($entry.Before -and (Get-FileHash -LiteralPath $entry.To).Hash -ne $entry.Before) {
                throw "File changed during release $($entry.To)"
            }
            if ($entry.Before -eq $entry.After) { continue }
            $stage = Join-Path $root ('.NightFishing-' + [Guid]::NewGuid().ToString('N') + '.tmp')
            try {
                Copy-Item -LiteralPath $entry.From -Destination $stage
                if ((Get-FileHash -LiteralPath $stage).Hash -ne $entry.After) { throw 'Staging failed.' }
                # A mapped executable can be renamed on its own volume without
                # terminating the running app. Keep that image beside the verified backup.
                if ($entry.Before -and $entry.To -eq (Join-Path $root $public[0]) -and
                    [IO.Path]::GetPathRoot($root) -eq [IO.Path]::GetPathRoot($run) -and
                    (Get-Process -Name $name -ErrorAction SilentlyContinue)) {
                    $destPath = (Resolve-Path -LiteralPath $entry.To).Path
                    $archive = (Resolve-Path -LiteralPath $safety).Path
                    $held = [IO.Path]::GetFullPath((Join-Path $archive 'running-image.bin'))
                    if ([IO.Path]::GetDirectoryName($destPath) -ne $root -or
                        [IO.Path]::GetFileName($destPath) -ne $public[0] -or
                        [IO.Path]::GetDirectoryName($archive) -ne (Resolve-Path -LiteralPath $run).Path -or
                        [IO.Path]::GetDirectoryName($held) -ne $archive -or
                        (Get-Item -LiteralPath $archive).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
                        (Test-Path -LiteralPath $held)) { throw "Unexpected backup or release path" }
                    [IO.File]::Move($destPath,$held)
                    try { [IO.File]::Move($stage,$destPath) }
                    catch { [IO.File]::Move($held,$destPath); throw }
                }
                elseif ($entry.Before) { [IO.File]::Replace($stage,$entry.To,(Join-Path $root ([IO.Path]::GetFileName($stage)+'.save'))) }
                else { [IO.File]::Move($stage,$entry.To) }
                $completed += $entry
                if ((Get-FileHash -LiteralPath $entry.To).Hash -ne $entry.After) { throw "Verification failed $($entry.To)" }
                $save = $stage+'.save'
                if ((Test-Path -LiteralPath $save) -and (Get-FileHash -LiteralPath $save).Hash -eq $entry.Before) {
                    Remove-Item -LiteralPath $save -Force
                }
            }
            finally {
                if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Force }
            }
        }
    } catch {
        foreach ($entry in $completed) {
            if ($entry.Before) { Copy-Item -LiteralPath $entry.Backup -Destination $entry.To -Force }
            elseif ((Get-FileHash -LiteralPath $entry.To).Hash -eq $entry.After) { Remove-Item -LiteralPath $entry.To }
        }
        throw
    }
    Write-Output "Verified $root"
}

Install-NightFishingFiles $OutputDir 'release'
if (-not $NoDesktop) {
    $desktop = [Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory)
    if (-not $desktop) { throw 'Windows desktop directory not available.' }
    if ((Resolve-Path -LiteralPath $OutputDir).Path -ne $desktop) {
        Install-NightFishingFiles $desktop 'desktop'
    }
}
