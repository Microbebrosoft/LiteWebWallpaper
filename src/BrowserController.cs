using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace LiteWebWallpaper;

// Parent owns the job and the control pipe. A renderer never starts CEF until the
// parent assigns it to a kill-on-close Job Object and sends its options.
internal sealed class BrowserController : IDisposable
{
    private readonly DesktopHost _desktop;
    private readonly string _sessions;
    private Process _process;
    private NamedPipeServerStream _pendingPipe;
    private PipeLink _link;
    private Task _connect;
    private IntPtr _job;
    private RenderOptions _options;
    private DateTime _started, _heartbeat, _retryAt;
    private int _failures;
    private bool _ready, _disposed, _stopped, _retry;
    private string _sessionDir;
    public string Status { get; private set; } = "не запущено";
    public event Action<string> Failed;
    public IntPtr BrowserHwnd { get; private set; }
    public IntPtr RenderHwnd { get; private set; }
    public bool IsRunning => _process != null && !_process.HasExited && _ready;
    public bool UsesWebRenderer { get; private set; }

    public BrowserController(DesktopHost desktop, string baseDir)
    {
        _desktop = desktop;
        _sessions = Path.Combine(baseDir, "data", "sessions");
        Directory.CreateDirectory(_sessions);
        // Only our GUID-named stale temporary sessions, never personal browser profiles.
        foreach (var dir in Directory.EnumerateDirectories(_sessions))
        {
            try
            {
                if (Guid.TryParseExact(Path.GetFileName(dir), "N", out _) &&
                    Directory.GetLastWriteTimeUtc(dir) < DateTime.UtcNow.AddDays(-1))
                    Directory.Delete(dir, true);
            }
            catch { }
        }
    }

    public bool Start(string path, Rectangle bounds, bool mute, bool paused, int fps, out string error)
    {
        Stop(); _stopped = false; _failures = 0;
        UsesWebRenderer = Formats.IsWeb(path);
        _options = new(path, bounds, mute, paused, fps, false, "");
        return Launch(out error);
    }

