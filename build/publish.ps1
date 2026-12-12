<#
  Builds a Glance package.

  Usage (from anywhere):
      .\build\publish.ps1                      # self-contained: no .NET needed on the target PC (~175 MB folder, ~70 MB zip)
      .\build\publish.ps1 -FrameworkDependent  # small (~30 MB), needs the .NET 10 Desktop Runtime installed
      .\build\publish.ps1 -NoZip               # just the folder

  The editor, the tray app and the service are published into the SAME folder, so the shared files exist only once.
  The editor finds the tray app (and the tray app finds the editor) next to itself. The installer registers
  Glance.Service.exe in this folder as a Windows service, so install it with the installer (Program Files).
#>
param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [switch]$FrameworkDependent,
    [switch]$NoZip,
    [switch]$Sign          # sign the Glance exes before zipping (see build\sign.ps1; self-signed unless GLANCE_SIGN_THUMBPRINT is set)
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$src = Join-Path $repo 'src'
$dist = Join-Path $repo 'dist'
$flavor = if ($FrameworkDependent) { 'fxdep' } else { 'selfcontained' }
$out = Join-Path $dist 'Glance'

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet -and (Test-Path 'C:\Program Files\dotnet\dotnet.exe')) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }
if (-not $dotnet) { throw '.NET 10 SDK not found. Install it with: winget install Microsoft.DotNet.SDK.10' }

[xml]$props = Get-Content (Join-Path $src 'Directory.Build.props')
$version = $props.Project.PropertyGroup.Version
Write-Host "Glance $version ($Runtime, $flavor)" -ForegroundColor Cyan

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null

$selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
foreach ($project in 'Glance.App', 'Glance.Runner', 'Glance.Service') {
    Write-Host "Publishing $project ..." -ForegroundColor Cyan
    $args = @('publish', (Join-Path $src "$project\$project.csproj"), '-c', $Configuration, '-r', $Runtime,
              '--self-contained', $selfContained, '-p:DebugType=None', '-p:DebugSymbols=false', '-p:SkipHost=true', '-o', $out)
    if (-not $FrameworkDependent) { $args += '-p:PublishReadyToRun=true' }
    & $dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "Publishing $project failed." }
}

# native libraries ship large debug symbols that users never need
Get-ChildItem $out -Recurse -Filter *.pdb | Remove-Item -Force

if ($Sign) {
    . (Join-Path $PSScriptRoot 'sign.ps1')
    Write-Host 'Signing ...' -ForegroundColor Cyan
    Invoke-GlanceSign -Path (Get-ChildItem $out -Filter 'Glance.*.exe' | ForEach-Object FullName)
}

Copy-Item (Join-Path $repo 'README.md') $out -Force
Copy-Item (Join-Path $repo 'assets\glance.ico') $out -Force
# GPL-3.0 for Glance, plus the notices and licences of the third-party software in the package (the installer takes them from here)
Copy-Item (Join-Path $repo 'LICENSE') (Join-Path $out 'LICENSE.txt') -Force
Copy-Item (Join-Path $repo 'THIRD-PARTY-NOTICES.txt') $out -Force
Copy-Item (Join-Path $repo 'licenses') (Join-Path $out 'licenses') -Recurse -Force

$bytes = (Get-ChildItem $out -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Package folder: {0}  ({1:N0} MB, {2} files)" -f $out, ($bytes / 1MB), (Get-ChildItem $out -Recurse -File).Count) -ForegroundColor Green

if (-not $NoZip) {
    $suffix = if ($FrameworkDependent) { "$Runtime-fx-dependent" } else { $Runtime }
    $zip = Join-Path $dist "Glance-$version-$suffix.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    # antivirus often holds freshly written DLLs for a moment, so retry
    for ($try = 1; $try -le 6; $try++) {
        try {
            [IO.Compression.ZipFile]::CreateFromDirectory($out, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
            break
        }
        catch {
            if ($try -eq 6) { throw }
            if (Test-Path $zip) { Remove-Item $zip -Force }
            Write-Host "  zip attempt $try failed ($($_.Exception.InnerException.Message)); retrying..." -ForegroundColor Yellow
            Start-Sleep -Seconds 3
        }
    }
    Write-Host ("Zip: {0}  ({1:N0} MB)" -f $zip, ((Get-Item $zip).Length / 1MB)) -ForegroundColor Green
}
