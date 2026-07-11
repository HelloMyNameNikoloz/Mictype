param([switch]$RemoveData)

$ErrorActionPreference = 'Stop'
$installDir = [IO.Path]::GetFullPath((Split-Path -Parent $MyInvocation.MyCommand.Path)).TrimEnd([IO.Path]::DirectorySeparatorChar)
$expectedDir = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'MicType\app')).TrimEnd([IO.Path]::DirectorySeparatorChar)
if (-not $installDir.Equals($expectedDir, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to uninstall from an unexpected directory: $installDir"
}

Get-Process MicType -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and ([IO.Path]::GetFullPath($_.Path)).StartsWith($installDir, [StringComparison]::OrdinalIgnoreCase) } |
    Stop-Process -Force

Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name MicType -ErrorAction SilentlyContinue
Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MicType' -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths\MicType.exe' -Recurse -Force -ErrorAction SilentlyContinue

$startMenuDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\MicType'
if (Test-Path -LiteralPath $startMenuDir) { Remove-Item -LiteralPath $startMenuDir -Recurse -Force }
if (Test-Path -LiteralPath $installDir) { Remove-Item -LiteralPath $installDir -Recurse -Force }

if ($RemoveData) {
    $dataDir = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'MicType')).TrimEnd([IO.Path]::DirectorySeparatorChar)
    $expectedData = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'MicType')).TrimEnd([IO.Path]::DirectorySeparatorChar)
    if ($dataDir.Equals($expectedData, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $dataDir)) {
        Remove-Item -LiteralPath $dataDir -Recurse -Force
    }
}

Write-Output 'MicType was uninstalled. Dictation history and models were preserved unless -RemoveData was specified.'
