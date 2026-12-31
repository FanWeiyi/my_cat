param([string]$Payload = (Join-Path $PSScriptRoot 'MyCat-payload.zip'))
$ErrorActionPreference = 'Stop'
$base = Join-Path $env:LOCALAPPDATA 'Programs\MyCat'
$version = '0.6.3'
$destination = Join-Path $base $version
$stage = Join-Path $base ([Guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Force -Path $stage | Out-Null
    Expand-Archive -LiteralPath $Payload -DestinationPath $stage
    if (!(Test-Path -LiteralPath (Join-Path $stage 'MyCat.WindowsShell.exe'))) { throw 'Invalid My Cat package.' }
    if (!(Test-Path -LiteralPath $destination)) { Move-Item -LiteralPath $stage -Destination $destination }
    $exe = Join-Path $destination 'MyCat.WindowsShell.exe'
    $menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'My Cat'
    New-Item -ItemType Directory -Force -Path $menu | Out-Null
    $shell = New-Object -ComObject WScript.Shell
    foreach ($link in @((Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'My Cat.lnk'), (Join-Path $menu 'My Cat.lnk'))) {
        $shortcut = $shell.CreateShortcut($link)
        $shortcut.TargetPath = $exe
        $shortcut.WorkingDirectory = $destination
        $shortcut.IconLocation = "$exe,0"
        $shortcut.Save()
    }
    $uninstall = Join-Path $destination 'Uninstall-MyCat.ps1'
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MyCat'
    New-Item -Path $key -Force | Out-Null
    New-ItemProperty -Path $key -Name DisplayName -Value 'My Cat' -Force | Out-Null
    New-ItemProperty -Path $key -Name DisplayVersion -Value $version -Force | Out-Null
    New-ItemProperty -Path $key -Name UninstallString -Value "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$uninstall`"" -Force | Out-Null
    Start-Process -FilePath $exe -WorkingDirectory $destination
} catch {
    Add-Type -AssemblyName PresentationFramework
    [System.Windows.MessageBox]::Show($_.Exception.Message, 'My Cat installation failed') | Out-Null
    exit 1
}
