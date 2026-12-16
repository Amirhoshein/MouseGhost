using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// Mouse Ghost: ghostهای موس روی صفحه برای حس نرخ رفرش بالاتر
static class Program
{
    // ---------- تنظیمات (خودکار ذخیره می‌شن) ----------
    static readonly int[] BaseRates = { 120, 200, 240, 300, 360, 400, 480, 720, 960, 1000, 2000, 4000 };
    // گزینه‌های منو؛ نزدیک‌ترین گزینه به هرتز واقعی موس با خود اون عدد عوض می‌شه (مثلاً موس ۱۲۵ → گزینه‌ی ۱۲۰ می‌شه ۱۲۵)
    static readonly int[] RateOptions = (int[])BaseRates.Clone();
    const int DefaultHz = 400;
    const int MaxGhosts = 64;               // حداکثر موس اضافه (فریمی که چند نمونه با هم رسیده، ghost بیشتری لازم داره)
    static volatile int targetHz = DefaultHz;
    static volatile int monHzShared = 100;  // نرخ مانیتور (اندازه‌گیری‌شده توسط حلقه‌ی رندر)، برای فعال/غیرفعال کردن گزینه‌های منو
    static volatile bool interp = true;     // IBRS: درون‌یابی بین نمونه‌های واقعی، پیش‌فرض روشن
    static volatile bool enabled = true;    // «Turn off / Turn on» از منوی ترِی: خاموش = ghost و مخفی کردن موس غیرفعال، برنامه در ترِی می‌مونه (بعد از ری‌استارت همیشه روشنه)
    static int wantedHz = 0;                // نرخ دلخواه قبلی که با خاموش شدن IBRS مجبور شدیم پایین بیاریم؛ با روشن شدن دوباره‌ی IBRS برمی‌گرده
    static bool mouseAutoDone = false;      // تنظیم خودکار بر اساس هرتز موس (موس >۴۰۰ → ۴۰۰ هرتز و IBRS خاموش) یک بار انجام شده؟
    static volatile bool ghostOnly = true;  // موس واقعی نامرئی بشه و فقط ghostها (با یه ghost «سر») نشون داده بشن
    static bool startupInit = false;        // آیا «Start with Windows» یک بار به‌صورت پیش‌فرض روشن شده؟

