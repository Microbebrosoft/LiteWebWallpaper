using CefSharp;
using CefSharp.Handler;
using CefSharp.SchemeHandler;
using CefSharp.WinForms;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LiteWebWallpaper;

internal static class WebRuntime
{
    // Installed before user HTML scripts. This is a cooperative FPS limit, not a GPU cap.
    public const string Script = """
        (() => {
          if (window.__lwwSetState) return;
          const raf = window.requestAnimationFrame.bind(window);
          const caf = window.cancelAnimationFrame.bind(window);
          let paused = false, fps = 60, seq = 0, pending = new Map(), handle = 0, last = 0, style;
          const suspended = new Set();
          function schedule() {
            if (!paused && !handle && pending.size) handle = raf(tick);
          }
          function tick(ts) {
            handle = 0;
            if (paused) return;
            if (fps && last && ts - last < 1000/fps - 1.5) { schedule(); return; }
            last = ts;
            // Map preserves insertion order. Callbacks added during this tick belong to the next frame.
            const lastId = seq;
            for (const id of pending.keys()) {
              if (id > lastId) break;
              const fn = pending.get(id);
              pending.delete(id);
              try { fn(ts); } catch (e) { console.error(e); }
            }
            schedule();
          }
          window.requestAnimationFrame = fn => { const id = ++seq; pending.set(id, fn); schedule(); return id; };
          window.cancelAnimationFrame = id => pending.delete(id);
          window.__lwwSetState = (p, f, mute) => {
            paused = !!p; fps = Number(f) || 0;
            if (paused && handle) { caf(handle); handle = 0; }
            if (!paused) schedule();
            if (paused && !style) {
              style = document.createElement('style');
              style.textContent = '*,*::before,*::after{animation-play-state:paused!important;transition-duration:0s!important}';
              (document.head || document.documentElement).append(style);
            } else if (!paused && style) { style.remove(); style = null; }
            document.querySelectorAll('video,audio').forEach(el => {
              if (paused && !el.paused) { suspended.add(el); el.pause(); }
              if (!paused && suspended.delete(el)) el.play().catch(()=>{});
            });
            try { window.dispatchEvent(new CustomEvent('wallpaper-pause', {detail:{paused,fpsLimit:fps}})); } catch {}
            return true;
          };
        })();
        """;
}

// No listening HTTP port. The selected folder is a virtual HTTPS origin inside CEF.
// Reject junctions/symlinks and paths outside that folder before delegating resource handling.
internal sealed class WallpaperScheme : ISchemeHandlerFactory
{
    public const string Host = "wallpaper.local";
    private readonly string _root, _file;
    private readonly FolderSchemeHandlerFactory _folder;
    private readonly bool _image;
    public string Address { get; }

    public WallpaperScheme(string source)
    {
        _root = Path.GetFullPath(Path.GetDirectoryName(source)!);
        _file = Path.GetFileName(source);
        _image = !new[] { ".html", ".htm" }.Contains(Path.GetExtension(source), StringComparer.OrdinalIgnoreCase);
        _folder = new FolderSchemeHandlerFactory(_root, "https", Host);
        Address = "https://" + Host + "/" + (_image ? "__lww_image__" : Uri.EscapeDataString(_file));
    }

