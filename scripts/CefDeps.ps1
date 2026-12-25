param([Parameter(Mandatory)][string]$Manifest)
$ErrorActionPreference = 'Stop'
$deps = Get-Content -LiteralPath $Manifest -Raw -Encoding UTF8 | ConvertFrom-Json
$target = $deps.targets.($deps.runtimeTarget.name)
# The NuGet package lists both managed helper assemblies under native assets.
$cef = ($target.PSObject.Properties | Where-Object Name -Like 'CefSharp.Common.NETCore/*').Value
foreach ($file in 'CefSharp.BrowserSubprocess.dll','CefSharp.BrowserSubprocess.Core.dll') {
    $asset = $cef.native.PSObject.Properties | Where-Object Name -Like "*/$file"
    if (!$asset) { throw "Missing CefSharp dependency: $file" }
    $cef.runtime | Add-Member -NotePropertyName $file -NotePropertyValue $asset.Value
    $cef.native.PSObject.Properties.Remove($asset.Name)
}
$outputPath = Join-Path (Split-Path -Parent $Manifest) 'CefSharp.BrowserSubprocess.deps.json'
[IO.File]::WriteAllText($outputPath, ($deps | ConvertTo-Json -Depth 20 -Compress))
