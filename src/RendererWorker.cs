using System.Diagnostics;
using System.IO.Pipes;
using CefSharp;
using CefSharp.WinForms;
using LibVLCSharp.Shared;
using LibVLCSharp.WinForms;

namespace LiteWebWallpaper;

internal static class RendererWorker
{
    public static void Run(string pipeName)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        PipeLink link = null;
        bool cefInitialized = false;
        try
        {
            pipe.Connect(12000);
            link = new PipeLink(pipe);
            Wire request = null;
            var watch = Stopwatch.StartNew();
            while (!link.Closed && watch.Elapsed < TimeSpan.FromSeconds(15))
            {
                if (link.Incoming.TryDequeue(out request)) break;
                Thread.Sleep(25);
            }
            if (request?.Type != "start" || request.Options == null) return;
            var options = request.Options;
            if (!File.Exists(options.Path) || !(Formats.IsVideo(options.Path) || Formats.IsWeb(options.Path)))
            { link.Send(new Wire("invalid", Error: "Файл отсутствует или формат не поддерживается.")); Thread.Sleep(250); return; }

            WallpaperScheme scheme = null;
            if (Formats.IsWeb(options.Path))
            {
                // Raw SDK builds may lack the helper manifest. In that case hostfxr
                // misreads --type as an application name if coreclr.dll is in the CWD.
                if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "CefSharp.BrowserSubprocess.deps.json")))
                    Environment.CurrentDirectory = options.SessionDir;
                scheme = new WallpaperScheme(options.Path);
                var settings = new CefSettings
                {
                    BrowserSubprocessPath = Path.Combine(AppContext.BaseDirectory, "CefSharp.BrowserSubprocess.exe"),
                    RootCachePath = Path.Combine(options.SessionDir, "cef"),
                    LogFile = Path.Combine(options.SessionDir, "chromium.log"),
                    LogSeverity = LogSeverity.Warning,
                    BackgroundColor = 0xFF000000,
                    MultiThreadedMessageLoop = true,
                    CachePath = "", // no persistent profile or cookies between renderer instances
                };
                settings.CefCommandLineArgs["autoplay-policy"] = "no-user-gesture-required";
                settings.CefCommandLineArgs["disable-background-networking"] = "1";
                settings.CefCommandLineArgs["disable-component-update"] = "1";
                settings.CefCommandLineArgs["disable-extensions"] = "1";
                settings.CefCommandLineArgs["disable-component-extensions-with-background-pages"] = "1";
                settings.CefCommandLineArgs["disable-features"] = "SpareRendererForSitePerProcess";
                settings.CefCommandLineArgs["renderer-process-limit"] = "1";
                settings.CefCommandLineArgs["disable-sync"] = "1";
                settings.CefCommandLineArgs["disable-backgrounding-occluded-windows"] = "1";
                if (options.SoftwareGpu)
                {
                    settings.CefCommandLineArgs["disable-gpu"] = "1";
                    settings.CefCommandLineArgs["disable-gpu-compositing"] = "1";
                }
                else
                {
                    // Keep page scripts isolated. Recovery uses Chromium's default service layout.
                    settings.CefCommandLineArgs["in-process-gpu"] = "1";
                    settings.CefCommandLineArgs["enable-features"] = "NetworkServiceInProcess2";
                }
                settings.RegisterScheme(new CefCustomScheme { SchemeName = "https", DomainName = WallpaperScheme.Host,
                    IsSecure = true, SchemeHandlerFactory = scheme });
                cefInitialized = Cef.Initialize(settings, performDependencyCheck: true, browserProcessHandler: null);
                if (!cefInitialized) throw new InvalidOperationException("CEF initialization failed.");
            }
            else Core.Initialize();
            using var form = new WallpaperForm(options, link, scheme);
            Application.Run(form);
        }
        catch (Exception ex)
        {
            Log.Write("Renderer initialization: " + ex);
            link?.Send(new Wire("error", Error: ex.Message));
            // Give the asynchronous pipe writer a bounded opportunity to report the problem.
            Thread.Sleep(300);
        }
        finally
        {
            try { if (cefInitialized) Cef.Shutdown(); } catch (Exception ex) { Log.Write("CEF shutdown: " + ex.Message); }
            link?.Dispose();
        }
    }
}

