param([switch]$WithInstaller, [string]$VCRedistDir)
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
$root = (Get-Location).Path
$project = Join-Path $root 'LiteWebWallpaper.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -notmatch '^\d+\.\d+$') { throw 'Expected an app version in major.minor format.' }
if ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -ne "v$version") {
  throw "Release tag '$env:GITHUB_REF_NAME' does not match project version 'v$version'."
}
$dist = Join-Path $root 'dist'
$publish = Join-Path $dist 'portable'
$zip = Join-Path $dist 'LiteWebWallpaper.zip'
$setup = Join-Path $dist 'LiteWebWallpaper-Setup.exe'
if (Test-Path $dist) { Remove-Item -Recurse -Force $dist }
New-Item $dist -ItemType Directory | Out-Null
dotnet publish LiteWebWallpaper.csproj -c Release -r win-x64 --self-contained true -o $publish
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
& (Join-Path $PSScriptRoot 'CefDeps.ps1') -Manifest (Join-Path $publish 'LiteWebWallpaper.deps.json')
foreach ($locale in 'ru','en-US','en-GB') {
  if (-not (Test-Path -LiteralPath (Join-Path $publish "locales\$locale.pak"))) { throw "Missing CEF locale: $locale" }
}
if (Get-ChildItem (Join-Path $publish 'locales') -Filter '*.pak' | Where-Object BaseName -NotMatch '^(ru|en-US|en-GB)(_|$)') {
  throw 'Unexpected CEF language pack.'
}
Get-ChildItem -LiteralPath $publish -Recurse -File | Where-Object { $_.Extension -in '.pdb','.lib' } | Remove-Item -Force
if (Get-ChildItem -LiteralPath $publish -Recurse -File | Where-Object { $_.Extension -in '.pdb','.lib' }) {
  throw 'Debug symbols or import libraries remain in the publish directory.'
}
# App-local CRT from the official MSVC redistributable directory of Visual Studio.
if (-not $VCRedistDir) {
  $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
  if (Test-Path $vswhere) {
    $vs = & $vswhere -latest -products '*' -property installationPath
    if ($vs) {
      $VCRedistDir = Get-ChildItem (Join-Path $vs 'VC\Redist\MSVC') -Directory |
        Where-Object Name -Match '^\d+(\.\d+)+$' |
        Sort-Object { [version]$_.Name } -Descending |
        ForEach-Object {
          $x64 = Join-Path $_.FullName 'x64'
          if (Test-Path -LiteralPath $x64 -PathType Container) {
            Get-ChildItem -LiteralPath $x64 -Directory -Filter 'Microsoft.VC*.CRT'
          }
        } | Where-Object {
          Test-Path -LiteralPath (Join-Path $_.FullName 'vcruntime140.dll') -PathType Leaf
        } | Select-Object -First 1 -ExpandProperty FullName
    }
  }
}
if (-not $VCRedistDir -or -not (Test-Path (Join-Path $VCRedistDir 'vcruntime140.dll'))) {
  throw 'Specify -VCRedistDir pointing to an official x64 Microsoft.VC*.CRT redistribution directory.'
}
Copy-Item (Join-Path $VCRedistDir '*.dll') $publish
foreach ($f in @('LiteWebWallpaper.exe','coreclr.dll','libcef.dll','CefSharp.Core.Runtime.dll',
                 'CefSharp.BrowserSubprocess.exe','CefSharp.BrowserSubprocess.runtimeconfig.json','CefSharp.BrowserSubprocess.deps.json',
                 'vcruntime140.dll','msvcp140.dll','libvlc\win-x64\libvlc.dll')) {
  if (-not (Test-Path (Join-Path $publish $f))) { throw "Missing $f" }
}
# Include the exact dependency license notices from the restored packages.
$cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget\packages' }
$lic = Join-Path $publish 'licenses'
New-Item $lic -ItemType Directory -Force | Out-Null
foreach ($pkg in @('cefsharp.common.netcore\158.0.70','chromiumembeddedframework.runtime.win-x64\158.0.7','microsoft.netcore.app.runtime.win-x64\10.0.16','microsoft.windowsdesktop.app.runtime.win-x64\10.0.16')) {
  Get-ChildItem (Join-Path $cache $pkg) -File | Where-Object { $_.Name -match 'LICENSE|THIRD-PARTY|README.txt' } | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $lic (($pkg -replace '\\','-')+'-'+$_.Name))
  }
}
if ($WithInstaller) {
  # Uninstaller removes files shipped by this release, not user data.
  $files = Get-ChildItem $publish -File -Recurse | ForEach-Object { $_.FullName.Substring($publish.Length+1) }
  $dirs = Get-ChildItem $publish -Directory -Recurse | Sort-Object { $_.FullName.Length } -Descending | ForEach-Object { $_.FullName.Substring($publish.Length+1) }
  # Escape NSIS's '$' variable prefix so filenames cannot change uninstaller targets.
  $lines = @($files | ForEach-Object { 'Delete "$INSTDIR\' + $_.Replace('$', '$$') + '"' }) + @($dirs | ForEach-Object { 'RMDir "$INSTDIR\' + $_.Replace('$', '$$') + '"' })
  Set-Content (Join-Path $root 'installer\payload-uninstall.nsh') $lines -Encoding utf8
  $nsis = Join-Path ${env:ProgramFiles(x86)} 'NSIS\makensis.exe'
  & $nsis "/DAPP_VERSION=$version" "/DPUBLISH_DIR=$publish" "/DOUT_FILE=$setup" "$root\installer\LiteWebWallpaper.nsi"
  if ($LASTEXITCODE -ne 0) { throw 'NSIS build failed' }
}
Compress-Archive -Path "$publish\*" -DestinationPath $zip -CompressionLevel Optimal
$sums = @('{0}  {1}' -f (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant(), (Split-Path -Leaf $zip))
if ($WithInstaller) {
  $sums += '{0}  {1}' -f (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant(), (Split-Path -Leaf $setup)
}
$sumFile = Join-Path $dist 'SHA256SUMS.txt'
Set-Content -LiteralPath $sumFile -Value $sums -Encoding ascii
Get-Content -LiteralPath $sumFile
