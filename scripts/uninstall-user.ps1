$ErrorActionPreference = 'Stop'
$answer = (New-Object -ComObject WScript.Shell).Popup('Uninstall My Cat? Local settings will be kept.', 0, 'My Cat', 4)
if ($answer -ne 6) { exit }
$root = Join-Path $env:LOCALAPPDATA 'Programs\MyCat'
$expected = Join-Path $root '0.6.3'
if ([IO.Path]::GetFullPath($PSScriptRoot) -ne [IO.Path]::GetFullPath($expected)) { throw 'Unexpected installation path.' }
Get-Process -Name MyCat.WindowsShell -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $expected 'MyCat.WindowsShell.exe') } | Stop-Process
$desktopLink = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'My Cat.lnk'
$menuLink = Join-Path ([Environment]::GetFolderPath('Programs')) 'My Cat\My Cat.lnk'
$shell = New-Object -ComObject WScript.Shell
foreach ($link in @($desktopLink, $menuLink)) {
    if ((Test-Path -LiteralPath $link) -and $shell.CreateShortcut($link).TargetPath -eq (Join-Path $expected 'MyCat.WindowsShell.exe')) { Remove-Item -LiteralPath $link }
}
Remove-Item -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MyCat' -ErrorAction SilentlyContinue
# Remove only this version's installation directory after this script exits.
Start-Process powershell.exe -WindowStyle Hidden -ArgumentList @('-NoProfile','-Command', "Start-Sleep -Seconds 2; Remove-Item -LiteralPath '$($expected.Replace("'", "''"))' -Recurse -Force")