internal sealed class WallpaperForm : Form
{
    private readonly RenderOptions _opt;
    private readonly PipeLink _link;
    private readonly DesktopHost _desktop = new();
    private readonly System.Windows.Forms.Timer _timer;
    private ChromiumWebBrowser _web;
    private LibVLC _vlc;
    private LibVLCSharp.Shared.MediaPlayer _video;
    private Media _media;
    private VideoView _videoView;
    private bool _ready, _loaded, _paused, _mute, _pingBusy, _closing, _failed;
    private int _fps;
    private DateTime _nextPing;

    public WallpaperForm(RenderOptions options, PipeLink link, WallpaperScheme scheme)
    {
        _opt = options; _link = link; _paused = options.Paused; _mute = options.Mute; _fps = options.Fps;
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        // Off-screen until the shell parenting operation succeeds.
        Bounds = new Rectangle(SystemInformation.VirtualScreen.Right + 200, SystemInformation.VirtualScreen.Bottom + 200, options.Bounds.Width, options.Bounds.Height);
        BackColor = Color.Black;
        if (scheme != null)
        {
            _web = new ChromiumWebBrowser(scheme.Address) { Dock = DockStyle.Fill };
            _web.RequestHandler = new OfflineRequestHandler(message => Post(() => Fail(message)));
            _web.LifeSpanHandler = new NoPopups();
            _web.MenuHandler = new EmptyContextMenu();
            _web.DownloadHandler = new DenyDownloads();
            _web.FrameLoadEnd += (_, e) =>
            {
                if (!e.Frame.IsMain || e.Url == "about:blank") return;
                Post(() => { if (e.HttpStatusCode >= 400) { Fail("Ошибка загрузки HTML: " + e.HttpStatusCode, true); return; } _loaded = true; ApplyState(); });
            };
            _web.LoadError += (_, e) => { if (e.Frame.IsMain && e.ErrorCode != CefErrorCode.Aborted) Post(() => Fail("HTML: " + e.ErrorText)); };
            Controls.Add(_web);
        }
        else
        {
            _vlc = new LibVLC("--no-video-title-show", "--no-osd", "--input-repeat=-1");
            _video = new LibVLCSharp.Shared.MediaPlayer(_vlc) { EnableHardwareDecoding = !options.SoftwareGpu, Mute = _mute };
            _videoView = new VideoView { Dock = DockStyle.Fill, MediaPlayer = _video, BackColor = Color.Black };
            _video.Playing += (_, _) => Post(() => { _loaded = true; ApplyState(); AnnounceReady(); });
            _video.EncounteredError += (_, _) => Post(() => Fail("LibVLC не смог воспроизвести файл."));
            Controls.Add(_videoView);
            _media = new Media(_vlc, options.Path, FromType.FromPath);
            _media.AddOption(":input-repeat=-1");
        }
        _timer = new System.Windows.Forms.Timer { Interval = 500 };
        _timer.Tick += (_, _) => Tick();
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= unchecked((int)(NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE)); return cp; }
    }
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _timer.Start();
        if (_video != null && !_video.Play(_media)) Fail("Не удалось запустить видео.", true);
    }
    private void Post(Action action)
    {
        try { if (!_closing && IsHandleCreated) BeginInvoke(new Action(() => { if (!_closing) action(); })); } catch (InvalidOperationException) { }
    }
    private void AnnounceReady()
    {
        if (_ready || _failed) return;
        if (!_desktop.AttachWindow(Handle, _opt.Bounds))
        {
            Fail("Не удалось прикрепить окно к рабочему столу. Проверьте Explorer.");
            return;
        }
        _ready = true;
        _link.Send(new Wire("ready", Hwnd: Handle.ToInt64(), Progman: _desktop.ProgmanHwnd.ToInt64(),
            Worker: _desktop.WorkerWHwnd.ToInt64(), DefView: _desktop.DefViewHwnd.ToInt64(), ListView: _desktop.SysListViewHwnd.ToInt64()));
    }
    private void ApplyState()
    {
        if (_video != null && _loaded)
        {
            _video.Mute = _mute;
            _video.SetPause(_paused);
        }
        if (_web != null && _web.IsBrowserInitialized && _loaded)
        {
            try
            {
                _web.GetBrowser().GetHost().SetAudioMuted(_mute || _paused);
                _web.ExecuteScriptAsync(WebRuntime.Script + $"\nwindow.__lwwSetState?.({(_paused ? "true" : "false")},{_fps},{(_mute ? "true" : "false")});");
            }
            catch (Exception ex) { Log.Write("Apply web state: " + ex.Message); }
        }
    }
    private void Tick()
    {
        if (_link.Closed) { Close(); return; }
        while (_link.Incoming.TryDequeue(out var msg))
        {
            if (msg.Type == "stop") { Close(); return; }
            if (msg.Type == "state")
            { _paused = msg.Paused; _fps = msg.Fps is 30 or 60 or 0 ? msg.Fps : 60; _mute = msg.Mute; ApplyState(); }
        }
        if (_failed || !_loaded) return;
        if (_web == null)
        {
            _link.Send(new Wire("heartbeat")); return;
        }
        if (!_pingBusy && DateTime.UtcNow >= _nextPing && _web.IsBrowserInitialized)
            PingWeb();
    }
    private async void PingWeb()
    {
        _pingBusy = true;
        try
        {
            var result = await _web.EvaluateScriptAsync("1+1", timeout: TimeSpan.FromSeconds(5));
            if (!_closing && result.Success)
            {
                AnnounceReady(); _link.Send(new Wire("heartbeat"));
            }
            else if (!_closing) Fail("JavaScript рендерер не отвечает.");
        }
        catch (Exception ex) { if (!_closing) Fail("HTML watchdog: " + ex.Message); }
        finally { _pingBusy = false; _nextPing = DateTime.UtcNow.AddSeconds(1); }
    }
    private void Fail(string reason, bool invalid = false)
    {
        if (_failed || _closing) return;
        _failed = true;
        Log.Write(reason);
        _link.Send(new Wire(invalid ? "invalid" : "error", Error: reason));
        // Parent decides whether to restart and closes only its own job.
    }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _closing = true; _timer.Stop(); _timer.Dispose();
        try { if (_video != null) { _video.Stop(); _videoView.MediaPlayer = null; _media.Dispose(); _video.Dispose(); _vlc.Dispose(); } }
        catch (Exception ex) { Log.Write("VLC shutdown: " + ex.Message); }
        _web?.Dispose();
        base.OnFormClosing(e);
    }

    private sealed class DenyDownloads : CefSharp.Handler.DownloadHandler
    {
        protected override bool CanDownload(IWebBrowser web, IBrowser browser, string url, string requestMethod) => false;
        protected override bool OnBeforeDownload(IWebBrowser web, IBrowser browser, DownloadItem downloadItem, IBeforeDownloadCallback callback) => false;
        protected override void OnDownloadUpdated(IWebBrowser web, IBrowser browser, DownloadItem downloadItem, IDownloadItemCallback callback)
        { if (!callback.IsDisposed) callback.Cancel(); }
    }

    private sealed class EmptyContextMenu : CefSharp.Handler.ContextMenuHandler
    {
        protected override void OnBeforeContextMenu(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IContextMenuParams parameters, IMenuModel model) => model.Clear();
    }
}