    static readonly string CfgDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MouseGhost");
    static readonly string CfgFile = Path.Combine(CfgDir, "settings.ini");
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    static void LoadSettings()
    {
        try
        {
            if (!File.Exists(CfgFile)) return;
            foreach (string line in File.ReadAllLines(CfgFile))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();
                if (key == "hz")
                {
                    int hz;
                    if (int.TryParse(val, out hz) && (Array.IndexOf(BaseRates, hz) >= 0 || Array.IndexOf(StdRates, hz) >= 0)) targetHz = hz;
                }
                else if (key == "ibrs") interp = (val == "1");
                else if (key == "ghostonly") ghostOnly = (val == "1");
                else if (key == "mouseauto") mouseAutoDone = (val == "1");
                else if (key == "wanted") { int w; if (int.TryParse(val, out w) && w >= 0) wantedHz = w; }
                else if (key == "startupInit") startupInit = (val == "1");
            }
        }
        catch { }
    }

    static void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(CfgDir);
            File.WriteAllText(CfgFile, "hz=" + targetHz + "\r\nibrs=" + (interp ? "1" : "0") +
                "\r\nghostonly=" + (ghostOnly ? "1" : "0") +
                "\r\nmouseauto=" + (mouseAutoDone ? "1" : "0") +
                "\r\nwanted=" + wantedHz +
                "\r\nstartupInit=" + (startupInit ? "1" : "0") + "\r\n");
        }
        catch { }
    }

    // ---------- شروع با ویندوز: Task Scheduler با «Run with highest privileges» ----------
    // برنامه برای کار روی پنجره‌های admin خودش elevated اجرا می‌شه؛ ورودی Run رجیستری برای برنامه‌های
    // elevated اجرا نمی‌شه، ولی Task Scheduler بدون پرسیدن UAC موقع ورود به ویندوز اجراش می‌کنه.
    const string TaskName = "MouseGhost";

    static string RunSchtasks(string args, out int exitCode)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };
            using (Process p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                exitCode = p.ExitCode;
                return o;
            }
        }
        catch
        {
            exitCode = -1;
            return "";
        }
    }

    static bool GetStartup()
    {
        int ex;
        RunSchtasks("/Query /TN \"" + TaskName + "\"", out ex);
        return ex == 0;
    }

    static void RemoveLegacyRunKey()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (k != null) k.DeleteValue("MouseGhost", false);
        }
        catch { }
    }

    static bool IsDotnetHost(string exe)
    {
        return exe == null || Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
    }

    static string BuildTaskXml(string exe)
    {
        string user = System.Security.SecurityElement.Escape(Environment.UserDomainName + "\\" + Environment.UserName);
        string args = System.Security.SecurityElement.Escape("/c start \"\" \"" + exe + "\"");
        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
            "  <RegistrationInfo><Description>Mouse Ghost</Description></RegistrationInfo>\r\n" +
            "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + user + "</UserId></LogonTrigger></Triggers>\r\n" +
            "  <Principals><Principal id=\"Author\"><UserId>" + user + "</UserId>" +
            "<LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
            "  <Settings>\r\n" +
            "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
            "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
            "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
            "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
            "    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
            "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
            "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
            "    <Enabled>true</Enabled>\r\n" +
            "    <Hidden>false</Hidden>\r\n" +
            "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
            "    <WakeToRun>false</WakeToRun>\r\n" +
            "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
            "    <Priority>4</Priority>\r\n" +
            "  </Settings>\r\n" +
            // exe با UIAccess رو Task Scheduler مستقیم (CreateProcess) نمی‌تونه اجرا کنه («A referral was returned from the server»)؛
            // با «cmd /c start» از طریق شل (ShellExecute) اجرا می‌شه که هم برای UIAccess و هم برای برنامه‌ی admin درسته
            "  <Actions Context=\"Author\"><Exec><Command>cmd.exe</Command><Arguments>" + args + "</Arguments></Exec></Actions>\r\n" +
            "</Task>\r\n";
    }

    static void SetStartup(bool on)
    {
        RemoveLegacyRunKey();
        int ex;
        if (!on)
        {
            RunSchtasks("/Delete /TN \"" + TaskName + "\" /F", out ex);
            return;
        }

        string exe = Application.ExecutablePath;
        if (IsDotnetHost(exe)) return; // موقع «dotnet run» مسیر exe واقعی برنامه نیست

        string xmlPath = Path.Combine(Path.GetTempPath(), "MouseGhost_task.xml");
        try
        {
            File.WriteAllText(xmlPath, BuildTaskXml(exe), Encoding.Unicode);
            RunSchtasks("/Create /TN \"" + TaskName + "\" /XML \"" + xmlPath + "\" /F", out ex);
        }
        catch { }
        finally
        {
            try { File.Delete(xmlPath); } catch { }
        }
    }

    // اگه exe جابه‌جا شده باشه، مسیر task رو به‌روز می‌کنه
    static void RefreshStartupPath()
    {
        string exe = Application.ExecutablePath;
        if (IsDotnetHost(exe)) return;
        int ex;
        string xml = RunSchtasks("/Query /TN \"" + TaskName + "\" /XML", out ex);
        if (ex != 0) return; // استارتاپ فعال نیست
        if (!xml.Contains(System.Security.SecurityElement.Escape(exe)) || !xml.Contains("cmd.exe")) SetStartup(true);
    }

    static Icon LoadAppIcon()
    {
        try
        {
            using (Stream st = Assembly.GetExecutingAssembly().GetManifestResourceStream("MouseGhost.ico"))
                if (st != null) return new Icon(st, SystemInformation.SmallIconSize);
        }
        catch { }
        return SystemIcons.Application;
    }

    // ---------- تاریخچه نمونه‌های واقعی موس (حلقه‌ای) ----------
    const int HistSize = 4096;
    static readonly long[] hTime = new long[HistSize];
    static readonly int[] hX = new int[HistSize];
    static readonly int[] hY = new int[HistSize];
    static int hHead = -1;
    static int hCount = 0;
    static readonly object hLock = new object();

    static LowLevelProc hookProc = HookCallback;
    static IntPtr hook = IntPtr.Zero;
    static volatile bool running = true;
    static Mutex single;

    static volatile int hotX, hotY;   // hotspot شکل فعلی موس
    static int testMode;              // آزمایشی: --t1 .. --t6 (فقط برای پیدا کردن منبع مصرف DWM؛ توضیحش در run-test.bat)
    static bool oneWin;               // حالت «یک پنجره» (آرگومان --onewin): همه‌ی ghostها روی یک پنجره‌ی کوچک کشیده می‌شن
    static Bitmap sharedBase;         // bitmap شکل فعلی موس (مشترک بین همه ghostها)

    static System.IO.StreamWriter logW;   // فقط با آرگومان --log فعال می‌شه

    // لاگ خطا: %AppData%\MouseGhost\crash.log
    static readonly object crashLock = new object();
    static string TrayTitle(int hz)
    {
        return enabled ? "Mouse Ghost - " + hz + " Hz" : "Mouse Ghost - Off";
    }

    static void LogCrash(string where, object ex)
    {
        try
        {
            lock (crashLock)
            {
                Directory.CreateDirectory(CfgDir);
                File.AppendAllText(Path.Combine(CfgDir, "crash.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + where + "]\r\n" + ex + "\r\n\r\n");
            }
        }
        catch { }
    }

    [STAThread]
    static void Main(string[] args)
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) =>
        {
            LogCrash("ui-thread", e.Exception);
            if (IsHandleExhaustion(e.Exception)) RequestRestart("handle exhaustion");
        };
        // حالت نگهبان: اگه برنامه‌ی اصلی بدون خروج درست (مثلاً Kill از Task Manager) بسته بشه، موس‌های سیستم رو برمی‌گردونه
        int wi = Array.IndexOf(args, "--cursor-watch");
        if (wi >= 0)
        {
            int wpid;
            if (wi + 1 < args.Length && int.TryParse(args[wi + 1], out wpid))
            {
                try { using (Process wp = Process.GetProcessById(wpid)) wp.WaitForExit(); } catch { }
                // چند بار تلاش می‌کنیم: موقع تغییر مانیتور یا UAC ممکنه بار اول اثر نکنه
                for (int i = 0; i < 4; i++)
                {
                    RestoreSystemCursors();
                    Thread.Sleep(700);
                }
                LogCrash("watcher", "main process " + wpid + " ended; cursors restored");
            }
            return;
        }

        SetProcessDPIAware();
        Application.EnableVisualStyles();

        // اگه نسخه‌ی قبلی به خاطر پر شدن handleهای ویندوز خودش رو ری‌استارت کرده، صبر می‌کنیم کامل بسته بشه
        int ri = Array.IndexOf(args, "--restart-wait");
        if (ri >= 0 && ri + 1 < args.Length)
        {
            int rpid;
            if (int.TryParse(args[ri + 1], out rpid))
            {
                try { using (Process rp = Process.GetProcessById(rpid)) rp.WaitForExit(10000); } catch { }
            }
        }

        int ssi = Array.IndexOf(args, "--set-startup");
        if (ssi >= 0 && ssi + 1 < args.Length)
        {
            // فقط برای نصب‌کننده/حذف‌کننده: «Start with Windows» رو روشن/خاموش می‌کنه و بلافاصله خارج می‌شه
            SetStartup(args[ssi + 1] == "on");
            return;
        }

        bool first;
        single = new Mutex(true, "MouseGhost_SingleInstance", out first);
        if (!first)
        {
            MessageBox.Show("Mouse Ghost is already running. Exit it from the tray icon first.");
            return;
        }

        LoadSettings();
        try
        {
            // اگه از Task Scheduler با اولویت «پایین‌تر از معمولی» اجرا شده (تسک‌های قدیمی)، به معمولی برگردون؛ این برنامه به زمان‌بندی دقیق حساسه
            Process me = Process.GetCurrentProcess();
            if (me.PriorityClass == ProcessPriorityClass.BelowNormal || me.PriorityClass == ProcessPriorityClass.Idle)
                me.PriorityClass = ProcessPriorityClass.Normal;
        }
        catch { }
        RestoreSystemCursors(); // اگه دفعه‌ی قبل برنامه وسط «موس نامرئی» بسته شده بود، موس سیستم رو سالم می‌کنه
        SystemEvents.SessionEnding += (s, e) => RestoreSystemCursors();
        SystemEvents.DisplaySettingsChanged += (s, e) => { displayChanged = true; LogCrash("display", "settings changed"); };
        AppDomain.CurrentDomain.ProcessExit += (s, e) => RestoreSystemCursors();
        AppDomain.CurrentDomain.UnhandledException += (s, e) => { LogCrash("unhandled", e.ExceptionObject); RestoreSystemCursors(); };
        if (Array.IndexOf(args, "--log") >= 0)
        {
            try
            {
                Directory.CreateDirectory(CfgDir);
                logW = new StreamWriter(Path.Combine(CfgDir, "log.csv"), false);
                logW.WriteLine("ms,monHz,targetHz,ibrs,n,c,intervalMs,frameMs,samples,hdwpFailed,d");
            }
            catch { logW = null; }
        }
        oneWin = Array.IndexOf(args, "--onewin") >= 0;
        for (int ti = 1; ti <= 6; ti++) if (Array.IndexOf(args, "--t" + ti) >= 0) testMode = ti;
        try
        {
            // نصب‌کننده یک فایل onewin.flag کنار exe می‌ذاره تا بدون آرگومان هم (مثلاً از استارتاپ ویندوز) حالت یک پنجره فعال بشه
            string flagFile = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "onewin.flag");
            if (File.Exists(flagFile)) oneWin = true;
        }
        catch { }
        LogCrash("start", "exe=" + Application.ExecutablePath + " args=" + string.Join(" ", args) + " oneWin=" + oneWin);
        ThreadPool.QueueUserWorkItem(_ =>
        {
            RemoveLegacyRunKey();
            if (!startupInit)
            {
                // اولین اجرا: «Start with Windows» به‌صورت پیش‌فرض روشن می‌شه (بعدش کاربر هر وقت خواست خاموشش می‌کنه)
                startupInit = true;
                SetStartup(true);
                SaveSettings();
            }
            else RefreshStartupPath();
        });

        Bitmap bmp;
        IntPtr hCur = LoadCursor(IntPtr.Zero, new IntPtr(32512)); // IDC_ARROW
        using (Icon ic = Icon.FromHandle(hCur)) bmp = ic.ToBitmap();
        sharedBase = bmp;

        GhostWindow[] ghosts;
        if (oneWin)
        {
            // حالت «یک پنجره»: فقط یک پنجره‌ی layered؛ همه‌ی ghostها و ghost «سر» روی bitmap همین پنجره کشیده می‌شن
            ghosts = new GhostWindow[1];
            ghosts[0] = new GhostWindow(bmp, true);
            ghosts[0].Show();
            headWin = ghosts[0];
        }
        else
        {
            ghosts = new GhostWindow[MaxGhosts];
            for (int i = 0; i < MaxGhosts; i++)
            {
                ghosts[i] = new GhostWindow(bmp);
                ghosts[i].Show();
            }
            headWin = new GhostWindow(bmp);   // ghost «سر»: جای موس واقعی وقتی نامرئیه
            headWin.Show();
        }

        // هوک موس روی ترد جدا با اولویت بالا
        var hookThread = new Thread(HookThread) { IsBackground = true, Priority = ThreadPriority.Highest };
        hookThread.Start();

        // ---------- آیکون و منوی ترِی ----------
        var tray = new NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = TrayTitle(targetHz),
            Visible = true
        };

        var menu = new ContextMenuStrip();

        // Mouse refresh rate
        var rateMenu = new ToolStripMenuItem("Mouse refresh rate");
        var rateItems = new ToolStripMenuItem[RateOptions.Length];
        for (int i = 0; i < RateOptions.Length; i++)
        {
            int idx = i;
            var it = new ToolStripMenuItem(RateOptions[i] + " Hz") { Checked = (RateOptions[i] == targetHz) };
            it.Click += (s, e) =>
            {
                int hz = RateOptions[idx];
                targetHz = hz;
                wantedHz = 0; // انتخاب دستی، نرخ یادآوری‌شده‌ی قبلی رو لغو می‌کنه
                foreach (var o in rateItems) o.Checked = (o == it);
                tray.Text = TrayTitle(hz);
                SaveSettings();
            };
            rateItems[i] = it;
            rateMenu.DropDownItems.Add(it);
        }

        Action refreshRates = null; // پایین‌تر مقدار می‌گیره (IBRS هم صداش می‌زنه)

        // Settings
        var settingsMenu = new ToolStripMenuItem("Settings");
        var startupItem = new ToolStripMenuItem("Start with Windows");
        startupItem.Click += (s, e) =>
        {
            SetStartup(!GetStartup());
            startupItem.Checked = GetStartup();
        };
        var ibrsItem = new ToolStripMenuItem("Interpolate between real samples (IBRS)") { Checked = interp };
        ibrsItem.Click += (s, e) =>
        {
            interp = !interp;
            ibrsItem.Checked = interp;
            SaveSettings();
            if (refreshRates != null) refreshRates();
        };
        var ghostOnlyItem = new ToolStripMenuItem("Hide real cursor (ghosts only)") { Checked = ghostOnly };
        ghostOnlyItem.Click += (s, e) =>
        {
            ghostOnly = !ghostOnly;
            ghostOnlyItem.Checked = ghostOnly;
            if (ghostOnly) StartCursorWatcher();
            SaveSettings();
        };
        settingsMenu.DropDownOpening += (s, e) => { startupItem.Checked = GetStartup(); };
        settingsMenu.DropDownItems.Add(startupItem);
        settingsMenu.DropDownItems.Add(ibrsItem);
        settingsMenu.DropDownItems.Add(ghostOnlyItem);
        if (ghostOnly) StartCursorWatcher();

        // گزینه‌های نرخ:
        //  - نرخ‌های ≤ هرتز مانیتور همیشه غیرفعالن (ghost اضافه‌ای نمی‌سازن)
        //  - وقتی IBRS خاموشه، نرخ‌های بالاتر از هرتز موس هم غیرفعالن (بدون درون‌یابی نمونه‌ی واقعی بیشتری نداریم)
        // اگه نرخ انتخاب‌شده غیرفعال شد، به بالاترین گزینه‌ی مجاز تغییر می‌کنه.
        refreshRates = () =>
        {
            int mon = monHzShared;
            int mouse = DetectedMouseHz();

            // نزدیک‌ترین گزینه به هرتز واقعی موس رو با همون عدد جایگزین کن (اگه عدد موس خودش جزو گزینه‌ها نیست)
            if (mouse > 0)
            {
                int near = 0;
                for (int i = 1; i < BaseRates.Length; i++)
                    if (Math.Abs(BaseRates[i] - mouse) < Math.Abs(BaseRates[near] - mouse)) near = i;
                for (int i = 0; i < BaseRates.Length; i++)
                {
                    int want = (i == near && Array.IndexOf(BaseRates, mouse) < 0) ? mouse : BaseRates[i];
                    if (RateOptions[i] == want) continue;
                    bool wasSel = (RateOptions[i] == targetHz);
                    RateOptions[i] = want;
                    rateItems[i].Text = want + " Hz";
                    if (wasSel) { targetHz = want; SaveSettings(); }
                }
                for (int i = 0; i < rateItems.Length; i++) rateItems[i].Checked = (RateOptions[i] == targetHz);
                tray.Text = TrayTitle(targetHz);
            }

            bool limitByMouse = !interp && mouse > 0;
            int best = -1;
            for (int i = 0; i < RateOptions.Length; i++)
            {
                int hz = RateOptions[i];
                bool ok = hz > mon && (!limitByMouse || hz <= mouse);
                rateItems[i].Enabled = ok;
                if (ok) best = i;
            }
            // نرخی که قبلاً مجبور شدیم ازش پایین بیایم (مثلاً با خاموش کردن IBRS) دوباره مجازه؟ برش می‌گردونیم
            if (wantedHz > 0)
            {
                int wIdx = Array.IndexOf(RateOptions, wantedHz);
                if (wIdx >= 0 && rateItems[wIdx].Enabled)
                {
                    targetHz = wantedHz;
                    wantedHz = 0;
                    for (int i = 0; i < rateItems.Length; i++) rateItems[i].Checked = (i == wIdx);
                    tray.Text = TrayTitle(targetHz);
                    SaveSettings();
                }
            }
            int cur = Array.IndexOf(RateOptions, targetHz);
            if (best >= 0 && (cur < 0 || !rateItems[cur].Enabled))
            {
                if (cur >= 0 && wantedHz == 0) wantedHz = targetHz; // یادآوری نرخی که مجبور شدیم ازش پایین بیایم
                targetHz = RateOptions[best];
                for (int i = 0; i < rateItems.Length; i++) rateItems[i].Checked = (i == best);
                tray.Text = TrayTitle(targetHz);
                SaveSettings();
            }
        };
        rateMenu.DropDownOpening += (s, e) => refreshRates();

        // یک بار بعد از تشخیص هرتز موس: اگه موس بیشتر از ۴۰۰ هرتز بود، نرخ ۴۰۰ و IBRS خاموش
        var autoTimer = new System.Windows.Forms.Timer { Interval = 500 };
        autoTimer.Tick += (s, e) =>
        {
            if (mouseAutoDone) { autoTimer.Stop(); return; }
            int mh = DetectedMouseHz();
            if (mh <= 0) return;
            mouseAutoDone = true;
            if (mh > 400)
            {
                interp = false;
                ibrsItem.Checked = false;
                targetHz = 400;
                wantedHz = 0;
            }
            SaveSettings();
            refreshRates();
            autoTimer.Stop();
        };
        autoTimer.Start();

        // نگهبان handleهای ویندوز: هر ۵ ثانیه تعداد USER/GDI object های پروسه رو می‌خونه. ویندوز برای هر پروسه سقف ۱۰۰۰۰ تا داره؛
        // اگه به ۷۰۰۰ برسه (یعنی یه جا نشت داریم) قبل از کرش، برنامه تمیز بسته و دوباره اجرا می‌شه.
        // رشد غیرعادی هم توی %AppData%\MouseGhost\crash.log ثبت می‌شه تا منبع نشت پیدا بشه.
        int lastLoggedUser = 0;
        var guiTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        guiTimer.Tick += (s, e) =>
        {
            try
            {
                IntPtr self = GetCurrentProcess();
                int u = (int)GetGuiResources(self, 1); // GR_USEROBJECTS
                int g = (int)GetGuiResources(self, 0); // GR_GDIOBJECTS
                if (u >= lastLoggedUser + 300 || (lastLoggedUser > 0 && u < lastLoggedUser - 300))
                {
                    lastLoggedUser = u;
                    LogCrash("gui-handles", "USER=" + u + " GDI=" + g + " hideCycles=" + hideCycles + " restoreCycles=" + restoreCycles);
                }
                if (ghostOnly) StartCursorWatcher(); // اگه نگهبان بسته شده بود دوباره اجراش کن
                if (u > 7000 || g > 7000) RequestRestart("USER=" + u + " GDI=" + g);
            }
            catch { }
        };
        guiTimer.Start();

        menu.Items.Add(rateMenu);
        menu.Items.Add(settingsMenu);
        menu.Items.Add(new ToolStripSeparator());

        // اطلاعات موس (فقط نمایشی، خاکستری)
        var infoItem = new ToolStripMenuItem(MouseInfoText()) { Enabled = false, ForeColor = Color.Gray };
        menu.Opening += (s, e) => { infoItem.Text = MouseInfoText(); };
        menu.Items.Add(infoItem);

        // خاموش/روشن کردن موقت اثر برنامه بدون بستنش (برنامه در ترِی می‌مونه؛ بعد از ری‌استارت ویندوز همیشه روشن شروع می‌شه)
        // وقتی خاموشه همه‌ی گزینه‌ها جز Turn on و Exit خاکستری (غیرفعال) می‌شن. وضعیت ذخیره نمی‌شه: با هر بار اجرای برنامه، روشنه.
        ToolStripItem exitItem = null;
        var toggleItem = new ToolStripMenuItem("Turn off");
        toggleItem.Click += (s, e) =>
        {
            enabled = !enabled;
            toggleItem.Text = enabled ? "Turn off" : "Turn on";
            tray.Text = TrayTitle(targetHz);
            foreach (ToolStripItem it in menu.Items)
            {
                if (it == toggleItem || it == exitItem || it == infoItem || it is ToolStripSeparator) continue;
                it.Enabled = enabled;
            }
        };
        menu.Items.Add(toggleItem);
        exitItem = menu.Items.Add("Exit", null, (s, e) => Application.Exit());
        tray.ContextMenuStrip = menu;

        // برای فهمیدن اسم موسی که الان حرکت می‌کنه (Raw Input)
        var rawWin = new RawMouseWindow();

        var renderThread = new Thread(() =>
        {
            // اگه حلقه‌ی رندر خطا بده لاگ می‌شه و دوباره راه می‌افته (برنامه نمی‌میره)
            while (running)
            {
                try { RenderLoop(ghosts); }
                catch (Exception ex) { RestoreSystemCursors(); LogCrash("render", ex); Thread.Sleep(1000); }
            }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        renderThread.Start();

        Application.Run();

        running = false;
        try { renderThread.Join(500); } catch { }
        RestoreSystemCursors();
        try { if (cursorWatcher != null && !cursorWatcher.HasExited) cursorWatcher.Kill(); } catch { }
        if (restartRequested) RestartSelf();
        try { rawWin.DestroyHandle(); } catch { }
        UnhookWindowsHookEx(hook);
        tray.Visible = false;
        tray.Dispose();
    }

    static volatile bool displayChanged = false;
    static volatile bool restartRequested = false;
    static int hideCycles = 0, restoreCycles = 0;

    static bool IsHandleExhaustion(Exception ex)
    {
        for (Exception e = ex; e != null; e = e.InnerException)
        {
            var w = e as System.ComponentModel.Win32Exception;
            if (w != null && w.NativeErrorCode == 1158) return true; // ERROR_NO_MORE_USER_HANDLES
            if (e.Message != null && e.Message.IndexOf("Error creating window handle", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        }
        return false;
    }

    static void RequestRestart(string why)
    {
        if (restartRequested) return;
        restartRequested = true;
        LogCrash("restart", why);
        try { Application.Exit(); } catch { }
    }

    static void RestartSelf()
    {
        try
        {
            string exe = Application.ExecutablePath;
            if (IsDotnetHost(exe)) return;
            Process.Start(new ProcessStartInfo(exe, "--restart-wait " + Process.GetCurrentProcess().Id + (oneWin ? " --onewin" : "")) { UseShellExecute = false });
        }
        catch (Exception ex) { LogCrash("restart-failed", ex); }
    }

    static void HookThread()
    {
        try
        {
            hook = SetWindowsHookEx(14, hookProc, GetModuleHandle(null), 0);
            MSG msg;
            while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0) { }
        }
        catch (Exception ex) { LogCrash("hook-thread", ex); }
    }

    // زمان نمونه‌ها: زمان رسیدن به هوک جیتر داره (گاهی چند نمونه با هم می‌رسن، بعدش فاصله می‌افته).
    // یه زمان‌بندی صاف می‌سازیم که فاصله‌ی متوسط واقعی نمونه‌ها (مثلاً ۸ms برای موس ۱۲۵Hz) رو دنبال کنه.
    static double tsPeriod = 0;      // فاصله‌ی متوسط بین نمونه‌ها (تیک)
    static double tsPred = 0;        // زمان صاف‌شده‌ی نمونه‌ی قبلی
    static long tsArrival = 0;       // زمان واقعی رسیدن نمونه‌ی قبلی
    static long tsLast = 0;          // آخرین زمان خروجی (همیشه اکیداً صعودی)
    static int tsCount = 0;          // تعداد فاصله‌های ثبت‌شده در میانگین (برای هم‌گرایی سریع اول کار)
    static long lastArrival = 0;     // زمان واقعی آخرین نمونه (برای تشخیص ثابت بودن موس)

    static long SmoothSampleTime(long now)
    {
        double freq = Stopwatch.Frequency;
        Interlocked.Exchange(ref lastArrival, now);
        if (tsArrival == 0)
        {
            tsArrival = now;
            tsPeriod = 0;
            tsPred = now;
            tsLast = now;
            tsCount = 0;
            return now;
        }

        double gap = now - tsArrival;
        tsArrival = now;
        bool resumed = gap >= 0.02 * freq; // مکث موس: توی میانگین نمی‌ره
        if (!resumed)
        {
            // چند نمونه‌ی اول میانگین ساده (سریع هم‌گرا می‌شه)، بعدش میانگین نمایی
            tsCount++;
            double a = Math.Max(0.05, 1.0 / tsCount);
            tsPeriod = tsCount == 1 ? gap : tsPeriod * (1 - a) + gap * a;
        }
        if (tsPeriod < freq / 20000.0) tsPeriod = freq / 20000.0; // حداقل ۵۰ میکروثانیه

        double ts;
        if (resumed || tsCount < 4)
        {
            ts = now; // هنوز تخمین قابل اعتماد نداریم یا موس بعد از مکث شروع شده
        }
        else
        {
            double pred = tsPred + tsPeriod;
            double thr = Math.Max(2 * tsPeriod, 0.003 * freq);
            if (Math.Abs(now - pred) > thr) ts = now;      // خیلی دورتر از انتظار: به زمان واقعی بپر
            else ts = pred + (now - pred) * 0.25;          // اصلاح ملایم به سمت زمان واقعی
        }
        tsPred = ts;

        long lt = (long)Math.Round(ts);
        if (lt <= tsLast) lt = tsLast + 1;
        tsLast = lt;
        return lt;
    }

    static int hookErrors = 0;

    static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        // خطا داخل callback هوک باعث کرش کامل با کد 0xC000041D می‌شه؛ پس هیچ خطایی نباید ازش بیرون بزنه
        try
        {
            if (nCode >= 0 && (int)wParam == 0x0200) // WM_MOUSEMOVE: هر گزارش واقعی موس
            {
                // x, y, mouseData, flags از خود حافظه خونده می‌شن (بدون boxing؛ هر حرکت موس یک allocation کمتر)
                var d = new MSLLHOOKSTRUCT
                {
                    x = Marshal.ReadInt32(lParam, 0),
                    y = Marshal.ReadInt32(lParam, 4),
                    mouseData = (uint)Marshal.ReadInt32(lParam, 8),
                    flags = (uint)Marshal.ReadInt32(lParam, 12),
                };
                long now = Stopwatch.GetTimestamp();
                if ((d.flags & 1) == 0) MeasureRate(now); // LLMHF_INJECTED رو حساب نکن
                lock (hLock)
                {
                    hHead = (hHead + 1) % HistSize;
                    hTime[hHead] = SmoothSampleTime(now);
                    hX[hHead] = d.x;
                    hY[hHead] = d.y;
                    if (hCount < HistSize) hCount++;
                }
            }
        }
        catch (Exception ex)
        {
            if (Interlocked.Increment(ref hookErrors) <= 20) LogCrash("hook-callback", ex);
        }
        return CallNextHookEx(hook, nCode, wParam, lParam);
    }

    // ---------- اندازه‌گیری حداکثر نرخ گزارش (Hz) موس ----------
    static readonly int[] StdRates = { 100, 125, 250, 500, 800, 1000, 2000, 4000, 8000 };
    static readonly int[] rateVotes = new int[StdRates.Length]; // چند پنجره‌ی اندازه‌گیری به هر نرخ استاندارد نزدیک بودن
    static long mLast, mStart;
    static int mCount;
    static readonly object mLock = new object();
    static readonly System.Collections.Generic.Dictionary<long, int> devMax = new System.Collections.Generic.Dictionary<long, int>();
    static readonly System.Collections.Generic.Dictionary<long, string> devName = new System.Collections.Generic.Dictionary<long, string>();
    static long curDev = 0;     // آخرین موسی که حرکت داده شده (از Raw Input)
    static int anyMax = 0;      // بالاترین نرخ دیده‌شده وقتی هنوز دستگاه مشخص نیست

    // داخل هوک صدا زده می‌شه؛ سبک نگهش داریم
    static void MeasureRate(long now)
    {
        double freq = Stopwatch.Frequency;
        if (mLast != 0 && now - mLast > 0.02 * freq) { mCount = 0; mStart = 0; } // حرکت قطع شده، پنجره از نو
        mLast = now;
        if (mCount == 0) { mStart = now; mCount = 1; return; }
        mCount++;
        double span = (now - mStart) / freq;
        if (span < 0.1) return;                 // پنجره‌ی ۱۰۰ میلی‌ثانیه‌ای از حرکت پیوسته
        double rate = (mCount - 1) / span;
        mCount = 0; mStart = 0;

        // نزدیک‌ترین نرخ استاندارد (اگه تا ۸٪ نزدیک بود)
        int best = -1; double bestErr = 0.08;
        for (int i = 0; i < StdRates.Length; i++)
        {
            double err = Math.Abs(rate - StdRates[i]) / StdRates[i];
            if (err < bestErr) { bestErr = err; best = i; }
        }
        if (best < 0) return;

        lock (mLock)
        {
            // برای اینکه یه نوسان لحظه‌ای نتیجه رو خراب نکنه، یه نرخ باید حداقل ۳ بار دیده بشه
            int votes = ++rateVotes[best];
            if (votes >= 3)
            {
                int hz = StdRates[best];
                if (hz > anyMax) anyMax = hz;
                if (curDev != 0)
                {
                    int old;
                    if (!devMax.TryGetValue(curDev, out old) || hz > old) devMax[curDev] = hz;
                }
            }
        }
    }

    // بالاترین نرخ تشخیص‌داده‌شده‌ی موس (۰ = هنوز تشخیص داده نشده)
    static int DetectedMouseHz()
    {
        int hz = 0;
        lock (mLock)
        {
            if (curDev != 0) devMax.TryGetValue(curDev, out hz);
            if (hz == 0) hz = anyMax;
        }
        return hz;
    }

    // آخر عدد صفر باشه: 125 -> 120
    static int RoundDown10(int hz) { return hz / 10 * 10; }

    static string MouseInfoText()
    {
        int hz = 0; string name = null;
        lock (mLock)
        {
            if (curDev != 0)
            {
                devMax.TryGetValue(curDev, out hz);
                devName.TryGetValue(curDev, out name);
            }
            if (hz == 0) hz = anyMax;
        }
        if (hz == 0) return "Your mouse: move it to detect Hz";
        if (!string.IsNullOrEmpty(name))
        {
            if (name.Length > 30) name = name.Substring(0, 30).TrimEnd() + "...";
            return name + " - " + hz + " Hz";
        }
        return "Your mouse is " + hz + " Hz";
    }

    static string QueryDeviceName(IntPtr hDevice)
    {
        try
        {
            uint size = 0;
            GetRawInputDeviceInfo(hDevice, 0x20000007, IntPtr.Zero, ref size); // RIDI_DEVICENAME
            if (size == 0) return null;
            IntPtr buf = Marshal.AllocHGlobal((int)size * 2 + 2);
            try
            {
                if (GetRawInputDeviceInfo(hDevice, 0x20000007, buf, ref size) == unchecked((uint)-1)) return null;
                string path = Marshal.PtrToStringUni(buf);
                if (string.IsNullOrEmpty(path)) return null;
                IntPtr h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); // بدون دسترسی خواندن/نوشتن، فقط پرس‌وجو
                if (h == new IntPtr(-1)) return null;
                try
                {
                    var sb = new StringBuilder(256);
                    string prod = HidD_GetProductString(h, sb, 512) ? sb.ToString().Trim() : "";
                    if (prod.Length == 0) return null;
                    // اسم‌های عمومی که چیزی به کاربر نمی‌گن
                    string low = prod.ToLowerInvariant();
                    if (low == "usb input device" || low.StartsWith("hid-compliant") || low == "usb device") return null;
                    return prod;
                }
                finally { CloseHandle(h); }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return null; }
    }

    // پنجره‌ی message-only برای گرفتن WM_INPUT و فهمیدن کدوم موس حرکت می‌کنه
    sealed class RawMouseWindow : NativeWindow
    {
        public RawMouseWindow()
        {
            var cp = new CreateParams { Parent = new IntPtr(-3) }; // HWND_MESSAGE
            CreateHandle(cp);
            var rid = new RAWINPUTDEVICE { usUsagePage = 1, usUsage = 2, dwFlags = 0x00000100, hwndTarget = Handle }; // RIDEV_INPUTSINK
            RegisterRawInputDevices(new[] { rid }, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x00FF) // WM_INPUT
            {
                try
                {
                    RAWINPUTHEADER hdr;
                    uint sz = (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER));
                    if (GetRawInputData(m.LParam, 0x10000005, out hdr, ref sz, sz) != unchecked((uint)-1) && hdr.dwType == 0)
                    {
                        long dev = hdr.hDevice.ToInt64();
                        if (dev != curDev)
                        {
                            string nm = null;
                            bool known;
                            lock (mLock) known = devName.ContainsKey(dev);
                            if (!known) nm = QueryDeviceName(hdr.hDevice);
                            lock (mLock)
                            {
                                if (!known) devName[dev] = nm;
                                curDev = dev;
                                for (int i = 0; i < rateVotes.Length; i++) rateVotes[i] = 0; // موس عوض شد، رأی‌ها از نو
                            }
                        }
                    }
                }
                catch { }
            }
            base.WndProc(ref m);
        }
    }

    // ---------- snapshot نمونه‌ها برای یک فریم ----------
    static readonly long[] sT = new long[256];
    static readonly int[] sX = new int[256];
    static readonly int[] sY = new int[256];
    static int sN; // sT[0] قدیمی‌ترین، sT[sN-1] جدیدترین

    static void Snapshot()
    {
        lock (hLock)
        {
            int c = Math.Min(hCount, sT.Length);
            sN = c;
            for (int n = 0; n < c; n++)
            {
                int idx = (hHead - (c - 1 - n) + HistSize) % HistSize;
                sT[n] = hTime[idx]; sX[n] = hX[idx]; sY[n] = hY[idx];
            }
        }
    }

    // نزدیک‌ترین نمونه واقعی به زمان t
    static int Nearest(long t)
    {
        int j = sN - 1;
        while (j > 0 && sT[j] > t) j--;
        if (j < sN - 1 && (t - sT[j]) > (sT[j + 1] - t)) j++;
        return j;
    }

    // درون‌یابی گرد (IBRS): منحنی Catmull-Rom بین دو نمونه‌ی واقعی اطراف t.
    // فقط از نمونه‌های موجود استفاده می‌کنه (آینده رو پیش‌بینی نمی‌کنه). اگه بین نمونه‌ها مکث طولانی باشه
    // (موس وایساده بوده)، مماس اون سمت از همسایه‌ی مکث‌دار گرفته نمی‌شه.
    static void Spline(long t, out double x, out double y)
    {
        int last = sN - 1;
        if (last < 1 || t >= sT[last]) { x = sX[last]; y = sY[last]; return; }
        if (t <= sT[0]) { x = sX[0]; y = sY[0]; return; }

        // پیدا کردن j که sT[j] <= t < sT[j+1]
        int j = last - 1;
        while (j > 0 && sT[j] > t) j--;

        double h = sT[j + 1] - sT[j];
        if (h <= 0) { x = sX[j + 1]; y = sY[j + 1]; return; }
        if (h > 0.03 * Stopwatch.Frequency) { x = sX[j]; y = sY[j]; return; } // مکث: موس تا نمونه‌ی بعدی همون‌جا بوده
        double s = (t - sT[j]) / h;
        double s2 = s * s, s3 = s2 * s;

        long gapLimit = (long)(0.03 * Stopwatch.Frequency);
        bool hasP0 = j > 0 && (sT[j] - sT[j - 1]) <= gapLimit;
        bool hasP3 = j + 2 <= last && (sT[j + 2] - sT[j + 1]) <= gapLimit;

        double p1x = sX[j], p1y = sY[j], p2x = sX[j + 1], p2y = sY[j + 1];
        double d1x = p2x - p1x, d1y = p2y - p1y;

        // مماس ابتدای قطعه
        double m1x, m1y;
        if (hasP0) { m1x = (p2x - sX[j - 1]) * 0.5; m1y = (p2y - sY[j - 1]) * 0.5; }
        else { m1x = d1x; m1y = d1y; }

        // مماس انتهای قطعه
        double m2x, m2y;
        if (hasP3) { m2x = (sX[j + 2] - p1x) * 0.5; m2y = (sY[j + 2] - p1y) * 0.5; }
        else if (hasP0)
        {
            // جدیدترین قطعه: نمونه‌ی بعدی نداریم. از شتاب دو قطعه‌ی اخیر برای مماس استفاده می‌کنیم
            double d0x = p1x - sX[j - 1], d0y = p1y - sY[j - 1];
            m2x = 1.5 * d1x - 0.5 * d0x; m2y = 1.5 * d1y - 0.5 * d0y;
            double len = Math.Sqrt(m2x * m2x + m2y * m2y);
            double lim = 2.0 * Math.Sqrt(d1x * d1x + d1y * d1y);
            if (len > lim && len > 0) { double k = lim / len; m2x *= k; m2y *= k; }
        }
        else { m2x = d1x; m2y = d1y; }

        double h00 = 2 * s3 - 3 * s2 + 1;
        double h10 = s3 - 2 * s2 + s;
        double h01 = -2 * s3 + 3 * s2;
        double h11 = s3 - s2;

        x = h00 * p1x + h10 * m1x + h01 * p2x + h11 * m2x;
        y = h00 * p1y + h10 * m1y + h01 * p2y + h11 * m2y;
    }

    static void RenderLoop(GhostWindow[] ghosts)
    {
        double freq = Stopwatch.Frequency;
        double frameDt = 0.01 * freq;
        double monHz = 100;
        int ghostCap = oneWin ? MaxGhosts : ghosts.Length;   // سقف تعداد ghost (در حالت یک پنجره تعداد پنجره‌ها ۱ است)
        int[] oxs = new int[ghostCap + 2], oys = new int[ghostCap + 2];
        long last = Stopwatch.GetTimestamp();
        IntPtr lastCur = IntPtr.Zero;
        const uint flags = 0x0001 | 0x0010 | 0x0004 | 0x0400 | 0x0100; // NOSIZE | NOACTIVATE | NOZORDER | NOSENDCHANGING | NOCOPYBITS (پیام و کار اضافه کمتر)
        bool[] vis = new bool[ghosts.Length];
        for (int i = 0; i < vis.Length; i++) vis[i] = true;
        bool headVis = false;    // ghost «سر» (فقط وقتی موس واقعی نامرئیه استفاده می‌شه)
        // وضعیت پنجره‌ها رو با متغیرها یکی می‌کنیم (مهمه وقتی حلقه بعد از خطا دوباره شروع می‌شه)
        if (!oneWin)
        {
            for (int i = 0; i < ghosts.Length; i++) { ShowWindow(ghosts[i].HandleCached, 0); vis[i] = false; }
            if (headWin != null) ShowWindow(headWin.HandleCached, 0);
        }
        long headLostSince = 0;
        long prevB = 0;        // زمان (صاف‌شده‌ی) نمونه‌ای که فریم قبل موس سیستم روش بود
        int[] gx = new int[ghosts.Length + 1], gy = new int[ghosts.Length + 1];
        uint[] gf = new uint[ghosts.Length + 1];
        IntPtr[] ga = new IntPtr[ghosts.Length + 1];
        IntPtr[] gh = new IntPtr[ghosts.Length + 1];
        int[] lastGX = new int[ghosts.Length], lastGY = new int[ghosts.Length];
        for (int i = 0; i < lastGX.Length; i++) { lastGX[i] = int.MinValue; lastGY[i] = int.MinValue; }
        int lastHX = int.MinValue, lastHY = int.MinValue;
        long raiseGap = (long)(0.005 * Stopwatch.Frequency);
        bool curIsStd = false;   // شکل فعلی موس یکی از موس‌های استاندارد ویندوزه که نامرئی شده
        long lastDeskCheck = 0;
        bool deskOk = true;
        long lastHideTry = 0;
        long lastExtCheck = 0;
        int extIdx = 0;
        // ghostها نمی‌تونن بالای پنجره‌های باند بالاتر (jump list نوار وظیفه، منوی استارت و ...) بیان؛ اونجا موس واقعی رو موقتاً برمی‌گردونیم
        bool suppress = false;
        IntPtr coverWin = IntPtr.Zero;
        long lastCoverCheck = 0;
        int coverHits = 0;
        var coverClasses = new System.Collections.Generic.HashSet<string>(ShellTopClasses);
        int[] unused = new int[ghosts.Length];
        int[] dX = new int[ghostCap + 1], dY = new int[ghostCap + 1];
        long lastRaise = 0; // آخرین باری که ghostها رو دوباره بالای همه آوردیم
        long lastModeQuery = 0;
        long logT0 = Stopwatch.GetTimestamp();
        int logLines = 0;
        int modeHz = 0;

        while (running)
        {
            DwmFlush(); // هماهنگ با رفرش مانیتور
            long now = Stopwatch.GetTimestamp();
            double dt = now - last;
            last = now;
            if (dt > 0 && dt < 0.05 * freq) frameDt = frameDt * 0.9 + dt * 0.1;

            // نرخ مانیتور رو از خود ویندوز می‌گیریم (نه از ریتم DwmFlush): با ghost زیاد (مثلاً ۲۰۰۰/۴۰۰۰Hz) فریم‌ها
            // کند می‌شن و اندازه‌گیری از روی ریتم فریم، نرخ مانیتور رو کمتر نشون می‌داد و ghost بیشتر می‌شد (حلقه‌ی معیوب).
            if (now - lastModeQuery > 2 * (long)freq || lastModeQuery == 0)
            {
                lastModeQuery = now;
                modeHz = QueryDisplayHz();
            }
            if (modeHz >= 30 && modeHz <= 1000) monHz = modeHz;
            else
            {
                double est = freq / frameDt;
                if (Math.Abs(est - monHz) > 1.5) monHz = Math.Round(est); // جلوگیری از نوسان 99/100
            }
            monHzShared = (int)Math.Round(monHz);
            long frameTicks = (long)(freq / Math.Max(1.0, monHz));

            Snapshot();

            // مانیتور اضافه/حذف شد: موس واقعی برمی‌گرده، پنجره‌ها از نو نمایش داده می‌شن و حدود ۱ ثانیه بعد دوباره مخفی می‌شه
            if (displayChanged)
            {
                displayChanged = false;
                RestoreSystemCursors();
                lastHideTry = now; lastCur = IntPtr.Zero; curIsStd = false;
                lastModeQuery = 0; suppress = false; headLostSince = 0;
                if (oneWin) ghosts[0].ResetShown();
                else
                {
                    for (int i = 0; i < ghosts.Length; i++)
                    {
                        ShowWindow(ghosts[i].HandleCached, 0); vis[i] = false;
                        lastGX[i] = int.MinValue; lastGY[i] = int.MinValue;
                    }
                    if (headWin != null) ShowWindow(headWin.HandleCached, 0);
                    headVis = false; lastHX = int.MinValue; lastHY = int.MinValue;
                }
            }

            // موس واقعی نامرئی/برگردونده بشه؟ روی دسکتاپ امن (UAC) و صفحه‌ی قفل ghostها کار نمی‌کنن،
            // پس اونجا موس‌های اصلی ویندوز برمی‌گردن و بعدش دوباره نامرئی می‌شن.
            if (now - lastDeskCheck > (long)(0.05 * freq))
            {
                lastDeskCheck = now;
                deskOk = InputDesktopAccessible();
            }
            if (!ghostOnly) suppress = false;
            if (ghostOnly && enabled && deskOk && !suppress && !cursorsHidden && (lastHideTry == 0 || now - lastHideTry > (long)freq))
            {
                lastHideTry = now;
                HideSystemCursors();
                lastCur = IntPtr.Zero; curIsStd = false;
            }
            else if ((!ghostOnly || !enabled || !deskOk || suppress) && cursorsHidden)
            {
                RestoreSystemCursors();
                lastCur = IntPtr.Zero; curIsStd = false;
            }

            // اگه کاربر از تنظیمات ویندوز طرح/شکل موس رو عوض کرد، ویندوز موس‌های شفاف ما رو با موس جدید جایگزین می‌کنه.
            // هر ۱۰۰ms یکی از موس‌های نامرئی‌شده رو چک می‌کنیم؛ اگه دیگه شفاف نبود، از نو بارگذاری و دوباره نامرئی‌شون می‌کنیم
            // تا ghostها تصویر جدید رو بگیرن (نه تصویر قدیمی).
            if (cursorsHidden && now - lastExtCheck > (long)(0.1 * freq))
            {
                lastExtCheck = now;
                int ex = extIdx++ % StdCursorIds.Length;
                if (hiddenId[ex])
                {
                    IntPtr hc = LoadCursor(IntPtr.Zero, new IntPtr((int)StdCursorIds[ex]));
                    CursorImg cc = hc != IntPtr.Zero ? CaptureCursor(hc) : null;
                    if (cc != null)
                    {
                        bool blank = IsBlank(cc.Bmp);
                        cc.Bmp.Dispose();
                        if (!blank)
                        {
                            RestoreSystemCursors();
                            lastHideTry = 0; lastCur = IntPtr.Zero; curIsStd = false;
                        }
                    }
                }
            }

            // شکل فعلی موس سیستم رو دنبال کن (فلش، انگشت، متن و ...)
            bool cursorShown = true;
            bool headOn = false;
            int headX = 0, headY = 0;
            var ci = new CURSORINFO { cbSize = Marshal.SizeOf(typeof(CURSORINFO)) };
            if (GetCursorInfo(ref ci))
            {
                cursorShown = (ci.flags & 1) != 0;
                if (ci.hCursor != IntPtr.Zero && ci.hCursor != lastCur)
                {
                    lastCur = ci.hCursor;
                    CursorImg img = null;
                    bool isStd = false;
                    if (cursorsHidden)
                    {
                        CursorImg si;
                        long key = ci.hCursor.ToInt64();
                        if (stdCursors.TryGetValue(key, out si))
                        {
                            isStd = true;
                            img = new CursorImg { Bmp = (Bitmap)si.Bmp.Clone(), HX = si.HX, HY = si.HY };
                        }
                        else
                        {
                            CursorImg cap = CaptureCursor(ci.hCursor);
                            if (cap != null && stdArrow != null && IsBlank(cap.Bmp))
                            {
                                // همون موس نامرئی خودمونه ولی با handle ای که نمی‌شناختیم؛ فلش نشونش می‌دیم که موس گم نشه
                                stdCursors[key] = stdArrow;
                                isStd = true;
                                cap.Bmp.Dispose();
                                img = new CursorImg { Bmp = (Bitmap)stdArrow.Bmp.Clone(), HX = stdArrow.HX, HY = stdArrow.HY };
                            }
                            else img = cap; // موس سفارشی برنامه (نامرئی نیست): همون واقعی دیده می‌شه
                        }
                    }
                    else img = CaptureCursor(ci.hCursor);
                    if (img != null) ApplyGhostCursor(ghosts, img.Bmp, img.HX, img.HY);
                    curIsStd = isStd;
                }
                headOn = cursorsHidden && curIsStd && cursorShown && ci.hCursor != IntPtr.Zero;
                headX = ci.ptScreenPos.x; headY = ci.ptScreenPos.y;
            }

            // آیا زیر موس یه پنجره‌ست که بالاتر از ghost سر قرار گرفته (و نمی‌تونیم ازش بالاتر بیایم)؟
            if (ghostOnly && deskOk && now - lastCoverCheck > (long)(0.03 * freq))
            {
                lastCoverCheck = now;
                IntPtr root = RootWindowAt(headX, headY);
                if (suppress)
                {
                    // وقتی موس از اون پنجره بیرون رفت، دوباره نامرئی می‌شه
                    if (root != coverWin) { suppress = false; lastHideTry = 0; coverHits = 0; }
                }
                else if (headOn && root != IntPtr.Zero && headWin != null && !IsGhostHandle(ghosts, root))
                {
                    string cls = ClassOf(root);
                    bool cov = coverClasses.Contains(cls) || InHigherBand(headWin.HandleCached, root) || IsAbove(headWin.HandleCached, root);
                    if (cov)
                    {
                        if (coverClasses.Contains(cls) || ++coverHits >= 2)
                        {
                            coverClasses.Add(cls);
                            suppress = true; coverWin = root; coverHits = 0;
                        }
                    }
                    else coverHits = 0;
                }
            }

            int hz = targetHz;
            bool useInterp = interp;

            // تعداد موس اضافه در هر فریم = (هرتز هدف ÷ هرتز مانیتور) - 1
            int n = (int)Math.Ceiling(hz / Math.Max(1.0, monHz) - 1e-6) - 1;
            n = Math.Max(0, Math.Min(n, ghostCap));

            // موس مخفی یا ثابته؟ (از زمان واقعی آخرین نمونه، نه زمان صاف‌شده)
            long idleLimit = Math.Max(frameTicks * 3, (long)(0.03 * freq));
            long la = Interlocked.Read(ref lastArrival);
            bool active = cursorShown && sN > 0 && la != 0 && (now - la) <= idleLimit;
            if (!active) n = 0;

            // ghostها بین «نمونه‌ی فریم قبل» (ta) و «نمونه‌ی فعلی» (tb) پخش می‌شن، ولی تعدادشون ثابت نیست:
            // فاصله‌ی هدف بین دو نقطه‌ی پشت‌سرهم P = فریم ÷ (n+1) ـه و تعداد ghost از روی طول بازه حساب می‌شه.
            // فریمی که نمونه‌ی جدید نرسیده ghost نمی‌خواد (به‌جای انباشته شدن روی هم)، فریمی که ۲ نمونه رسیده
            // ghost بیشتری می‌گیره. این‌طوری فاصله‌ی نقطه‌ها همیشه تقریباً یکسانه.
            double F = freq / Math.Max(1.0, monHz);
            long tb = 0, ta = 0;
            int c = 0;
            if (sN > 0)
            {
                tb = sT[sN - 1];
                ta = (prevB != 0 && prevB <= tb) ? prevB : tb;
                prevB = tb;
                // بازه‌ی بعد از مکث واقعی موس رو پر نمی‌کنیم. مکث رو از فاصله‌ی خود نمونه‌ها تشخیص می‌دیم، نه از طول فریم
                // (اگه فریم‌ها کند بشن، بازه‌ی ta..tb طولانی می‌شه ولی موس مکث نکرده و باید ghost بخوره).
                bool paused = tb - ta > (long)(0.25 * freq);
                for (int i = sN - 1; !paused && i > 0 && sT[i] > ta; i--)
                    if (sT[i] - sT[i - 1] > (long)(0.03 * freq)) paused = true;
                if (active && n > 0 && !paused)
                {
                    double P = F / (n + 1);
                    c = (int)Math.Round((tb - ta) / P) - 1;
                    if (c < 0) c = 0;
                }
            }
            if (c > ghostCap) c = ghostCap;
            bool ghostsOn = enabled && active && n > 0;

            // موقعیت ghostها رو از قبل حساب می‌کنیم. ghost همیشه روی پیکسل صحیح می‌شینه، پس دو ghostی که روی یک پیکسل
            // بیفتن (موس کند، یا هم‌جای «سر») دقیقاً یک تصویرن و جابه‌جا کردن/ترکیب پنجره‌ی دومی فقط بار DWM/GPU اضافه می‌کنه.
            // اون‌ها رو حذف می‌کنیم؛ شکل نهایی روی صفحه همون می‌مونه.
            int D = 0;
            for (int j = 0; j < c; j++)
            {
                int qx, qy;
                long t = ta + (long)((tb - ta) * (double)(j + 1) / (c + 1));
                if (useInterp)
                {
                    double fx, fy;
                    Spline(t, out fx, out fy);
                    qx = (int)Math.Round(fx); qy = (int)Math.Round(fy);
                }
                else
                {
                    int idx = Nearest(t);
                    qx = sX[idx]; qy = sY[idx];
                }
                if (D > 0 && qx == dX[D - 1] && qy == dY[D - 1]) continue;
                if (headOn && qx == headX && qy == headY) continue;
                dX[D] = qx; dY[D] = qy; D++;
            }

            const int park = -32000; // خارج از هر مانیتوری؛ ghost بی‌مصرف اینجا می‌شینه و DWM چیزی براش ترکیب نمی‌کنه

            IntPtr hh = headWin != null ? headWin.HandleCached : IntPtr.Zero;
            bool deferFailed = false;
            bool headShown = true;
            if (oneWin)
            {
                // همه‌ی ghostها (و ghost سر، آخر و بالاترین) روی یک bitmap کشیده می‌شن و فقط یک پنجره به‌روز می‌شه
                int m = 0;
                if (ghostsOn)
                    for (int k = 0; k < D; k++) { oxs[m] = dX[k] - hotX; oys[m] = dY[k] - hotY; m++; }
                if (headOn) { oxs[m] = headX - hotX; oys[m] = headY - hotY; m++; }
                headShown = ghosts[0].PresentMany(oxs, oys, m);
            }
            else
            {
            int cnt = 0;
            for (int k = 0; k < ghosts.Length; k++)
            {
                IntPtr h = ghosts[k].HandleCached;
                if (h == IntPtr.Zero) continue;

                // ghostی که لازم نیست بیرون صفحه پارک می‌شه (بدون هزینه‌ی ترکیب برای DWM) و اگه ۶۰ فریم پشت‌سرهم
                // لازم نشد قایم می‌شه. نمایش/قایم کردن گرونه، برای همین مهلت بلنده تا با تغییر سرعت موس مدام عوض نشه.
                if (k < D) unused[k] = 0; else if (unused[k] < 1000) unused[k]++;
                if (!ghostsOn || (k >= D && unused[k] > 60))
                {
                    if (vis[k]) { ShowWindow(h, 0); vis[k] = false; }
                    continue;
                }

                int nx, ny;
                if (k < D) { nx = dX[k] - hotX; ny = dY[k] - hotY; }
                else { nx = park; ny = park; } // ghost اضافی: یک بار می‌ره بیرون صفحه و دیگه جابه‌جا نمی‌شه

                uint f = flags;
                IntPtr after = IntPtr.Zero;
                if (!vis[k])
                {
                    // موقع نمایش دوباره: ترتیب z رو هم نگه نمی‌داریم، بالای همه‌ی پنجره‌های topmost میاد
                    f = (f & ~0x0004u) | 0x0040; // حذف NOZORDER + SWP_SHOWWINDOW
                    after = HWND_TOPMOST;
                    vis[k] = true;
                }
                // جای ghost عوض نشده (مثلاً ghost پارک‌شده روی موس ثابت): جابه‌جاش نکن، DWM بی‌خودی دوباره ترکیب نکنه
                if (after == IntPtr.Zero && nx == lastGX[k] && ny == lastGY[k]) continue;
                lastGX[k] = nx; lastGY[k] = ny;
                gx[cnt] = nx; gy[cnt] = ny; gf[cnt] = f; ga[cnt] = after;
                gh[cnt] = h;
                cnt++;
            }

            // ghost «سر»: جای موس واقعی (که نامرئیه)، همیشه روی آخرین موقعیت موس
            if (hh != IntPtr.Zero)
            {
                if (headOn)
                {
                    uint hf = flags;
                    IntPtr hAfter = IntPtr.Zero;
                    if (!headVis)
                    {
                        hf = (hf & ~0x0004u) | 0x0040;
                        hAfter = HWND_TOPMOST;
                        headVis = true;
                    }
                    int hx2 = headX - hotX, hy2 = headY - hotY;
                    if (hAfter != IntPtr.Zero || hx2 != lastHX || hy2 != lastHY)
                    {
                        lastHX = hx2; lastHY = hy2;
                        gx[cnt] = hx2; gy[cnt] = hy2; gf[cnt] = hf; ga[cnt] = hAfter; gh[cnt] = hh;
                        cnt++;
                    }
                }
                else if (headVis) { ShowWindow(hh, 0); headVis = false; }
            }

            if (cnt > 0)
            {
                // دسته‌ای (سریع)؛ اگه DeferWindowPos وسط کار شکست بخوره کل دسته می‌پره (ghostها نمی‌رن یا اصلاً نمایش
                // داده نمی‌شن) پس در اون حالت تک‌تک با SetWindowPos اعمال می‌کنیم.
                IntPtr hdwp = BeginDeferWindowPos(cnt);
                for (int i = 0; i < cnt && hdwp != IntPtr.Zero; i++)
                    hdwp = DeferWindowPos(hdwp, gh[i], ga[i], gx[i], gy[i], 0, 0, gf[i]);
                if (hdwp != IntPtr.Zero) EndDeferWindowPos(hdwp);
                else
                {
                    deferFailed = true;
                    for (int i = 0; i < cnt; i++)
                        SetWindowPos(gh[i], ga[i], gx[i], gy[i], 0, 0, gf[i]);
                }
            }
            if (headOn) headShown = hh != IntPtr.Zero && IsWindowVisible(hh);
            } // else (حالت چندپنجره‌ای)

            // ضامن اصلی: موس واقعی مخفیه ولی ghost «سر» روی صفحه نیست -> بعد از ۰٫۲۵ ثانیه موس واقعی رو برگردون
            if (cursorsHidden && headOn && !headShown)
            {
                if (headLostSince == 0) headLostSince = now;
                else if (now - headLostSince > (long)(0.25 * freq))
                {
                    LogCrash("failsafe", "ghost head not visible; real cursor restored");
                    RestoreSystemCursors();
                    lastHideTry = now; lastCur = IntPtr.Zero; curIsStd = false; headLostSince = 0;
                    if (oneWin) ghosts[0].ResetShown(); else headVis = false;
                }
            }
            else headLostSince = 0;

            if (logW != null && active && logLines < 3000)
            {
                logLines++;
                logW.WriteLine(((now - logT0) * 1000.0 / freq).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "," + monHz.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + "," + hz + "," + (useInterp ? 1 : 0) +
                    "," + n + "," + c + "," + ((tb - ta) * 1000.0 / freq).ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + "," + (dt * 1000.0 / freq).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) +
                    "," + sN + "," + (deferFailed ? 1 : 0) + "," + D);
                if (logLines % 100 == 0) logW.Flush();
                if (logLines == 3000) logW.Flush();
            }

            // نگهبان z-order: اگه نوار وظیفه، یه برنامه‌ی admin یا هر پنجره‌ی topmost دیگه رفته باشه بالای ghostها
            // (یا استایل topmost از دست رفته باشه)، دوباره می‌آریمشون بالای همه.
            IntPtr refH = (headOn && hh != IntPtr.Zero) ? hh : ghosts[0].HandleCached;
            if ((n > 0 || headOn) && refH != IntPtr.Zero && testMode != 4 && now - lastRaise >= raiseGap
                && GhostsCovered(ghosts, refH))
            {
                // اگه تازه بالا آوردیم و دوباره پوشیده شد، یعنی پنجره‌ی روش نمی‌تونیم ازش بالاتر بیایم: فاصله رو زیاد کن
                // (بالا آوردن مدام ترتیب z رو عوض می‌کنه و DWM رو درگیر می‌کنه)
                if (lastRaise != 0 && now - lastRaise < (long)(0.2 * freq)) raiseGap = Math.Min(raiseGap * 2, (long)(0.5 * freq));
                else raiseGap = (long)(0.005 * freq);
                if (oneWin) SetWindowPos(refH, HWND_TOPMOST, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // NOSIZE | NOMOVE | NOACTIVATE
                else RaiseGhosts(ghosts, vis, headOn);
                lastRaise = now;
            }
        }
    }

    static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

    // نرخ فعلی مانیتور اصلی از تنظیمات نمایشگر ویندوز (۰ اگه نشد)
    static int QueryDisplayHz()
    {
        try
        {
            var dm = new DEVMODE();
            dm.dmSize = (ushort)Marshal.SizeOf(typeof(DEVMODE));
            if (EnumDisplaySettings(null, -1, ref dm)) return (int)dm.dmDisplayFrequency; // ENUM_CURRENT_SETTINGS
        }
        catch { }
        return 0;
    }

    // پنجره‌ی سطح‌بالای زیر نقطه (ghostهای click-through حساب نمی‌شن)
    static IntPtr RootWindowAt(int x, int y)
    {
        try
        {
            IntPtr w = WindowFromPoint(new POINT { x = x, y = y });
            if (w == IntPtr.Zero) return IntPtr.Zero;
            IntPtr r = GetAncestor(w, 2); // GA_ROOT
            return r != IntPtr.Zero ? r : w;
        }
        catch { return IntPtr.Zero; }
    }

    // پنجره‌های شل ویندوز (ساعت/تقویم، استارت، جستجو، jump list، Win+Shift+S و ...) توی باند بالاتری از ghostها هستن
    static readonly string[] ShellTopClasses =
    {
        "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland",
        "NotifyIconOverflowWindow", "TaskListThumbnailWnd", "TaskListOverlayWnd", "Shell_InputSwitchTopLevelWindow",
        "Windows.UI.Input.InputSite.WindowClass", "ScreenClippingHost"
    };

    // باند z (ZBID) پنجره؛ -1 اگه API در دسترس نبود
    static int BandOf(IntPtr h)
    {
        try
        {
            uint b;
            return GetWindowBand(h, out b) ? (int)b : -1;
        }
        catch { return -1; }
    }

    static bool InHigherBand(IntPtr head, IntPtr w)
    {
        int bh = BandOf(head), bw = BandOf(w);
        return bh >= 0 && bw >= 0 && bw > bh && IsWindowVisible(w);
    }

    static string ClassOf(IntPtr h)
    {
        var sb = new StringBuilder(256);
        return GetClassName(h, sb, 256) > 0 ? sb.ToString() : "";
    }

    // آیا پنجره‌ی w در ترتیب z بالاتر از ghost سر (head) هست؟
    static bool IsAbove(IntPtr head, IntPtr w)
    {
        if (head == IntPtr.Zero || !IsWindowVisible(w)) return false;
        IntPtr p = GetWindow(head, 3); // GW_HWNDPREV
        for (int i = 0; p != IntPtr.Zero && i < 500; i++, p = GetWindow(p, 3))
            if (p == w) return true;
        return false;
    }

    static bool IsGhostHandle(GhostWindow[] ghosts, IntPtr h)
    {
        if (headWin != null && headWin.HandleCached == h) return true;
        for (int i = 0; i < ghosts.Length; i++)
            if (ghosts[i].HandleCached == h) return true;
        return false;
    }

    // آیا یه پنجره‌ی قابل‌دیدن غیر از ghostها بالاتر از ghost اول هست؟ (یا topmost بودنش از بین رفته؟)
    static bool GhostsCovered(GhostWindow[] ghosts, IntPtr h)
    {
        int bh = BandOf(h);
        if ((GetWindowLong(h, -20) & 0x8) == 0) return true; // WS_EX_TOPMOST پریده
        IntPtr p = GetWindow(h, 3); // GW_HWNDPREV: پنجره‌ی بالاتر
        for (int i = 0; p != IntPtr.Zero && i < 200; i++, p = GetWindow(p, 3))
        {
            if (IsGhostHandle(ghosts, p)) continue;
            if (IsWindowVisible(p) && !(bh >= 0 && BandOf(p) > bh)) return true; // پنجره‌ی باند بالاتر رو نمی‌شه جا زد، حسابش نکن
        }
        return false;
    }

    static void RaiseGhosts(GhostWindow[] ghosts, bool[] vis, bool headOn)
    {
        int cnt = 0;
        for (int k = 0; k < ghosts.Length; k++)
            if (vis[k] && ghosts[k].HandleCached != IntPtr.Zero) cnt++;
        bool raiseHead = headOn && headWin != null && headWin.HandleCached != IntPtr.Zero;
        if (raiseHead) cnt++;
        if (cnt == 0) return;

        const uint f = 0x0001 | 0x0002 | 0x0010; // NOSIZE | NOMOVE | NOACTIVATE
        IntPtr hdwp = BeginDeferWindowPos(cnt);
        for (int k = 0; k < ghosts.Length && hdwp != IntPtr.Zero; k++)
        {
            if (!vis[k] || ghosts[k].HandleCached == IntPtr.Zero) continue;
            hdwp = DeferWindowPos(hdwp, ghosts[k].HandleCached, HWND_TOPMOST, 0, 0, 0, 0, f);
        }
        // ghost «سر» آخر می‌آد تا بالاتر از همه باشه
        if (raiseHead && hdwp != IntPtr.Zero)
            hdwp = DeferWindowPos(hdwp, headWin.HandleCached, HWND_TOPMOST, 0, 0, 0, 0, f);
        if (hdwp != IntPtr.Zero) EndDeferWindowPos(hdwp);
    }

    sealed class CursorImg { public Bitmap Bmp; public int HX, HY; }

    // تصویر + hotspot یه handle موس (null اگه نشد)
    static CursorImg CaptureCursor(IntPtr hCursor)
    {
        try
        {
            Bitmap nb;
            int hx = 0, hy = 0;
            using (Icon ic = Icon.FromHandle(hCursor)) nb = ic.ToBitmap();
            ICONINFO ii;
            if (GetIconInfo(hCursor, out ii))
            {
                hx = ii.xHotspot; hy = ii.yHotspot;
                if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
            }
            return new CursorImg { Bmp = nb, HX = hx, HY = hy };
        }
        catch { return null; }
    }

    static void UpdateGhostCursor(GhostWindow[] ghosts, IntPtr hCursor)
    {
        CursorImg c = CaptureCursor(hCursor);
        if (c != null) ApplyGhostCursor(ghosts, c.Bmp, c.HX, c.HY);
    }

    // نb رو به همه‌ی ghostها (و ghost سر) می‌ده؛ مالکیتش با ماست (bitmap قبلی dispose می‌شه)، پس کپی بده نه bitmap داخل cache
    static void ApplyGhostCursor(GhostWindow[] ghosts, Bitmap nb, int hx, int hy)
    {
        Form f = ghosts[0];
        if (!f.IsHandleCreated) { nb.Dispose(); return; }
        f.BeginInvoke(new Action(() =>
        {
            Bitmap prev = sharedBase;
            sharedBase = nb;
            hotX = hx; hotY = hy;
            foreach (var g in ghosts) g.SetBase(nb);
            if (headWin != null && !oneWin) headWin.SetBase(nb);
            if (prev != null) prev.Dispose();
        }));
    }

    static bool IsBlank(Bitmap b)
    {
        try
        {
            for (int y = 0; y < b.Height; y++)
                for (int x = 0; x < b.Width; x++)
                    if (b.GetPixel(x, y).A != 0) return false;
            return true;
        }
        catch { return false; }
    }

    // ---------- موس واقعی نامرئی (فقط ghostها دیده می‌شن) ----------
    static readonly uint[] StdCursorIds = { 32512, 32513, 32514, 32515, 32516, 32640, 32641, 32642, 32643, 32644, 32645, 32646, 32648, 32649, 32650, 32651 };
    static readonly System.Collections.Generic.Dictionary<long, CursorImg> stdCursors = new System.Collections.Generic.Dictionary<long, CursorImg>();
    static CursorImg stdArrow;
    static readonly bool[] hiddenId = new bool[StdCursorIds.Length];
    static volatile bool cursorsHidden = false;
    static GhostWindow headWin;
    static Process cursorWatcher;

    static IntPtr CreateBlankCursor()
    {
        byte[] andPlane = new byte[128]; // 32x32 مونوکروم؛ AND=1 و XOR=0 یعنی کاملاً شفاف
        byte[] xorPlane = new byte[128];
        for (int i = 0; i < andPlane.Length; i++) andPlane[i] = 0xFF;
        return CreateCursor(GetModuleHandle(null), 0, 0, 32, 32, andPlane, xorPlane);
    }

    // موس‌های استاندارد ویندوز رو شفاف می‌کنه؛ قبلش تصویرشون رو برای ghostها نگه می‌داره.
    // موس سفارشی برنامه‌ها (مثلاً بعضی بازی‌ها/مرورگر) شفاف نمی‌شه و همون واقعی دیده می‌شه.
    static void HideSystemCursors()
    {
        Interlocked.Increment(ref hideCycles);
        foreach (CursorImg old in stdCursors.Values) old.Bmp.Dispose(); // قبلاً dispose نمی‌شد و هر بار نشت می‌کرد
        stdCursors.Clear();
        stdArrow = null;
        bool any = false;
        for (int ix = 0; ix < StdCursorIds.Length; ix++)
        {
            uint id = StdCursorIds[ix];
            hiddenId[ix] = false;
            IntPtr h = LoadCursor(IntPtr.Zero, new IntPtr((int)id));
            if (h == IntPtr.Zero) continue;
            CursorImg img = CaptureCursor(h);
            if (img == null) continue;
            if (IsBlank(img.Bmp)) { img.Bmp.Dispose(); continue; } // خودش قبلاً شفاف بوده، چیزی برای نگه‌داشتن نیست
            stdCursors[h.ToInt64()] = img;
            if (id == 32512) stdArrow = img;
            IntPtr blank = CreateBlankCursor();
            if (blank == IntPtr.Zero) continue;
            if (!SetSystemCursor(blank, id)) { DestroyCursor(blank); continue; }
            any = true;
            hiddenId[ix] = true;
            IntPtr h2 = LoadCursor(IntPtr.Zero, new IntPtr((int)id));
            if (h2 != IntPtr.Zero) stdCursors[h2.ToInt64()] = img;
        }
        if (stdArrow == null) // اگه فلش ثبت نشد، چیزی نامرئی نکن
        {
            RestoreSystemCursors();
            return;
        }
        cursorsHidden = any;
    }

    // موس‌های اصلی کاربر رو از تنظیمات ویندوز دوباره بارگذاری می‌کنه
    static void RestoreSystemCursors()
    {
        Interlocked.Increment(ref restoreCycles);
        try { SystemParametersInfo(0x0057, 0, IntPtr.Zero, 0); } catch { } // SPI_SETCURSORS
        cursorsHidden = false;
    }

    // آیا دسکتاپ ورودی همین دسکتاپ معمولیه؟ (روی UAC / صفحه‌ی قفل نیست)
    static bool InputDesktopAccessible()
    {
        IntPtr d = OpenInputDesktop(0, false, 0x0100); // DESKTOP_SWITCHDESKTOP
        if (d == IntPtr.Zero) return false;
        CloseDesktop(d);
        return true;
    }

    // پروسه‌ی کوچیک نگهبان: اگه برنامه با Kill بسته بشه، موس‌های سیستم رو برمی‌گردونه
    static void StartCursorWatcher()
    {
        try
        {
            if (cursorWatcher != null && !cursorWatcher.HasExited) return;
            string exe = Application.ExecutablePath;
            if (IsDotnetHost(exe)) return;
            var psi = new ProcessStartInfo(exe, "--cursor-watch " + Process.GetCurrentProcess().Id)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            cursorWatcher = Process.Start(psi);
        }
        catch (Exception ex) { LogCrash("watcher-start", ex); }
    }

    // ---------- پنجره شفاف و کلیک‌خور (click-through) ----------
    sealed class GhostWindow : Form
    {
        Bitmap bmp;
        public IntPtr HandleCached;

        // ---- حالت «یک پنجره» ----
        sealed class Pix { public int W, H; public int[] P; }   // تصویر موس (premultiplied ARGB)؛ بعد از ساخت تغییر نمی‌کنه
        const int OneMaxW = 1024, OneMaxH = 1024;               // سقف اندازه‌ی کادر ghostها در یک فریم
        readonly bool oneMode;
        volatile Pix pix;
        volatile bool pixDirty;
        IntPtr oneDc, oneDib, oneOld, oneBits, onePt;
        int[] ob;
        int[] lastXs = new int[0], lastYs = new int[0];
        int lastCount = -1;
        bool oneShown;
        bool skipToggle;
        Pix lastPix;
        int lastW, lastH, lastRelCount;
        int[] lastRelX = new int[0], lastRelY = new int[0];

        public GhostWindow(Bitmap b) : this(b, false) { }

        public GhostWindow(Bitmap b, bool one)
        {
            bmp = b;
            oneMode = one;
            if (one) pix = BuildPix(b);
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Size = b.Size;
            Location = new Point(-1000, -1000);
            if (testMode == 5) { BackColor = Color.Red; Size = new Size(24, 24); } // t5: پنجره‌ی معمولی (غیر layered)
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                // LAYERED | TRANSPARENT | TOPMOST | TOOLWINDOW | NOACTIVATE
                cp.ExStyle |= 0x80000 | 0x20 | 0x8 | 0x80 | 0x08000000;
                if (testMode == 5) cp.ExStyle &= ~0x80000; // t5: بدون WS_EX_LAYERED
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            HandleCached = Handle;
            if (oneMode) ShowWindow(HandleCached, 0); // تا اولین PresentMany چیزی نشون نمی‌ده
            else Apply();
        }

        public void SetBase(Bitmap b)
        {
            bmp = b;
            if (oneMode) { pix = BuildPix(b); pixDirty = true; return; }
            Apply();
        }

        static Pix BuildPix(Bitmap b)
        {
            int w = b.Width, h = b.Height;
            var px = new int[w * h];
            var bd = b.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try
            {
                for (int y = 0; y < h; y++)
                    Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), px, y * w, w);
            }
            finally { b.UnlockBits(bd); }
            return new Pix { W = w, H = h, P = px };
        }

        void EnsureOne()
        {
            if (oneDc != IntPtr.Zero) return;
            var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = OneMaxW, biHeight = -OneMaxH, biPlanes = 1, biBitCount = 32, biCompression = 0 };
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
            IntPtr bits;
            IntPtr dib = CreateDIBSection(dc, ref bi, 0, out bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bits == IntPtr.Zero) { DeleteDC(dc); return; }
            oneOld = SelectObject(dc, dib);
            oneDib = dib; oneBits = bits; onePt = Marshal.AllocHGlobal(8);
            oneDc = dc;
        }

        // over-compositing با alpha از پیش‌ضرب‌شده (همون کاری که DWM بین چند پنجره‌ی layered می‌کنه)
        static void Blend(int[] dst, int dw, int ox, int oy, Pix p)
        {
            int[] s = p.P;
            for (int y = 0; y < p.H; y++)
            {
                int di = (oy + y) * dw + ox;
                int si = y * p.W;
                for (int x = 0; x < p.W; x++, di++, si++)
                {
                    uint sv = (uint)s[si];
                    uint sa = sv >> 24;
                    if (sa == 0) continue;
                    uint dv = (uint)dst[di];
                    if (sa == 255 || dv == 0) { dst[di] = (int)sv; continue; }
                    uint ia = 255 - sa;
                    uint a = sa + ((dv >> 24) * ia + 127) / 255;
                    uint r = ((sv >> 16) & 255) + (((dv >> 16) & 255) * ia + 127) / 255;
                    uint g = ((sv >> 8) & 255) + (((dv >> 8) & 255) * ia + 127) / 255;
                    uint bl = (sv & 255) + ((dv & 255) * ia + 127) / 255;
                    if (a > 255) a = 255;
                    if (r > 255) r = 255;
                    if (g > 255) g = 255;
                    if (bl > 255) bl = 255;
                    dst[di] = (int)((a << 24) | (r << 16) | (g << 8) | bl);
                }
            }
        }

        // حالت «یک پنجره»: xs/ys گوشه‌ی بالا-چپ هر موسه (آخری بالاتر از همه کشیده می‌شه).
        // پنجره فقط به اندازه‌ی کادر همین موس‌هاست و با یک UpdateLayeredWindow به‌روز می‌شه (از رندر ترد صدا زده می‌شه).
        public void ResetShown()
        {
            if (HandleCached != IntPtr.Zero) ShowWindow(HandleCached, 0);
            oneShown = false; lastCount = -1; lastPix = null;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            HandleCached = Handle; // اگه ویندوز/WinForms پنجره رو از نو ساخت، handle قدیمی نمونه
        }

        // false یعنی موس‌ها روی صفحه نیستن
        public bool PresentMany(int[] xs, int[] ys, int count)
        {
            IntPtr h = HandleCached;
            if (h == IntPtr.Zero) return false;
            if (count <= 0)
            {
                if (oneShown) { ShowWindow(h, 0); oneShown = false; lastCount = -1; }
                return false;
            }

            bool dirty = pixDirty; pixDirty = false;
            Pix p = pix;
            if (p == null) return false;

            if (testMode == 3) { skipToggle = !skipToggle; if (skipToggle) return true; } // t3: فقط یک فریم در میون به‌روز می‌شه
            if (testMode == 5) { PresentProbe(h, xs[count - 1], ys[count - 1]); return true; }      // t5: پنجره‌ی معمولی غیر layered
            if (testMode == 6) { PresentStaticMove(h, xs[count - 1], ys[count - 1]); return true; } // t6: پنجره‌ی layered که فقط جابه‌جا می‌شه
            if (testMode == 1) { PresentMinimal(h, xs[count - 1], ys[count - 1]); return true; } // t1: فقط یک پنجره‌ی ۱×۱ تقریباً نامرئی

            // چیزی عوض نشده (موس ثابت، شکل همون)؟ دوباره نکشیم تا DWM بی‌خودی کار نکنه
            if (oneShown && !dirty && count == lastCount)
            {
                bool same = true;
                for (int i = 0; i < count; i++)
                    if (xs[i] != lastXs[i] || ys[i] != lastYs[i]) { same = false; break; }
                if (same) return IsWindowVisible(h);
            }

            int start = 0;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
            for (int i = 0; i < count; i++)
            {
                if (xs[i] < minX) minX = xs[i];
                if (ys[i] < minY) minY = ys[i];
                if (xs[i] > maxX) maxX = xs[i];
                if (ys[i] > maxY) maxY = ys[i];
            }
            int w = maxX - minX + p.W, hg = maxY - minY + p.H;
            if (w > OneMaxW || hg > OneMaxH)
            {
                // پرش خیلی بزرگ (مثلاً فلیک خیلی سریع): فقط آخرین موس کشیده می‌شه
                start = count - 1;
                minX = xs[start]; minY = ys[start]; w = p.W; hg = p.H;
            }

            // t2: اگه تصویر نسبت به فریم قبل دقیقاً همونه، فقط پنجره رو جابه‌جا می‌کنیم (بدون ارسال دوباره‌ی bitmap به DWM)
            if (testMode == 2 && oneShown && !dirty && p == lastPix && w == lastW && hg == lastH && count - start == lastRelCount)
            {
                bool relSame = true;
                for (int i = start; i < count && relSame; i++)
                    if (xs[i] - minX != lastRelX[i - start] || ys[i] - minY != lastRelY[i - start]) relSame = false;
                if (relSame)
                {
                    SetWindowPos(h, IntPtr.Zero, minX, minY, 0, 0, 0x0001 | 0x0004 | 0x0010); // NOSIZE | NOZORDER | NOACTIVATE
                    if (lastXs.Length < count) { lastXs = new int[count + 8]; lastYs = new int[count + 8]; }
                    Array.Copy(xs, lastXs, count);
                    Array.Copy(ys, lastYs, count);
                    lastCount = count;
                    return IsWindowVisible(h);
                }
            }

            EnsureOne();
            if (oneDc == IntPtr.Zero) return false;

            int total = w * hg;
            if (ob == null || ob.Length < total) ob = new int[Math.Max(total, 4096)];
            Array.Clear(ob, 0, total);
            for (int i = start; i < count; i++) Blend(ob, w, xs[i] - minX, ys[i] - minY, p);
            for (int y = 0; y < hg; y++)
                Marshal.Copy(ob, y * w, IntPtr.Add(oneBits, y * OneMaxW * 4), w);

            Marshal.WriteInt32(onePt, 0, minX);
            Marshal.WriteInt32(onePt, 4, minY);
            var size = new SIZE { cx = w, cy = hg };
            var srcPt = new POINT();
            var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            bool updated = UpdateLayeredWindow(h, IntPtr.Zero, onePt, ref size, oneDc, ref srcPt, 0, ref blend, 2);
            if (!updated) { lastCount = -1; return false; }

            if (lastXs.Length < count) { lastXs = new int[count + 8]; lastYs = new int[count + 8]; }
            Array.Copy(xs, lastXs, count);
            Array.Copy(ys, lastYs, count);
            lastCount = count;

            lastPix = p; lastW = w; lastH = hg; lastRelCount = count - start;
            if (lastRelX.Length < lastRelCount) { lastRelX = new int[lastRelCount + 8]; lastRelY = new int[lastRelCount + 8]; }
            for (int i = start; i < count; i++) { lastRelX[i - start] = xs[i] - minX; lastRelY[i - start] = ys[i] - minY; }

            if (!oneShown)
            {
                SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040); // NOSIZE | NOMOVE | NOACTIVATE | SHOWWINDOW
                oneShown = true;
            }
            return IsWindowVisible(h);
        }

        // t1 (آزمایشی): پنجره‌ی ۱×۱ با یک پیکسل تقریباً نامرئی که هر فریم جابه‌جا می‌شه؛ کمترین کار ممکن برای DWM
        void PresentMinimal(IntPtr h, int x, int y)
        {
            EnsureOne();
            if (oneDc == IntPtr.Zero) return;
            Marshal.WriteInt32(oneBits, 0, 0x01000000); // alpha=1 (premultiplied): تقریباً نامرئی
            Marshal.WriteInt32(onePt, 0, x);
            Marshal.WriteInt32(onePt, 4, y);
            var size = new SIZE { cx = 1, cy = 1 };
            var srcPt = new POINT();
            var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(h, IntPtr.Zero, onePt, ref size, oneDc, ref srcPt, 0, ref blend, 2);
            if (!oneShown)
            {
                SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040);
                oneShown = true;
            }
        }

        // t5 (آزمایشی): یک مربع قرمز ۲۴×۲۴ از یک پنجره‌ی معمولی (غیر layered) که هر فریم با SetWindowPos جابه‌جا می‌شه.
        // ۴۰ پیکسل از موس فاصله داره که روی کلیک‌ها اثر نذاره.
        void PresentProbe(IntPtr h, int x, int y)
        {
            if (!oneShown)
            {
                SetWindowPos(h, HWND_TOPMOST, x + 40, y + 40, 24, 24, 0x0010 | 0x0040); // NOACTIVATE | SHOWWINDOW
                oneShown = true;
                return;
            }
            SetWindowPos(h, IntPtr.Zero, x + 40, y + 40, 0, 0, 0x0001 | 0x0004 | 0x0010); // NOSIZE | NOZORDER | NOACTIVATE
        }

        // t6 (آزمایشی): پنجره‌ی layered که تصویرش فقط یک بار با UpdateLayeredWindow ساخته می‌شه و بعد هر فریم فقط جابه‌جا می‌شه
        void PresentStaticMove(IntPtr h, int x, int y)
        {
            if (!oneShown)
            {
                Pix p = pix;
                if (p == null) return;
                EnsureOne();
                if (oneDc == IntPtr.Zero) return;
                for (int row = 0; row < p.H; row++)
                    Marshal.Copy(p.P, row * p.W, IntPtr.Add(oneBits, row * OneMaxW * 4), p.W);
                Marshal.WriteInt32(onePt, 0, x);
                Marshal.WriteInt32(onePt, 4, y);
                var size = new SIZE { cx = p.W, cy = p.H };
                var srcPt = new POINT();
                var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
                UpdateLayeredWindow(h, IntPtr.Zero, onePt, ref size, oneDc, ref srcPt, 0, ref blend, 2);
                SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040);
                oneShown = true;
                return;
            }
            SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
        }

        void Apply()
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBmp = bmp.GetHbitmap(Color.FromArgb(0));
            IntPtr old = SelectObject(memDc, hBmp);

            var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
            var src = new POINT();
            var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(Handle, screenDc, IntPtr.Zero, ref size, memDc, ref src, 0, ref blend, 2);

            SelectObject(memDc, old);
            DeleteObject(hBmp);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    // ---------- P/Invoke ----------
    delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)]
    struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)]
    struct MSLLHOOKSTRUCT { public int x, y; public uint mouseData, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }
    [StructLayout(LayoutKind.Sequential)]
    struct CURSORINFO { public int cbSize; public int flags; public IntPtr hCursor; public POINT ptScreenPos; }
    [StructLayout(LayoutKind.Sequential)]
    struct ICONINFO { public bool fIcon; public int xHotspot; public int yHotspot; public IntPtr hbmMask; public IntPtr hbmColor; }

    [StructLayout(LayoutKind.Sequential)]
    struct RAWINPUTDEVICE { public ushort usUsagePage; public ushort usUsage; public uint dwFlags; public IntPtr hwndTarget; }
    [StructLayout(LayoutKind.Sequential)]
    struct RAWINPUTHEADER { public uint dwType; public uint dwSize; public IntPtr hDevice; public IntPtr wParam; }

    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices([In] RAWINPUTDEVICE[] devs, uint num, uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr hRaw, uint cmd, out RAWINPUTHEADER data, ref uint size, uint headerSize);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint GetRawInputDeviceInfo(IntPtr hDev, uint cmd, IntPtr data, ref uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] static extern bool HidD_GetProductString(IntPtr h, StringBuilder buf, uint len);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern uint GetGuiResources(IntPtr hProcess, uint flags);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("user32.dll")] static extern IntPtr LoadCursor(IntPtr hInst, IntPtr name);
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO pci);
    [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO info);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, LowLevelProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int n, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern IntPtr BeginDeferWindowPos(int n);
    [DllImport("user32.dll")] static extern IntPtr DeferWindowPos(IntPtr hdwp, IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool EndDeferWindowPos(IntPtr hdwp);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }
    [DllImport("user32.dll", CharSet = CharSet.Ansi)] static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr hdcDst, IntPtr pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION blend, int flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("user32.dll")] static extern bool SetSystemCursor(IntPtr hcur, uint id);
    [DllImport("user32.dll")] static extern bool DestroyCursor(IntPtr hcur);
    [DllImport("user32.dll")] static extern IntPtr CreateCursor(IntPtr hInst, int xHot, int yHot, int w, int h, byte[] andPlane, byte[] xorPlane);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint param, IntPtr pv, uint winIni);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern bool GetWindowBand(IntPtr h, out uint band);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
}
