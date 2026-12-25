// KioskLauncher: fullscreen URL display for Windows 10/11 digital signage.
// One exe for every screen: the link comes from the command line or from url.txt next to the exe.
// Started without --screen it is the supervisor (meant to be the Windows shell): it opens the
// fullscreen window as a child process and reopens it whenever it closes, crashes or hangs.

using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace KioskLauncher
{
    internal sealed class Options
    {
        public string Url;
        public string UrlSource;
        public bool UrlFromCommandLine;
        public bool Screen;
        public bool Lockdown = true;
        public bool MaintenanceKey = true;
        public bool ShowCursor;
        public bool ForceEdge;
        public int Monitor = 1;
        public int ReloadMinutes;
        public int RetrySeconds = 10;
        public int ExitAfterSeconds;
        public string DataDir;
        public string LogPath;
        public string CaptureDir;   // testing: save a PNG of every page the screen shows
    }

    internal static class Program
    {
        internal const int MaintenanceExitCode = 42;
        internal static readonly string ExePath = Application.ExecutablePath;
        internal static readonly string AppDir = Path.GetDirectoryName(Application.ExecutablePath);
        internal static string UrlFilePath { get { return Path.Combine(AppDir, "url.txt"); } }

        const string Usage =
            "KioskLauncher.exe [URL] [--url URL] [--monitor N] [--reload-minutes N] [--retry-seconds N]\n" +
            "    [--show-cursor] [--no-lockdown] [--no-maintenance-key] [--edge] [--data-dir DIR] [--log FILE]\n\n" +
            "Without a URL argument, the first line of url.txt next to the exe is used.";

        [STAThread]
        static int Main(string[] args)
        {
            Options o;
            try { o = Parse(args); }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message + "\n\n" + Usage, "KioskLauncher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 2;
            }

            o.DataDir = (string.IsNullOrWhiteSpace(o.DataDir)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KioskLauncher")
                : Path.GetFullPath(o.DataDir)).TrimEnd('\\');
            Directory.CreateDirectory(o.DataDir);
            Log.PathName = string.IsNullOrWhiteSpace(o.LogPath) ? Path.Combine(o.DataDir, "kiosk.log") : Path.GetFullPath(o.LogPath);

            Native.KeepDisplayOn();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            return o.Screen ? RunScreen(o) : Supervisor.Run(o);
        }

        static int RunScreen(Options o)
        {
            if (o.Url == null)
            {
                o.Url = ReadUrlFile();
                if (o.Url != null) o.UrlSource = "url.txt";
            }
            Log.Write("Screen start, URL from " + (o.UrlSource ?? "nowhere") + ": " + (o.Url ?? "(none)"));
            using (var form = new KioskForm(o))
            {
                Application.Run(form);
                return form.ExitCode;
            }
        }

        static Options Parse(string[] args)
        {
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string Next()
                {
                    if (i + 1 >= args.Length) throw new ArgumentException("Missing value after " + a);
                    return args[++i];
                }
                switch (a.ToLowerInvariant())
                {
                    case "--screen": o.Screen = true; break;
                    case "--url": o.Url = Next(); o.UrlFromCommandLine = true; break;
                    case "--no-lockdown": o.Lockdown = false; break;
                    case "--no-maintenance-key": o.MaintenanceKey = false; break;
                    case "--show-cursor": o.ShowCursor = true; break;
                    case "--edge": o.ForceEdge = true; break;
                    case "--monitor": o.Monitor = ParseInt(Next(), a, 1, 16); break;
                    case "--reload-minutes": o.ReloadMinutes = ParseInt(Next(), a, 0, 30000); break;
                    case "--retry-seconds": o.RetrySeconds = ParseInt(Next(), a, 1, 3600); break;
                    case "--exit-after": o.ExitAfterSeconds = ParseInt(Next(), a, 1, 1000000); break;
                    case "--data-dir": o.DataDir = Next(); break;
                    case "--log": o.LogPath = Next(); break;
                    case "--capture-dir": o.CaptureDir = Next(); break;
                    default:
                        if (!a.StartsWith("--", StringComparison.Ordinal) && o.Url == null) { o.Url = a; o.UrlFromCommandLine = true; }
                        else throw new ArgumentException("Unknown option: " + a);
                        break;
                }
            }
            if (o.Url != null)
            {
                o.Url = NormalizeUrl(o.Url);
                o.UrlSource = "command line";
            }
            return o;
        }

        static int ParseInt(string s, string name, int min, int max)
        {
            int v;
            if (!int.TryParse(s, out v) || v < min || v > max)
                throw new ArgumentException(name + " expects a number from " + min + " to " + max);
            return v;
        }

        internal static string NormalizeUrl(string u)
        {
            if (u == null) return null;
            u = u.Trim().TrimStart('﻿').Trim('"').Trim();
            if (u.Length == 0) return null;
            if (u.IndexOf("://", StringComparison.Ordinal) < 0 && !u.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(u)) return new Uri(Path.GetFullPath(u)).AbsoluteUri;
                u = "https://" + u;
            }
            return u;
        }

        internal static string ReadUrlFile()
        {
            try
            {
                if (!File.Exists(UrlFilePath)) return null;
                foreach (string raw in File.ReadAllLines(UrlFilePath))
                {
                    string line = raw.Trim().TrimStart('﻿');
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                    return NormalizeUrl(line);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return null;
        }

        // Quotes one argument for CreateProcess / CommandLineToArgvW.
        internal static string Quote(string s)
        {
            if (string.IsNullOrEmpty(s)) return "\"\"";
            if (s.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return s;
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in s)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { sb.Append('\\', slashes * 2 + 1).Append('"'); slashes = 0; continue; }
                sb.Append('\\', slashes).Append(c);
                slashes = 0;
            }
            sb.Append('\\', slashes * 2).Append('"');
            return sb.ToString();
        }
    }

    internal static class Supervisor
    {
        public static int Run(Options o)
        {
            bool first;
            using (new Mutex(true, "Local\\KioskLauncher.Supervisor", out first))
            {
                if (!first) { Log.Write("Supervisor already running, this copy exits"); return 0; }

                string url = o.Url ?? Program.ReadUrlFile();
                Log.Write("Supervisor start, exe " + Program.ExePath + ", URL from " +
                          (o.Url != null ? "command line" : "url.txt") + ": " + (url ?? "(none)"));
                bool edge = o.ForceEdge || !WebView2Ready();
                DateTime stopAt = o.ExitAfterSeconds > 0 ? DateTime.UtcNow.AddSeconds(o.ExitAfterSeconds) : DateTime.MaxValue;
                int quickExits = 0;

                while (DateTime.UtcNow < stopAt)
                {
                    DateTime started = DateTime.UtcNow;
                    Process p;
                    try { p = edge ? StartEdge(o, o.Url ?? Program.ReadUrlFile()) : StartScreen(o); }
                    catch (Exception ex)
                    {
                        Log.Write("Start failed: " + ex.Message);
                        if (WaitOrStop(5000, stopAt)) break;
                        continue;
                    }
                    Log.Write((edge ? "Edge kiosk" : "Screen") + " started, pid " + p.Id);

                    int code = Watch(p, stopAt, edge, o);
                    if (code == int.MinValue) break;
                    if (code == Program.MaintenanceExitCode)
                    {
                        Log.Write("Maintenance key: starting Explorer, kiosk stays off until the next sign-in");
                        try { Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")); }
                        catch (Exception ex) { Log.Write("Explorer failed to start: " + ex.Message); }
                        return 0;
                    }

                    double ran = (DateTime.UtcNow - started).TotalSeconds;
                    quickExits = ran < 5 ? quickExits + 1 : 0;   // back off only on a crash loop
                    int delayMs = quickExits <= 2 ? 1000 : Math.Min(30000, 2000 * quickExits);
                    Log.Write(string.Format("{0} exited (code {1}) after {2:0.0} s, reopening in {3:0.0} s",
                        edge ? "Edge" : "Screen", code, ran, delayMs / 1000.0));
                    if (WaitOrStop(delayMs, stopAt)) break;
                }
                Log.Write("Supervisor stop");
                return 0;
            }
        }

        static int Watch(Process p, DateTime stopAt, bool edge, Options o)
        {
            int notResponding = 0;
            while (true)
            {
                if (p.WaitForExit(2000))
                {
                    if (edge)
                    {
                        Process handedOff = FindEdgeKiosk(o);
                        if (handedOff != null) { p = handedOff; continue; }
                    }
                    try { return p.ExitCode; } catch { return -1; }
                }
                if (DateTime.UtcNow >= stopAt) { Kill(p); return int.MinValue; }
                if (edge) continue;

                bool responding = true;
                try { p.Refresh(); responding = p.Responding; } catch { }
                notResponding = responding ? 0 : notResponding + 1;
                if (notResponding >= 15)
                {
                    Log.Write("Screen not responding for 30 s, restarting it");
                    Kill(p);
                    return -3;
                }
            }
        }

        static Process StartScreen(Options o)
        {
            var a = new StringBuilder("--screen");
            if (o.UrlFromCommandLine && o.Url != null) a.Append(" --url ").Append(Program.Quote(o.Url));
            if (!o.Lockdown) a.Append(" --no-lockdown");
            if (!o.MaintenanceKey) a.Append(" --no-maintenance-key");
            if (o.ShowCursor) a.Append(" --show-cursor");
            a.Append(" --monitor ").Append(o.Monitor);
            if (o.ReloadMinutes > 0) a.Append(" --reload-minutes ").Append(o.ReloadMinutes);
            a.Append(" --retry-seconds ").Append(o.RetrySeconds);
            a.Append(" --data-dir ").Append(Program.Quote(o.DataDir));
            a.Append(" --log ").Append(Program.Quote(Log.PathName));
            if (!string.IsNullOrEmpty(o.CaptureDir)) a.Append(" --capture-dir ").Append(Program.Quote(Path.GetFullPath(o.CaptureDir)));
            return Process.Start(new ProcessStartInfo(Program.ExePath, a.ToString())
            {
                UseShellExecute = false,
                WorkingDirectory = Program.AppDir
            });
        }

        static bool WebView2Ready()
        {
            try
            {
                string v = CoreWebView2Environment.GetAvailableBrowserVersionString();
                Log.Write("WebView2 runtime " + v);
                return !string.IsNullOrEmpty(v);
            }
            catch (Exception ex)
            {
                Log.Write("WebView2 runtime not available (" + ex.GetType().Name + "), using Edge kiosk mode instead");
                return false;
            }
        }

        static string EdgeProfile(Options o) { return Path.Combine(o.DataDir, "EdgeKioskProfile"); }

        static Process StartEdge(Options o, string url)
        {
            string exe = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe")
            }.FirstOrDefault(File.Exists);
            if (exe == null) throw new FileNotFoundException("Microsoft Edge is not installed");
            string args = "--kiosk " + Program.Quote(url ?? "about:blank") +
                          " --edge-kiosk-type=fullscreen --no-first-run --autoplay-policy=no-user-gesture-required" +
                          " --user-data-dir=" + Program.Quote(EdgeProfile(o));
            return Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false });
        }

        // Edge may hand the window to another msedge.exe process that uses the same profile.
        static Process FindEdgeKiosk(Options o)
        {
            try
            {
                string profile = EdgeProfile(o);
                using (var search = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'msedge.exe'"))
                {
                    foreach (ManagementObject m in search.Get())
                    {
                        string cmd = m["CommandLine"] as string;
                        if (cmd == null || cmd.IndexOf(profile, StringComparison.OrdinalIgnoreCase) < 0 || cmd.Contains("--type=")) continue;
                        return Process.GetProcessById(Convert.ToInt32(m["ProcessId"]));
                    }
                }
            }
            catch { }
            return null;
        }

        static void Kill(Process p)
        {
            try { if (!p.HasExited) p.Kill(); p.WaitForExit(5000); } catch { }
        }

        static bool WaitOrStop(int ms, DateTime stopAt)
        {
            DateTime until = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < until)
            {
                if (DateTime.UtcNow >= stopAt) return true;
                Thread.Sleep(100);
            }
            return DateTime.UtcNow >= stopAt;
        }
    }

    internal sealed class KioskForm : Form
    {
        readonly Options o;
        readonly WebView2 web = new WebView2();
        readonly System.Windows.Forms.Timer retryTimer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer reloadTimer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer exitTimer = new System.Windows.Forms.Timer();
        FileSystemWatcher urlWatcher;
        KeyboardLock keyLock;
        bool allowClose, messagePage;
        int failures;

        public int ExitCode { get; private set; }

        const string HideCursorScript =
            "(function(){function add(){try{var s=document.createElement('style');s.textContent='*{cursor:none!important}';" +
            "(document.head||document.documentElement).appendChild(s);}catch(e){}}" +
            "if(document.documentElement){add();}else{document.addEventListener('DOMContentLoaded',add);}})();";

        // A signage page never needs a file picker, and its dialog could be used to start other programs.
        const string BlockFilePickerScript =
            "document.addEventListener('click',function(e){var t=e.target;" +
            "if(t&&t.tagName==='INPUT'&&String(t.type).toLowerCase()==='file'){e.preventDefault();e.stopPropagation();}},true);";

        public KioskForm(Options o)
        {
            this.o = o;
            Text = "KioskLauncher";
            BackColor = Color.Black;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            // Keep the default ShowInTaskbar = true: an unowned top-level window lets the supervisor
            // find it (Process.MainWindowHandle) and detect a hung page. As the shell there is no taskbar anyway.
            TopMost = true;
            Bounds = PickScreen(o.Monitor).Bounds;

            web.Dock = DockStyle.Fill;
            web.DefaultBackgroundColor = Color.Black;
            Controls.Add(web);

            retryTimer.Tick += (s, e) => { retryTimer.Stop(); Navigate(); };
            reloadTimer.Tick += (s, e) =>
            {
                if (messagePage || web.CoreWebView2 == null) return;
                Log.Write("Scheduled reload");
                web.CoreWebView2.Reload();
            };
            exitTimer.Tick += (s, e) => { exitTimer.Stop(); Quit(0, "test timer"); };

            if (!o.ShowCursor) Cursor.Hide();
            if (o.Lockdown)
                keyLock = new KeyboardLock(o.MaintenanceKey,
                    () => BeginInvoke((Action)(() => Quit(Program.MaintenanceExitCode, "maintenance key"))));
        }

        static Screen PickScreen(int n)
        {
            var list = Screen.AllScreens.OrderByDescending(s => s.Primary).ToList();
            return n >= 1 && n <= list.Count ? list[n - 1] : Screen.PrimaryScreen;
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (o.ExitAfterSeconds > 0) { exitTimer.Interval = o.ExitAfterSeconds * 1000; exitTimer.Start(); }
            try
            {
                // Autoplay video with sound, no swipe-back, and never throttle rendering (signage must keep playing).
                var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(o.DataDir, "WebView2"),
                    new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required --overscroll-history-navigation=0 " +
                        "--disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-features=CalculateNativeWinOcclusion"));
                await web.EnsureCoreWebView2Async(env);
            }
            catch (Exception ex)
            {
                Log.Write("WebView2 failed to start: " + ex.Message);
                Quit(3, "WebView2 start failure");
                return;
            }

            CoreWebView2 core = web.CoreWebView2;
            CoreWebView2Settings s = core.Settings;
            s.AreDefaultContextMenusEnabled = false;
            s.AreDevToolsEnabled = false;
            s.IsStatusBarEnabled = false;
            s.IsZoomControlEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsPinchZoomEnabled = false;
            s.IsSwipeNavigationEnabled = false;
            s.IsGeneralAutofillEnabled = false;
            s.IsPasswordAutosaveEnabled = false;

            core.NewWindowRequested += (sender, a) =>
            {
                a.Handled = true;   // no popups: open the link in the same fullscreen view
                if (!string.IsNullOrEmpty(a.Uri)) core.Navigate(a.Uri);
            };
            core.DownloadStarting += (sender, a) => { a.Cancel = true; Log.Write("Blocked a download: " + a.DownloadOperation.Uri); };
            core.NavigationCompleted += OnNavigationCompleted;
            core.ProcessFailed += OnProcessFailed;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BlockFilePickerScript);
            if (!o.ShowCursor) await core.AddScriptToExecuteOnDocumentCreatedAsync(HideCursorScript);

            if (o.ReloadMinutes > 0) { reloadTimer.Interval = o.ReloadMinutes * 60000; reloadTimer.Start(); }
            if (!o.UrlFromCommandLine) WatchUrlFile();
            web.Focus();
            Navigate();
        }

        void Navigate()
        {
            if (web.CoreWebView2 == null) return;
            if (string.IsNullOrEmpty(o.Url))
            {
                ShowMessage("No URL configured", "Put this screen's link in url.txt next to KioskLauncher.exe, or pass it on the command line.");
                return;
            }
            messagePage = false;
            try { web.CoreWebView2.Navigate(o.Url); }
            catch (ArgumentException ex) { ShowMessage("Invalid URL", o.Url + " (" + ex.Message + ")"); }
        }

        void ShowMessage(string title, string text)
        {
            messagePage = true;
            web.CoreWebView2.NavigateToString(
                "<!doctype html><html><head><meta charset='utf-8'><style>html,body{margin:0;height:100%;background:#000;color:#8b95a3;" +
                "font-family:'Segoe UI',sans-serif;display:flex;align-items:center;justify-content:center;cursor:none}" +
                "div{text-align:center;max-width:70vw}h1{color:#e6e9ee;font-weight:600;font-size:3vw;margin:0 0 1vw}" +
                "p{font-size:1.5vw;margin:0}</style></head><body><div><h1>" + WebUtility.HtmlEncode(title) + "</h1><p>" +
                WebUtility.HtmlEncode(text) + "</p></div></body></html>");
        }

        int captureCount;

        async void CaptureSoon(string kind)
        {
            if (string.IsNullOrEmpty(o.CaptureDir)) return;
            try
            {
                await Task.Delay(1500);
                if (web.CoreWebView2 == null) return;
                Directory.CreateDirectory(o.CaptureDir);
                string path = Path.Combine(o.CaptureDir, string.Format("capture-{0}-{1:00}-{2}.png", Native.CurrentProcessId, ++captureCount, kind));
                using (var fs = File.Create(path))
                    await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
                Log.Write("Captured " + path + " (" + web.Width + "x" + web.Height + ")");
            }
            catch (Exception ex) { Log.Write("Capture failed: " + ex.Message); }
        }

        void OnNavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (messagePage) { CaptureSoon("message"); return; }
            bool serverError = e.IsSuccess && e.HttpStatusCode >= 500;
            if (e.IsSuccess && !serverError)
            {
                failures = 0;
                Log.Write("Page loaded: " + web.CoreWebView2.Source);
                CaptureSoon("page");
                return;
            }
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;

            failures++;
            string why = serverError ? "server error " + e.HttpStatusCode : Describe(e.WebErrorStatus);
            Log.Write("Page failed to load (" + why + "), attempt " + failures + ", retrying in " + o.RetrySeconds + " s");
            ShowMessage("Waiting for the network", "This screen reloads by itself. (" + why + ")");
            retryTimer.Interval = o.RetrySeconds * 1000;
            retryTimer.Start();
        }

        static string Describe(CoreWebView2WebErrorStatus s)
        {
            switch (s)
            {
                case CoreWebView2WebErrorStatus.HostNameNotResolved: return "no internet or DNS";
                case CoreWebView2WebErrorStatus.Disconnected: return "network disconnected";
                case CoreWebView2WebErrorStatus.Timeout: return "server timed out";
                case CoreWebView2WebErrorStatus.CannotConnect:
                case CoreWebView2WebErrorStatus.ConnectionAborted:
                case CoreWebView2WebErrorStatus.ConnectionReset:
                case CoreWebView2WebErrorStatus.Unknown: return "server not reachable";
                default: return s.ToString();
            }
        }

        void OnProcessFailed(object sender, CoreWebView2ProcessFailedEventArgs e)
        {
            Log.Write("WebView2 process failure: " + e.ProcessFailedKind);
            switch (e.ProcessFailedKind)
            {
                case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                    BeginInvoke((Action)(() => Quit(4, "browser process exited")));
                    break;
                case CoreWebView2ProcessFailedKind.RenderProcessExited:
                case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                case CoreWebView2ProcessFailedKind.FrameRenderProcessExited:
                    BeginInvoke((Action)(() =>
                    {
                        try { web.CoreWebView2.Reload(); }
                        catch { Quit(4, "reload after a page crash failed"); }
                    }));
                    break;
            }
        }

        void WatchUrlFile()
        {
            try
            {
                urlWatcher = new FileSystemWatcher(Program.AppDir, "url.txt")
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                    SynchronizingObject = this
                };
                urlWatcher.Changed += (s, e) => UrlFileChanged();
                urlWatcher.Created += (s, e) => UrlFileChanged();
                urlWatcher.Renamed += (s, e) => UrlFileChanged();
                urlWatcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) { Log.Write("url.txt watcher not started: " + ex.Message); }
        }

        void UrlFileChanged()
        {
            Thread.Sleep(200);   // let the editor finish writing
            string u = Program.ReadUrlFile();
            if (u == null || u == o.Url) return;
            Log.Write("url.txt changed, switching to " + u);
            o.Url = u;
            o.UrlSource = "url.txt";
            Navigate();
        }

        void Quit(int code, string why)
        {
            Log.Write("Screen closing: " + why);
            ExitCode = code;
            allowClose = true;
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!allowClose && o.Lockdown && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; return; }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (keyLock != null) keyLock.Dispose();
                if (urlWatcher != null) urlWatcher.Dispose();
                retryTimer.Dispose();
                reloadTimer.Dispose();
                exitTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // Blocks the keys that leave a fullscreen app: Windows key, Alt+Tab, Alt+Esc, Alt+F4, Alt+Space, Ctrl+Esc.
    // Ctrl+Alt+Shift+F12 is the maintenance key: the kiosk closes and Explorer starts.
    internal sealed class KeyboardLock : IDisposable
    {
        readonly Native.LowLevelKeyboardProc proc;
        readonly bool maintenanceKey;
        readonly Action onMaintenance;
        IntPtr hook;

        public KeyboardLock(bool maintenanceKey, Action onMaintenance)
        {
            this.maintenanceKey = maintenanceKey;
            this.onMaintenance = onMaintenance;
            proc = HookProc;
            using (Process p = Process.GetCurrentProcess())
            using (ProcessModule m = p.MainModule)
                hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, proc, Native.GetModuleHandle(m.ModuleName), 0);
            if (hook == IntPtr.Zero) Log.Write("Keyboard lock not installed, error " + Marshal.GetLastWin32Error());
        }

        static bool IsDown(Keys k) { return (Native.GetAsyncKeyState((int)k) & 0x8000) != 0; }

        IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var info = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                var key = (Keys)info.vkCode;
                bool alt = (info.flags & Native.LLKHF_ALTDOWN) != 0;
                bool ctrl = IsDown(Keys.ControlKey);
                bool keyDown = wParam == (IntPtr)Native.WM_KEYDOWN || wParam == (IntPtr)Native.WM_SYSKEYDOWN;

                if (maintenanceKey && keyDown && key == Keys.F12 && ctrl && alt && IsDown(Keys.ShiftKey))
                {
                    onMaintenance();
                    return (IntPtr)1;
                }
                if (key == Keys.LWin || key == Keys.RWin) return (IntPtr)1;
                if (alt && (key == Keys.Tab || key == Keys.Escape || key == Keys.F4 || key == Keys.Space)) return (IntPtr)1;
                if (ctrl && key == Keys.Escape) return (IntPtr)1;
            }
            return Native.CallNextHookEx(hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (hook != IntPtr.Zero) { Native.UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        }
    }

    internal static class Log
    {
        static readonly object Gate = new object();
        public static string PathName;

        public static void Write(string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + Native.CurrentProcessId + "] " + message + "\r\n";
            byte[] bytes = Encoding.UTF8.GetBytes(line);
            lock (Gate)
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        var fi = new FileInfo(PathName);
                        if (fi.Exists && fi.Length > 2000000)
                        {
                            File.Copy(PathName, PathName + ".old", true);
                            File.WriteAllText(PathName, "");
                        }
                        using (var fs = new FileStream(PathName, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                            fs.Write(bytes, 0, bytes.Length);
                        return;
                    }
                    catch (IOException) { Thread.Sleep(20); }
                    catch (UnauthorizedAccessException) { return; }
                }
            }
        }
    }

    internal static class Native
    {
        public const int WH_KEYBOARD_LL = 13;
        public const int WM_KEYDOWN = 0x0100;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const uint LLKHF_ALTDOWN = 0x20;
        public static readonly int CurrentProcessId = Process.GetCurrentProcess().Id;

        public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll")]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("kernel32.dll")]
        static extern uint SetThreadExecutionState(uint esFlags);

        // ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED: no sleep, no screen blanking while running.
        public static void KeepDisplayOn() { SetThreadExecutionState(0x80000000u | 0x00000001u | 0x00000002u); }
    }
}
