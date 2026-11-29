$startup = [Environment]::GetFolderPath("Startup")
$removed = $false
foreach ($name in @("Halcyon Taskbar.lnk", "Audio Taskbar.lnk")) {
    $lnkPath = Join-Path $startup $name
    if (Test-Path $lnkPath) {
        Remove-Item $lnkPath -Force
        Write-Host "Da tat tu khoi dong (xoa $lnkPath)."
        $removed = $true
    }
}
if (-not $removed) {
    Write-Host "Khong co shortcut tu khoi dong."
}