    private bool Launch(out string error)
    {
        error = null;
        _retry = false;
        _ready = false;
        try
        {
            // Different root on each attempt prevents a stale Chromium lock from blocking startup.
            _sessionDir = Path.Combine(_sessions, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_sessionDir);
            _options = _options with { SessionDir = _sessionDir, SoftwareGpu = _failures > 0 };
            string pipe = "LiteWebWallpaper." + Guid.NewGuid().ToString("N");
            _pendingPipe = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            _job = NativeMethods.CreateJobObject(IntPtr.Zero, null);
            if (_job == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            var info = new NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = NativeMethods.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            int size = Marshal.SizeOf<NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            IntPtr mem = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, mem, false);
                if (!NativeMethods.SetInformationJobObject(_job, NativeMethods.JobObjectExtendedLimitInformation, mem, (uint)size))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }
            finally { Marshal.FreeHGlobal(mem); }

            var start = new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--renderer");
            start.ArgumentList.Add(pipe);
            _process = Process.Start(start) ?? throw new IOException("Не удалось запустить рендерер.");
            // The child waits on the private pipe before loading native libraries.
            if (!NativeMethods.AssignProcessToJobObject(_job, _process.Handle))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            _connect = _pendingPipe.WaitForConnectionAsync();
            _started = _heartbeat = DateTime.UtcNow;
            Status = _failures == 0 ? "загрузка" : "восстановление (GPU fallback)";
            Log.Write($"Renderer #{_process.Id}: launch, attempt {_failures + 1}; {Path.GetFileName(_options.Path)}");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Log.Write("Launch failed: " + ex);
            Release();
            Status = "ошибка запуска";
            return false;
        }
    }

    public void SetState(bool paused, int fps, bool mute)
    {
        if (_options == null) return;
        _options = _options with { Paused = paused, Fps = fps, Mute = mute };
        _link?.Send(new Wire("state", Paused: paused, Fps: fps, Mute: mute));
    }

    public bool Tick()
    {
        if (_disposed || _stopped) return false;
        var now = DateTime.UtcNow;
        if (_retry)
        {
            if (now >= _retryAt && !Launch(out var error)) Failure(error);
            return false;
        }
        if (_process == null) return false;
        if (_process.HasExited) { Failure("Рендерер завершился (код " + _process.ExitCode + ")."); return false; }
        if (_link == null && _connect is { IsCompleted: true })
        {
            if (!_connect.IsCompletedSuccessfully) { Failure("Не удалось открыть управляющий канал."); return false; }
            _link = new PipeLink(_pendingPipe);
            _pendingPipe = null;
            _link.Send(new Wire("start", Options: _options));
        }
        bool changed = false;
        if (_link != null)
        {
            while (_link.Incoming.TryDequeue(out var msg))
            {
                switch (msg.Type)
                {
                    case "heartbeat": _heartbeat = now; break;
                    case "ready":
                        var hwnd = new IntPtr(msg.Hwnd);
                        if (!NativeMethods.IsWindow(hwnd)) { Failure("Окно рендерера отсутствует."); return false; }
                        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
                        if (pid != (uint)_process.Id) { Failure("Некорректное окно рендерера."); return false; }
                        BrowserHwnd = hwnd;
                        _desktop.SetLayerHandles(new IntPtr(msg.Progman), new IntPtr(msg.Worker), new IntPtr(msg.DefView), new IntPtr(msg.ListView));
                        _ready = true; _heartbeat = now; Status = "активно";
                        RefreshRenderHwnd(); changed = true; break;
                    case "error":
                        Failure(msg.Error ?? "Неизвестная ошибка рендерера."); return false;
                    case "invalid":
                        Failure(msg.Error ?? "Не удалось открыть обои.", false); return false;
                }
            }
            if (_link.Closed) { Failure("Потеряно соединение с рендерером."); return false; }
        }
        if (!_ready && now - _started > TimeSpan.FromSeconds(35))
            Failure("Тайм-аут запуска (35 секунд).");
        else if (_ready && (now - _heartbeat > TimeSpan.FromSeconds(12) || !NativeMethods.IsWindow(BrowserHwnd)))
            Failure("Рендерер завис или потерял окно.");
        // A renderer that has run normally for a minute gets a fresh recovery budget.
        else if (_ready && now - _started > TimeSpan.FromMinutes(1)) _failures = 0;
        return changed;
    }

    private void Failure(string reason, bool retry = true)
    {
        Log.Write("Renderer failure: " + reason);
        Release();
        if (retry && ++_failures <= 2)
        {
            Status = "ожидание перезапуска";
            _retry = true; _retryAt = DateTime.UtcNow.AddSeconds(_failures * 2);
        }
        else
        {
            _retry = false; _stopped = true; Status = "ошибка";
            Failed?.Invoke(reason + "\nСм. data\\litewallpaper.log. Для новой попытки выберите «Перезагрузить обои».");
        }
    }

    public void Resize(Rectangle bounds)
    {
        if (_options != null && bounds != _options.Bounds) Reattach(bounds);
    }
    public void Reattach(Rectangle bounds)
    {
        if (_options == null || _stopped) return;
        var options = _options;
        if (!Start(options.Path, bounds, options.Mute, options.Paused, options.Fps, out var error))
            Failed?.Invoke(error);
    }

    public void RefreshRenderHwnd()
    {
        RenderHwnd = IntPtr.Zero;
        if (!UsesWebRenderer || BrowserHwnd == IntPtr.Zero || !NativeMethods.IsWindow(BrowserHwnd)) return;
        // Only forward click events to the Chromium render widget; videos don't need input.
        NativeMethods.EnumChildWindows(BrowserHwnd, (child, _) =>
        {
            if (NativeMethods.GetClassNameString(child) == "Chrome_RenderWidgetHostHWND")
            { RenderHwnd = child; return false; }
            return true;
        }, IntPtr.Zero);
    }

    private void Release()
    {
        BrowserHwnd = RenderHwnd = IntPtr.Zero; _ready = false;
        _link?.Dispose(); _link = null;
        _pendingPipe?.Dispose(); _pendingPipe = null;
        _connect = null;
        // Closing the job terminates its exact descendant tree, even if the worker has hung.
        if (_job != IntPtr.Zero) { NativeMethods.CloseHandle(_job); _job = IntPtr.Zero; }
        if (_process != null)
        {
            // Assignment could have failed. Kill only the worker we created in that case.
            try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
            _process.Dispose(); _process = null;
        }
        if (_sessionDir != null)
        {
            string dir = _sessionDir; _sessionDir = null;
            _ = Task.Run(async () =>
            {
                for (int i = 0; i < 5; i++)
                {
                    try
                    {
                        string chromiumLog = Path.Combine(dir, "chromium.log");
                        if (File.Exists(chromiumLog))
                            File.Copy(chromiumLog, Path.Combine(Path.GetDirectoryName(_sessions)!, "chromium-last.log"), true);
                        Directory.Delete(dir, true);
                        return;
                    }
                    catch { await Task.Delay(750); }
                }
            });
        }
    }
    public void Stop() { _stopped = true; _retry = false; Release(); _options = null; Status = "не запущено"; }
    public void Dispose() { if (_disposed) return; _disposed = true; Stop(); }
}
