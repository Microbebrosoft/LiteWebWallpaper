param(
    [Parameter(Mandatory)][string]$AppDir,
    [switch]$SoftwareGpu,
    [switch]$WebGL,
    [ValidateRange(4,120)][int]$Heartbeats = 4
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $AppDir).Path
$id = 'Lww.Test.' + [guid]::NewGuid().ToString('N')
$session = (New-Item -ItemType Directory -Path (Join-Path $root $id)).FullName
$page = Join-Path $root 'wallpapers\interactive_demo\index.html'
if ($WebGL) {
    $page = Join-Path $session 'probe.html'
    # A failed check navigates to a missing page, which the worker reports over IPC.
    Set-Content -LiteralPath $page -Encoding utf8 -Value @'
<!doctype html><canvas></canvas><script>
try {
  const gl = document.querySelector('canvas').getContext('webgl2');
  gl.clearColor(1,0,0,1);
  gl.clear(gl.COLOR_BUFFER_BIT);
  const pixel = new Uint8Array(4);
  gl.readPixels(0,0,1,1,gl.RGBA,gl.UNSIGNED_BYTE,pixel);
  if (pixel[0] !== 255) throw Error();
  localStorage.setItem('test','ok');
  if (localStorage.getItem('test') !== 'ok') throw Error();
  let paused = false, resumed = false;
  addEventListener('wallpaper-pause', e => {
    if (e.detail.paused) paused = true;
    else if (paused) resumed = true;
  });
  setTimeout(() => { if (!resumed) location.replace('/resume-failed.html'); }, 5000);
} catch { location.replace('/probe-failed.html'); }
</script>
'@
}
$pipe = [IO.Pipes.NamedPipeServerStream]::new($id, 'InOut', 1, 'Byte', 'Asynchronous, CurrentUserOnly')
try {
    # Match Explorer's working directory. Running from the source tree masks .NET host resolution errors.
    $worker = Start-Process -FilePath (Join-Path $root 'LiteWebWallpaper.exe') -WorkingDirectory $root -ArgumentList '--renderer',$id -WindowStyle Hidden -PassThru
    if (!$pipe.WaitForConnectionAsync().Wait(12000)) { throw 'Worker connection timeout' }
    $writer = [IO.StreamWriter]::new($pipe,[Text.UTF8Encoding]::new($false))
    $writer.AutoFlush = $true
    $reader = [IO.StreamReader]::new($pipe)
    $options = @{Path=$page; Bounds=@{X=-28000;Y=-28000;Width=320;Height=200}; Mute=$true; Paused=$false; Fps=30; SoftwareGpu=$SoftwareGpu.IsPresent; SessionDir=$session}
    $writer.WriteLine((@{Type='start'; Options=$options} | ConvertTo-Json -Compress -Depth 4))
    $ready = $false
    $beats = 0
    while ($beats -lt $Heartbeats) {
        $read = $reader.ReadLineAsync()
        if (!$read.Wait(15000) -or !$read.Result) { throw "Renderer stopped responding, exit code $($worker.ExitCode)" }
        $msg = $read.Result | ConvertFrom-Json
        Write-Verbose $msg.Type
        switch ($msg.Type) {
            'ready' { $ready = $true }
            'heartbeat' {
                $beats++
                if ($beats -eq 1) { $writer.WriteLine('{"Type":"state","Paused":true,"Mute":true,"Fps":30}') }
                if ($beats -eq 2) { $writer.WriteLine('{"Type":"state","Paused":false,"Mute":true,"Fps":30}') }
            }
            default { throw $msg.Error }
        }
    }
    if (!$ready) { throw 'No ready event' }
    $children = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($worker.Id)")
    foreach ($child in $children) {
        $child.Name + ' ' + ([regex]::Matches($child.CommandLine,'--(type|utility-sub-type)=\S+|--extension-process').Value -join ' ')
        if ($child.Name -eq 'LiteWebWallpaper.exe') { throw 'Unexpected self-hosted subprocess' }
    }
    "Ready, $beats heartbeats. Worker and children: $($children.Count+1). Including tray: $($children.Count+2)."
    $writer.WriteLine('{"Type":"stop"}')
    if (!$worker.WaitForExit(8000)) { throw 'Shutdown timeout' }
    if ($worker.ExitCode -ne 0) { throw "Exit code $($worker.ExitCode)" }
} finally {
    $pipe.Dispose()
    if ($worker -and !$worker.HasExited) { $worker.Kill($true); $worker.WaitForExit() }
    if ($session -eq (Join-Path $root $id)) {
        Start-Sleep -Milliseconds 500
        Remove-Item -LiteralPath $session -Recurse -Force -ErrorAction Continue
    }
}
