param([string]$Runtime = 'win-x64')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$version = ([xml](Get-Content -Raw (Join-Path $root 'installer\MyCat.Setup.csproj'))).Project.PropertyGroup.Version
$output = Join-Path $root "artifacts\installer-$version"
$stage = Join-Path $output ([Guid]::NewGuid().ToString('N'))
$publish = Join-Path $stage 'app'
New-Item -ItemType Directory -Force -Path $publish | Out-Null
$env:DOTNET_CLI_HOME = Join-Path $root '.dotnet-home'
$env:NUGET_PACKAGES = Join-Path $root '.nuget-home\packages'
dotnet publish (Join-Path $root 'windows-shell\MyCat.WindowsShell.csproj') -c Release -r $Runtime --self-contained true --configfile (Join-Path $root 'NuGet.Publish.Config') -o $publish -p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
Copy-Item (Join-Path $PSScriptRoot 'uninstall-user.ps1') (Join-Path $publish 'Uninstall-MyCat.ps1')
if (!(Test-Path (Join-Path $publish 'MyCat.WindowsShell.exe')) -or !(Test-Path (Join-Path $publish 'cats\my-cat\manifest.json'))) { throw 'Incomplete publish.' }
Compress-Archive -Path (Join-Path $publish '*') -DestinationPath (Join-Path $stage 'MyCat-payload.zip')
Copy-Item (Join-Path $PSScriptRoot 'install-user.ps1') $stage
Copy-Item (Join-Path $PSScriptRoot 'install-entry.cmd') $stage
$exe = Join-Path $output "MyCat-Setup-$version-$Runtime.exe"
$setupOutput = Join-Path $stage 'setup'
dotnet publish (Join-Path $root 'installer\MyCat.Setup.csproj') -c Release -r $Runtime --self-contained true --configfile (Join-Path $root 'NuGet.Publish.Config') -o $setupOutput "-p:PayloadPath=$(Join-Path $stage 'MyCat-payload.zip')" -p:EnableCompressionInSingleFile=true -p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) { throw 'Setup build failed.' }
Copy-Item -LiteralPath (Join-Path $setupOutput 'MyCat.Setup.exe') -Destination $exe -Force
Get-FileHash -LiteralPath $exe -Algorithm SHA256 | Format-List
Write-Output "Installer: $exe"