    public IResourceHandler Create(IBrowser browser, IFrame frame, string schemeName, IRequest request)
    {
        try
        {
            if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var u) || u.Scheme != "https" || u.Host != Host) return ResourceHandler.ForErrorMessage("Resource unavailable", HttpStatusCode.NotFound);
            if (_image && u.AbsolutePath == "/__lww_image__")
            {
                string src = WebUtility.HtmlEncode(Uri.EscapeDataString(_file));
                return ResourceHandler.FromString("<!doctype html><meta charset=utf-8><style>html,body{margin:0;width:100%;height:100%;overflow:hidden;background:#000}img{width:100%;height:100%;object-fit:cover}</style><img src=\"" + src + "\">", Encoding.UTF8, true, "text/html");
            }
            string rel = Uri.UnescapeDataString(u.AbsolutePath).TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            if (rel.Length == 0) rel = _file;
            if (rel.Contains(':') || rel.Contains('\0')) return ResourceHandler.ForErrorMessage("Resource unavailable", HttpStatusCode.NotFound);
            string full = Path.GetFullPath(Path.Combine(_root, rel));
            string prefix = Path.TrimEndingDirectorySeparator(_root) + Path.DirectorySeparatorChar;
            // Ordinal comparison is required: case-insensitive comparison can accept a sibling directory on case-sensitive NTFS.
            if (!full.StartsWith(prefix, StringComparison.Ordinal) || !File.Exists(full)) return ResourceHandler.ForErrorMessage("Resource unavailable", HttpStatusCode.NotFound);
            // Do not follow reparse points, even inside a user-selected package.
            for (var check = full; check != null; check = Path.GetDirectoryName(check))
            {
                if ((File.GetAttributes(check) & FileAttributes.ReparsePoint) != 0) return ResourceHandler.ForErrorMessage("Resource unavailable", HttpStatusCode.NotFound);
            }
            string ext = Path.GetExtension(full);
            if (ext.Equals(".html", StringComparison.OrdinalIgnoreCase) || ext.Equals(".htm", StringComparison.OrdinalIgnoreCase))
            {
                if (new FileInfo(full).Length > 16 * 1024 * 1024) return ResourceHandler.ForErrorMessage("Resource unavailable", HttpStatusCode.NotFound);
                string html = File.ReadAllText(full, Encoding.UTF8);
                var doctype = Regex.Match(html, @"^\s*<!doctype[^>]*>", RegexOptions.IgnoreCase);
                int pos = doctype.Success ? doctype.Length : 0;
                html = html.Insert(pos, "<script>" + WebRuntime.Script + "</script>");
                return ResourceHandler.FromString(html, Encoding.UTF8, true, "text/html");
            }
            return ((ISchemeHandlerFactory)_folder).Create(browser, frame, schemeName, request);
        }
        catch (Exception ex) { Log.Write("Asset error: " + ex.Message); return ResourceHandler.ForErrorMessage("Resource unavailable", HttpStatusCode.NotFound); }
    }
}

internal sealed class OfflineRequestHandler(Action<string> crashed) : RequestHandler
{
    private static bool Allowed(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) &&
        ((u.Scheme == "https" && u.Host == WallpaperScheme.Host && u.IsDefaultPort) ||
         u.Scheme == "data" || u.Scheme == "blob" || url == "about:blank");

    protected override bool OnBeforeBrowse(IWebBrowser web, IBrowser browser, IFrame frame, IRequest request, bool userGesture, bool isRedirect)
        => !Allowed(request.Url);
    protected override IResourceRequestHandler GetResourceRequestHandler(IWebBrowser web, IBrowser browser, IFrame frame, IRequest request,
        bool isNavigation, bool isDownload, string initiator, ref bool disableDefaultHandling)
        => new OfflineResourceHandler();
    protected override void OnRenderProcessTerminated(IWebBrowser web, IBrowser browser,
        CefTerminationStatus status, int errorCode, string errorMessage)
        => crashed($"Chromium: {status} ({errorCode}) {errorMessage}");

    private sealed class OfflineResourceHandler : ResourceRequestHandler
    {
        protected override CefReturnValue OnBeforeResourceLoad(IWebBrowser web, IBrowser browser, IFrame frame, IRequest request, IRequestCallback callback)
            => Allowed(request.Url) ? CefReturnValue.Continue : CefReturnValue.Cancel;
    }
}

internal sealed class NoPopups : LifeSpanHandler
{
    protected override bool OnBeforePopup(IWebBrowser web, IBrowser browser, IFrame frame, string targetUrl, string targetFrameName,
        WindowOpenDisposition disposition, bool userGesture, IPopupFeatures popupFeatures, IWindowInfo windowInfo,
        IBrowserSettings browserSettings, ref bool noJavascriptAccess, out IWebBrowser newBrowser)
    { newBrowser = null; return true; }
}
