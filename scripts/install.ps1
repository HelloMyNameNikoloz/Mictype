param([switch]$NoLaunch)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$installDir = Join-Path $env:LOCALAPPDATA 'MicType\app'
$stagingDir = Join-Path $env:TEMP 'MicType-publish'

if (Test-Path -LiteralPath $stagingDir) {
    $resolvedStaging = [IO.Path]::GetFullPath($stagingDir)
    $resolvedTemp = [IO.Path]::GetFullPath($env:TEMP).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if (-not $resolvedStaging.StartsWith($resolvedTemp, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to clean staging directory outside TEMP: $resolvedStaging"
    }
    Remove-Item -LiteralPath $stagingDir -Recurse -Force
}

dotnet publish (Join-Path $projectRoot 'MicType.csproj') -c Release -r win-x64 --self-contained true -o $stagingDir

Get-Process MicType -ErrorAction SilentlyContinue | Stop-Process -Force
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Copy-Item -Path (Join-Path $stagingDir '*') -Destination $installDir -Recurse -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'uninstall.ps1') -Destination (Join-Path $installDir 'uninstall.ps1') -Force

$exe = Join-Path $installDir 'MicType.exe'
$uninstaller = Join-Path $installDir 'uninstall.ps1'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
New-Item -Path $runKey -Force | Out-Null
Set-ItemProperty -Path $runKey -Name 'MicType' -Value ('"' + $exe + '" --background')

$startMenuDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\MicType'
New-Item -ItemType Directory -Force -Path $startMenuDir | Out-Null
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut((Join-Path $startMenuDir 'MicType.lnk'))
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = $installDir
$shortcut.Description = 'Open MicType local smart dictation'
$shortcut.IconLocation = $exe + ',0'
$shortcut.Save()
$uninstallShortcut = $shell.CreateShortcut((Join-Path $startMenuDir 'Uninstall MicType.lnk'))
$uninstallShortcut.TargetPath = 'powershell.exe'
$uninstallShortcut.Arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $uninstaller + '"'
$uninstallShortcut.Description = 'Uninstall MicType'
$uninstallShortcut.Save()
[Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) | Out-Null

$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MicType'
New-Item -Path $uninstallKey -Force | Out-Null
$estimatedSize = [int](($sum = (Get-ChildItem $installDir -Recurse -File | Measure-Object Length -Sum).Sum) / 1KB)
Set-ItemProperty $uninstallKey -Name DisplayName -Value 'MicType'
Set-ItemProperty $uninstallKey -Name DisplayVersion -Value '1.0.0'
Set-ItemProperty $uninstallKey -Name Publisher -Value 'MicType'
Set-ItemProperty $uninstallKey -Name InstallLocation -Value $installDir
Set-ItemProperty $uninstallKey -Name DisplayIcon -Value $exe
Set-ItemProperty $uninstallKey -Name UninstallString -Value ('powershell.exe -NoProfile -ExecutionPolicy Bypass -File "' + $uninstaller + '"')
Set-ItemProperty $uninstallKey -Name QuietUninstallString -Value ('powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + $uninstaller + '"')
Set-ItemProperty $uninstallKey -Name EstimatedSize -Value $estimatedSize -Type DWord
Set-ItemProperty $uninstallKey -Name NoModify -Value 1 -Type DWord
Set-ItemProperty $uninstallKey -Name NoRepair -Value 1 -Type DWord

$appPathKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths\MicType.exe'
New-Item -Path $appPathKey -Force | Out-Null
Set-Item -Path $appPathKey -Value $exe
Set-ItemProperty $appPathKey -Name Path -Value $installDir

if (-not $NoLaunch) {
    Start-Process -FilePath $exe -ArgumentList '--background' -WindowStyle Hidden
}

Write-Output "MicType installed to $installDir"
Write-Output "Startup command: `"$exe`" --background"
Write-Output "Start menu shortcut: $(Join-Path $startMenuDir 'MicType.lnk')"
Write-Output 'MicType is registered in Windows Installed apps.'
