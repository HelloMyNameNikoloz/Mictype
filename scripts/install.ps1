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

$exe = Join-Path $installDir 'MicType.exe'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
New-Item -Path $runKey -Force | Out-Null
Set-ItemProperty -Path $runKey -Name 'MicType' -Value ('"' + $exe + '" --background')

if (-not $NoLaunch) {
    Start-Process -FilePath $exe -ArgumentList '--background' -WindowStyle Hidden
}

Write-Output "MicType installed to $installDir"
Write-Output "Startup command: `"$exe`" --background"
