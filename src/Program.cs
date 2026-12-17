using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LiteWebWallpaper
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Any(arg => arg.StartsWith("--type=", StringComparison.Ordinal)))
            {
                Environment.Exit(CefSharp.BrowserSubprocess.SelfHost.Main(args));
                return;
            }
            NativeMethods.TryEnablePerMonitorDpiAwareness();
            if (args.Length == 2 && args[0] == "--renderer")
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                RendererWorker.Run(args[1]);
                return;
            }
            Application.ThreadException += (_, e) => { Log.Write(e.Exception.ToString()); MessageBox.Show(e.Exception.Message, "LiteWebWallpaper"); };
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write(e.ExceptionObject.ToString());

            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\LiteWebWallpaper_SingleInstance_v1", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show(
                        "LiteWebWallpaper уже запущен (значок в системном трее).",
                        "LiteWebWallpaper",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayAppContext());
            }
        }
    }

    internal sealed class ExplorerRestartWatcher : NativeWindow
    {
        private readonly uint _taskbarCreatedMsg;
        public event Action ExplorerRestarted;

        public ExplorerRestartWatcher()
        {
            _taskbarCreatedMsg = NativeMethods.RegisterWindowMessage("TaskbarCreated");
            CreateParams cp = new CreateParams();
            cp.Caption = "LiteWebWallpaper_MessageSink";
            CreateHandle(cp);
        }

        protected override void WndProc(ref Message m)
        {
            if (_taskbarCreatedMsg != 0 && (uint)m.Msg == _taskbarCreatedMsg)
            {
                Action handler = ExplorerRestarted;
                if (handler != null) handler();
            }
            base.WndProc(ref m);
        }
    }

    internal sealed class TrayAppContext : ApplicationContext
    {
        private readonly string _baseDir;
        private readonly string _wallpapersDir;
        private readonly AppSettings _settings;
        private readonly DesktopHost _desktopHost;

        private BrowserController _browser;
        private BrowserController _pendingBrowser;
        private string _pendingWallpaperPath;
        private readonly DesktopMouseHook _mouseHook;
        private readonly ExplorerRestartWatcher _explorerWatcher;
        private readonly Control _uiInvoker;
        private readonly NotifyIcon _trayIcon;
        private readonly ContextMenuStrip _menu;
        private readonly System.Windows.Forms.Timer _monitorTimer;

        private ToolStripMenuItem _statusHeader;
        private ToolStripMenuItem _wallpapersSubMenu;
        private ToolStripMenuItem _pauseItem;
        private ToolStripMenuItem _mouseItem;
        private ToolStripMenuItem _autoPauseItem;
        private ToolStripMenuItem _muteItem;
        private ToolStripMenuItem _fpsSubMenu;
        private ToolStripMenuItem _monitorSubMenu;
        private ToolStripMenuItem _autostartItem;

        private bool _manualPaused;
        private bool _autoPaused;
        private bool _staticMode;
        private bool _locked;
        private bool _exiting;

        public TrayAppContext()
        {
            _baseDir = AppDomain.CurrentDomain.BaseDirectory;
            _wallpapersDir = Path.Combine(_baseDir, "wallpapers");
            try { Directory.CreateDirectory(_wallpapersDir); } catch { }

            _uiInvoker = new Control();
            IntPtr h = _uiInvoker.Handle;
            if (h == IntPtr.Zero) { }

            _settings = AppSettings.LoadOrCreate(_baseDir);
            AutostartManager.SyncPathIfEnabled();

            _desktopHost = new DesktopHost();
            _browser = CreateBrowser();
            _mouseHook = new DesktopMouseHook();
            _mouseHook.Enabled = _settings.MouseInteraction;
            _mouseHook.Start();

            _explorerWatcher = new ExplorerRestartWatcher();
            _explorerWatcher.ExplorerRestarted += OnExplorerRestarted;

            _menu = BuildMenu();
            _trayIcon = new NotifyIcon();
            _trayIcon.Text = "LiteWebWallpaper";
            _trayIcon.Icon = LoadTrayIcon();
            _trayIcon.ContextMenuStrip = _menu;
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate { ToggleManualPause(); };

            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;

            _monitorTimer = new System.Windows.Forms.Timer();
            _monitorTimer.Interval = 500;
            _monitorTimer.Tick += OnMonitorTimerTick;
            _monitorTimer.Start();

            // Begin only after the tray message loop is already running.
            _uiInvoker.BeginInvoke(new Action(() => ApplyWallpaper(_settings.ResolveWallpaperPath(_baseDir))));
        }

        private void RunOnUi(Action action)
        {
            if (_exiting) return;
            try
            {
                if (_uiInvoker.InvokeRequired)
                    _uiInvoker.BeginInvoke(action);
                else
                    action();
            }
            catch
            {
            }
        }

        private Icon LoadTrayIcon()
        {
            try
            {
                Icon ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ico != null) return ico;
            }
            catch
            {
            }
            return SystemIcons.Application;
        }

        private ContextMenuStrip BuildMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Opening += delegate { RefreshDynamicMenuItems(); };

            _statusHeader = new ToolStripMenuItem("LiteWebWallpaper");
            _statusHeader.Enabled = false;
            menu.Items.Add(_statusHeader);
            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem openHtml = new ToolStripMenuItem("Выбрать обои (HTML / видео / фото)...");
            openHtml.Click += OnChooseFileClick;
            menu.Items.Add(openHtml);

            _wallpapersSubMenu = new ToolStripMenuItem("Папка wallpapers");
            menu.Items.Add(_wallpapersSubMenu);

            ToolStripMenuItem openFolder = new ToolStripMenuItem("Открыть папку wallpapers");
            openFolder.Click += delegate
            {
                try { Process.Start(new ProcessStartInfo(_wallpapersDir) { UseShellExecute = true }); } catch { }
            };
            menu.Items.Add(openFolder);

            menu.Items.Add(new ToolStripSeparator());

            _pauseItem = new ToolStripMenuItem("Пауза");
            _pauseItem.Click += delegate { ToggleManualPause(); };
            menu.Items.Add(_pauseItem);

            ToolStripMenuItem reloadItem = new ToolStripMenuItem("Перезагрузить обои");
            reloadItem.Click += delegate
            {
                ApplyWallpaper(_pendingWallpaperPath ?? _settings.ResolveWallpaperPath(_baseDir));
            };
            menu.Items.Add(reloadItem);

            menu.Items.Add(new ToolStripSeparator());

            _mouseItem = new ToolStripMenuItem("Нажатия и мышь на рабочем столе");
            _mouseItem.CheckOnClick = true;
            _mouseItem.Checked = _settings.MouseInteraction;
            _mouseItem.Click += delegate
            {
                _settings.MouseInteraction = _mouseItem.Checked;
                _mouseHook.Enabled = _settings.MouseInteraction;
                _settings.Save();
            };
            menu.Items.Add(_mouseItem);

            _autoPauseItem = new ToolStripMenuItem("Автопауза (игры / развёрнутые окна)");
            _autoPauseItem.CheckOnClick = true;
            _autoPauseItem.Checked = _settings.AutoPauseFullscreen || _settings.AutoPauseMaximized;
            _autoPauseItem.Click += delegate
            {
                bool on = _autoPauseItem.Checked;
                _settings.AutoPauseFullscreen = on;
                _settings.AutoPauseMaximized = on;
                _settings.Save();
                if (!on && _autoPaused)
                {
                    _autoPaused = false;
                    SyncPauseState();
                }
            };
            menu.Items.Add(_autoPauseItem);

            _muteItem = new ToolStripMenuItem("Отключить звук обоев");
            _muteItem.CheckOnClick = true;
            _muteItem.Checked = _settings.MuteAudio;
            _muteItem.Click += delegate
            {
                _settings.MuteAudio = _muteItem.Checked;
                _settings.Save();
                SyncPauseState();
            };
            menu.Items.Add(_muteItem);

            _fpsSubMenu = new ToolStripMenuItem("Ограничение FPS");
            AddFpsOption(30, "30 FPS (экономный)");
            AddFpsOption(60, "60 FPS (оптимальный)");
            AddFpsOption(0, "Без ограничений");
            menu.Items.Add(_fpsSubMenu);

            _monitorSubMenu = new ToolStripMenuItem("Монитор");
            menu.Items.Add(_monitorSubMenu);

            menu.Items.Add(new ToolStripSeparator());

            _autostartItem = new ToolStripMenuItem("Автозапуск с Windows");
            _autostartItem.CheckOnClick = true;
            _autostartItem.Checked = AutostartManager.IsEnabled();
            _autostartItem.Click += delegate
            {
                AutostartManager.SetEnabled(_autostartItem.Checked);
            };
            menu.Items.Add(_autostartItem);

            ToolStripMenuItem openConfig = new ToolStripMenuItem("Открыть config.ini");
            openConfig.Click += delegate
            {
                try { Process.Start(new ProcessStartInfo(Path.Combine(_baseDir, "config.ini")) { UseShellExecute = true }); } catch { }
            };
            menu.Items.Add(openConfig);
            var openLog = new ToolStripMenuItem("Открыть журнал ошибок");
            openLog.Click += delegate { try { Log.Write("Log opened."); Process.Start("notepad.exe", Log.FilePath); } catch { } };
            menu.Items.Add(openLog);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem exitItem = new ToolStripMenuItem("Выход");
            exitItem.Click += delegate { ExitApp(); };
            menu.Items.Add(exitItem);

            return menu;
        }

        private void AddFpsOption(int fps, string title)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(title);
            item.Tag = fps;
            item.Click += delegate
            {
                _settings.FpsLimit = fps;
                _settings.Save();
                SyncPauseState();
            };
            _fpsSubMenu.DropDownItems.Add(item);
        }

        private void RefreshDynamicMenuItems()
        {
            string wpName = GetShortWallpaperName(_pendingWallpaperPath ?? _settings.WallpaperPath);
            string stateLabel = _pendingBrowser != null ? _pendingBrowser.Status : _staticMode ? "статичные" : _browser.Status != "активно" ? _browser.Status : _manualPaused ? "пауза" : (_autoPaused || _locked ? "автопауза" : "активно");
            _statusHeader.Text = wpName + " (" + stateLabel + ")";
            _pauseItem.Text = _manualPaused ? "Возобновить" : "Пауза";
            _autostartItem.Checked = AutostartManager.IsEnabled();

            for (int i = 0; i < _fpsSubMenu.DropDownItems.Count; i++)
            {
                ToolStripMenuItem mi = _fpsSubMenu.DropDownItems[i] as ToolStripMenuItem;
                if (mi != null && mi.Tag is int)
                    mi.Checked = ((int)mi.Tag == _settings.FpsLimit);
            }

            _wallpapersSubMenu.DropDownItems.Clear();
            try
            {
                if (Directory.Exists(_wallpapersDir))
                {
                    string[] dirs = Directory.GetDirectories(_wallpapersDir);
                    Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < dirs.Length; i++)
                    {
                        string indexHtml = Path.Combine(dirs[i], "index.html");
                        string target = File.Exists(indexHtml) ? indexHtml : FindFirstHtml(dirs[i]);
                        if (!string.IsNullOrEmpty(target))
                        {
                            string folderName = Path.GetFileName(dirs[i]);
                            AddWallpaperMenuItem(folderName, target);
                        }
                    }

                    string[] files = Directory.GetFiles(_wallpapersDir);
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < files.Length; i++)
                    {
                        string ext = Path.GetExtension(files[i]).ToLowerInvariant();
                        if (Formats.IsSupported(files[i]))
                        {
                            AddWallpaperMenuItem(Path.GetFileName(files[i]), files[i]);
                        }
                    }
                }
            }
            catch
            {
            }

            if (_wallpapersSubMenu.DropDownItems.Count == 0)
            {
                ToolStripMenuItem empty = new ToolStripMenuItem("(пусто — добавьте папку с index.html)");
                empty.Enabled = false;
                _wallpapersSubMenu.DropDownItems.Add(empty);
            }

            _monitorSubMenu.DropDownItems.Clear();
            AddMonitorMenuItem(-1, "Основной монитор");
            Screen[] screens = Screen.AllScreens;
            if (screens.Length > 1)
            {
                for (int i = 0; i < screens.Length; i++)
                {
                    Rectangle b = screens[i].Bounds;
                    string label = "Монитор " + (i + 1).ToString() + " (" + b.Width.ToString() + "x" + b.Height.ToString() + ")";
                    if (screens[i].Primary) label += " [осн.]";
                    AddMonitorMenuItem(i, label);
                }
                AddMonitorMenuItem(-2, "Все мониторы (растянуть)");
            }
        }

        private void AddWallpaperMenuItem(string label, string fullPath)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(label);
            string currentResolved = _settings.ResolveWallpaperPath(_baseDir);
            item.Checked = fullPath.Equals(currentResolved, StringComparison.OrdinalIgnoreCase);
            item.Click += delegate
            {
                SelectWallpaper(fullPath);
            };
            _wallpapersSubMenu.DropDownItems.Add(item);
        }

        private void AddMonitorMenuItem(int monitorIndex, string label)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(label);
            item.Checked = (_settings.MonitorIndex == monitorIndex);
            item.Click += delegate
            {
                _settings.MonitorIndex = monitorIndex;
                _settings.Save();
                Rectangle bounds = DesktopHost.GetTargetMonitorBounds(_settings.MonitorIndex);
                if (_staticMode && _pendingBrowser == null) ApplyWallpaper(_settings.ResolveWallpaperPath(_baseDir));
                else _browser.Resize(bounds);
                _pendingBrowser?.Resize(bounds);
            };
            _monitorSubMenu.DropDownItems.Add(item);
        }

        private static string FindFirstHtml(string folder)
        {
            try
            {
                string[] htmls = Directory.GetFiles(folder, "*.html");
                if (htmls.Length > 0) return htmls[0];
                string[] htms = Directory.GetFiles(folder, "*.htm");
                if (htms.Length > 0) return htms[0];
            }
            catch
            {
            }
            return null;
        }

        private static string GetShortWallpaperName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "Не выбрано";
            if (AppSettings.IsExternalUrl(path))
            {
                try { return new Uri(path).Host; } catch { return "URL"; }
            }
            try
            {
                string file = Path.GetFileName(path);
                if (file != null && file.Equals("index.html", StringComparison.OrdinalIgnoreCase))
                {
                    string parent = Path.GetFileName(Path.GetDirectoryName(path));
                    if (!string.IsNullOrEmpty(parent)) return parent;
                }
                return file ?? path;
            }
            catch
            {
                return path;
            }
        }

        private void OnChooseFileClick(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "Выберите файл обоев";
                ofd.Filter = Formats.Filter;
                if (Directory.Exists(_wallpapersDir))
                    ofd.InitialDirectory = _wallpapersDir;

                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    SelectWallpaper(ofd.FileName);
                }
            }
        }

        private void SelectWallpaper(string path)
        {
            if (!Formats.IsSupported(path)) { ShowBalloon("Формат", "Этот формат пока не поддерживается."); return; }
            ApplyWallpaper(path, true);
        }

        private BrowserController CreateBrowser()
        {
            var browser = new BrowserController(_desktopHost, _baseDir);
            browser.Failed += message =>
            {
                if (_pendingBrowser == browser)
                    CancelPendingWallpaper();
                ShowBalloon("Ошибка рендерера", message);
            };
            return browser;
        }

        private void CancelPendingWallpaper()
        {
            _pendingBrowser?.Dispose();
            _pendingBrowser = null;
            _pendingWallpaperPath = null;
        }

        private void SaveWallpaperPath(string path)
        {
            string portablePath = _settings.MakePortablePath(path, _baseDir);
            if (_settings.WallpaperPath == portablePath) return;
            _settings.WallpaperPath = portablePath;
            _settings.Save();
        }

        private bool ConfirmTrustedWebWallpaper(string path, bool explicitSelection)
        {
            if (!Formats.IsWeb(path) || _settings.TrustedWallpaperWarningAccepted) return true;
            bool bundled = false;
            try
            {
                string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_wallpapersDir)) + Path.DirectorySeparatorChar;
                bundled = Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }
            catch { }
            if (bundled && !explicitSelection) return true;
            if (MessageBox.Show(
                "Веб-движок CefSharp не обеспечивает полноценную песочницу. Запускайте только доверенные локальные HTML/SVG-файлы. Внешние сетевые ресурсы ограничены. Продолжить и запомнить выбор?",
                "Доверенные обои", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return false;
            _settings.TrustedWallpaperWarningAccepted = true;
            _settings.Save();
            return true;
        }

        private void ApplyWallpaper(string resolvedPathOrUrl, bool explicitSelection = false)
        {
            if (string.IsNullOrEmpty(resolvedPathOrUrl)) return;
            if (AppSettings.IsExternalUrl(resolvedPathOrUrl))
            {
                ShowBalloon("URL не поддерживается", "Встроенный движок предназначен для доверенных локальных файлов. Выберите локальные обои.");
                return;
            }
            if (!AppSettings.IsLocalFilePath(resolvedPathOrUrl))
            {
                ShowBalloon("Недопустимый путь", "Выберите файл на локальном диске. Сетевые и UNC-пути не поддерживаются.");
                return;
            }
            if (!ConfirmTrustedWebWallpaper(resolvedPathOrUrl, explicitSelection)) return;
            if (!File.Exists(resolvedPathOrUrl) || !Formats.IsSupported(resolvedPathOrUrl))
            {
                ShowBalloon("Не удалось открыть", Path.GetFileName(resolvedPathOrUrl));
                return;
            }
            if (Formats.IsStatic(resolvedPathOrUrl))
            {
                try
                {
                    StaticWallpaper.Set(resolvedPathOrUrl, _settings.MonitorIndex);
                    CancelPendingWallpaper();
                    _browser.Stop();
                    _mouseHook.UpdateTargets(null, null);
                    _staticMode = true;
                    SaveWallpaperPath(resolvedPathOrUrl);
                    _desktopHost.RefreshDesktop();
                }
                catch (Exception ex) { Log.Write(ex.ToString()); ShowBalloon("Ошибка фото", ex.Message); }
                return;
            }

            CancelPendingWallpaper();
            Rectangle bounds = DesktopHost.GetTargetMonitorBounds(_settings.MonitorIndex);
            _autoPaused = PowerOptimizer.ShouldPause(bounds, _settings.AutoPauseFullscreen, _settings.AutoPauseMaximized, _browser.BrowserHwnd);
            _pendingBrowser = CreateBrowser();
            _pendingWallpaperPath = resolvedPathOrUrl;
            if (!_pendingBrowser.Start(resolvedPathOrUrl, bounds, true, _manualPaused || _autoPaused || _locked, _settings.FpsLimit, out string error))
            {
                CancelPendingWallpaper();
                ShowBalloon("Ошибка запуска", error);
            }
            SyncPauseState();
        }

        private void ToggleManualPause()
        {
            _manualPaused = !_manualPaused;
            SyncPauseState();
        }

        private void SyncPauseState()
        {
            bool effectivePaused = _manualPaused || _autoPaused || _locked;
            _mouseHook.IsPaused = effectivePaused;
            _browser.SetState(effectivePaused, _settings.FpsLimit, _settings.MuteAudio);
            _pendingBrowser?.SetState(effectivePaused, _settings.FpsLimit, true);
            _trayIcon.Text = effectivePaused
                ? "LiteWebWallpaper (пауза)"
                : "LiteWebWallpaper (активно)";
        }

        private void OnMonitorTimerTick(object sender, EventArgs e)
        {
            if (_exiting) return;

            if (_browser.Tick())
            {
                _mouseHook.UpdateTargets(_desktopHost, _browser);
                SyncPauseState();
            }

            var candidate = _pendingBrowser;
            if (candidate?.Tick() == true && candidate == _pendingBrowser && candidate.IsRunning)
            {
                // The new renderer has attached its loaded surface. Keep the old
                // wallpaper underneath until then so Explorer is never exposed.
                _browser.Dispose();
                _browser = _pendingBrowser;
                _pendingBrowser = null;
                _staticMode = false;
                SaveWallpaperPath(_pendingWallpaperPath);
                _pendingWallpaperPath = null;
                _mouseHook.UpdateTargets(_desktopHost, _browser);
                SyncPauseState();
            }

            if (!_browser.IsRunning) _mouseHook.UpdateTargets(null, null);
            else if (_browser.RenderHwnd == IntPtr.Zero || !NativeMethods.IsWindow(_browser.RenderHwnd))
            {
                _browser.RefreshRenderHwnd();
                _mouseHook.UpdateTargets(_desktopHost, _browser);
            }
            if (_staticMode && _pendingBrowser == null) return;

            Rectangle bounds = DesktopHost.GetTargetMonitorBounds(_settings.MonitorIndex);
            bool shouldAutoPause = PowerOptimizer.ShouldPause(
                bounds,
                _settings.AutoPauseFullscreen,
                _settings.AutoPauseMaximized,
                _browser.BrowserHwnd);

            if (shouldAutoPause != _autoPaused)
            {
                _autoPaused = shouldAutoPause;
                SyncPauseState();
            }
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            RunOnUi(() =>
            {
                if (e.Reason == SessionSwitchReason.SessionLock) _locked = true;
                else if (e.Reason == SessionSwitchReason.SessionUnlock) _locked = false;
                SyncPauseState();
            });
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            RunOnUi(delegate
            {
                Rectangle bounds = DesktopHost.GetTargetMonitorBounds(_settings.MonitorIndex);
                if (_staticMode && _pendingBrowser == null) ApplyWallpaper(_settings.ResolveWallpaperPath(_baseDir));
                else _browser.Resize(bounds);
                _pendingBrowser?.Resize(bounds);
                _mouseHook.UpdateTargets(_desktopHost, _browser);
            });
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                RunOnUi(delegate
                {
                    Rectangle bounds = DesktopHost.GetTargetMonitorBounds(_settings.MonitorIndex);
                    _browser.Reattach(bounds);
                    _pendingBrowser?.Reattach(bounds);
                    _mouseHook.UpdateTargets(_desktopHost, _browser);
                    SyncPauseState();
                });
            }
        }

        private void OnExplorerRestarted()
        {
            RunOnUi(delegate
            {
                System.Windows.Forms.Timer delay = new System.Windows.Forms.Timer();
                delay.Interval = 1500;
                delay.Tick += delegate
                {
                    delay.Stop();
                    delay.Dispose();
                    if (_exiting) return;
                    Rectangle bounds = DesktopHost.GetTargetMonitorBounds(_settings.MonitorIndex);
                    _browser.Reattach(bounds);
                    _pendingBrowser?.Reattach(bounds);
                    _mouseHook.UpdateTargets(_desktopHost, _browser);
                };
                delay.Start();
            });
        }

        private void ShowBalloon(string title, string text)
        {
            try
            {
                _trayIcon.BalloonTipTitle = title;
                _trayIcon.BalloonTipText = text;
                _trayIcon.ShowBalloonTip(4000);
            }
            catch
            {
            }
        }

        private void ExitApp()
        {
            if (_exiting) return;
            _exiting = true;

            try { _monitorTimer.Stop(); _monitorTimer.Dispose(); } catch { }
            try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
            try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; SystemEvents.SessionSwitch -= OnSessionSwitch; } catch { }
            try { _mouseHook.Dispose(); } catch { }
            try { CancelPendingWallpaper(); } catch { }
            try { _browser.Dispose(); } catch { }
            try { _desktopHost.RefreshDesktop(); } catch { }
            try { _explorerWatcher.DestroyHandle(); } catch { }
            try { _trayIcon.Visible = false; _trayIcon.Dispose(); } catch { }
            try { _uiInvoker.Dispose(); } catch { }

            ExitThread();
        }
    }
}
