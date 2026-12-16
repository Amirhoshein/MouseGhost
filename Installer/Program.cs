using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MouseGhostSetup
{
    static class Program
    {
        internal const string AppVersion = "1.0.0";
        const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MouseGhost";
        const string UninstName = "unins000.exe";

        internal static string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MouseGhost");

        internal static string ExePath { get { return Path.Combine(InstallDir, "MouseGhost.exe"); } }
        static string UninstallerPath { get { return Path.Combine(InstallDir, UninstName); } }
        static string StartMenuDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Mouse Ghost"); } }
        static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "Mouse Ghost.lnk"); } }

        [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint param, IntPtr pv, uint ini);

        // Creates a local self-signed code-signing certificate (private key NOT exportable), trusts it on this PC only,
        // and signs the exe. UIAccess (ghosts above Task Manager) needs a trusted signature + a secure folder like Program Files.
        const string SignScript = @"param([string]$Target)
$ErrorActionPreference = 'Stop'
$subject = 'CN=MouseGhost Local UIAccess'
try {
    $cert = Get-ChildItem Cert:\LocalMachine\My | Where-Object { $_.Subject -eq $subject -and $_.NotAfter -gt (Get-Date).AddDays(30) } | Select-Object -First 1
    if (-not $cert) {
        Write-Host 'Creating local code-signing certificate...'
        $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject -KeyExportPolicy NonExportable -KeyUsage DigitalSignature -HashAlgorithm SHA256 -KeyLength 2048 -CertStoreLocation Cert:\LocalMachine\My -NotAfter (Get-Date).AddYears(10)
    }
    $cer = Join-Path $env:TEMP 'MouseGhostLocalUIAccess.cer'
    [void](Export-Certificate -Cert $cert -FilePath $cer)
    [void](Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\Root)
    [void](Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\TrustedPublisher)
    Remove-Item $cer -Force -ErrorAction SilentlyContinue
    Write-Host 'Signing...'
    [void](Set-AuthenticodeSignature -FilePath $Target -Certificate $cert -HashAlgorithm SHA256)
    $status = (Get-AuthenticodeSignature -FilePath $Target).Status
    if ($status -ne 'Valid') { throw (""Signature status is '"" + $status + ""'."") }
    Write-Host 'Signature OK.'
} catch {
    Write-Host ('ERROR: ' + $_)
    exit 1
}
";

        const string RemoveCertScript = @"$ErrorActionPreference = 'Stop'
$subject = 'CN=MouseGhost Local UIAccess'
try {
    foreach ($store in 'My', 'Root', 'TrustedPublisher') {
        Get-ChildItem ('Cert:\LocalMachine\' + $store) | Where-Object { $_.Subject -eq $subject } | Remove-Item -Force
    }
} catch {
    Write-Host ('ERROR: ' + $_)
    exit 1
}
";

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string self = Path.GetFileName(Application.ExecutablePath);
            bool asUninstaller = self.StartsWith("unins", StringComparison.OrdinalIgnoreCase) || Array.IndexOf(args, "/uninstall") >= 0;
            if (asUninstaller)
            {
                RunUninstaller();
                return;
            }

            Application.Run(new WizardForm());
        }

        // ---------------- helpers ----------------
        internal static string ReadInstallLocation()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(UninstallKey))
                    if (k != null) return k.GetValue("InstallLocation") as string;
            }
            catch { }
            return null;
        }

        // UIAccess only works for an exe that is signed AND located in a secure folder (Program Files / Windows).
        internal static bool InSecureLocation(string dir)
        {
            try
            {
                string full = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
                string[] roots = {
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows)
                };
                foreach (string r in roots)
                    if (!string.IsNullOrEmpty(r) && full.StartsWith(r.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                        return true;
            }
            catch { }
            return false;
        }

        static void StopApp()
        {
            foreach (Process p in Process.GetProcessesByName("MouseGhost"))
            {
                try { p.Kill(); p.WaitForExit(3000); } catch { }
                finally { p.Dispose(); }
            }
            SystemParametersInfo(0x0057, 0, IntPtr.Zero, 0); // SPI_SETCURSORS: put the normal system cursors back
        }

        static bool Extract(string resource, string dest, bool required)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            {
                if (s == null)
                {
                    if (required) throw new InvalidOperationException("Missing embedded file: " + resource);
                    return false;
                }
                using (FileStream f = new FileStream(dest, FileMode.Create, FileAccess.Write))
                    s.CopyTo(f);
            }
            return true;
        }

        static void RunPowerShell(string script, string extraArgs, Action<string> log)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "mouseghost_" + Guid.NewGuid().ToString("N") + ".ps1");
            File.WriteAllText(tmp, script, new UTF8Encoding(true));
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe",
                    "-NoProfile -ExecutionPolicy Bypass -File \"" + tmp + "\" " + extraArgs);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (!string.IsNullOrEmpty(e.Data)) log("  " + e.Data); };
                    p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (!string.IsNullOrEmpty(e.Data)) log("  " + e.Data); };
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    p.WaitForExit();
                    if (p.ExitCode != 0)
                        throw new InvalidOperationException("PowerShell step failed (exit code " + p.ExitCode + ").");
                }
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
        }

        // A signed UIAccess / "run as administrator" exe must be started through ShellExecute (UseShellExecute = true);
        // starting it with CreateProcess directly can fail with "A referral was returned from the server".
        static void RunExe(string exe, string args, int timeoutMs)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            psi.WorkingDirectory = Path.GetDirectoryName(exe);
            using (Process p = Process.Start(psi))
            {
                if (p != null && !p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } }
            }
        }

        static bool StartupTaskExists()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", "/Query /TN \"MouseGhost\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    return p.ExitCode == 0;
                }
            }
            catch { return false; }
        }

        static void MakeShortcut(string path, string target, string workDir, string description)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            object lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
            Type lt = lnk.GetType();
            lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { target });
            lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { workDir });
            lt.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { description });
            lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, lnk, new object[] { target + ",0" });
            lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
            Marshal.ReleaseComObject(lnk);
            Marshal.ReleaseComObject(shell);
        }

        static bool DesktopRuntime10Present()
        {
            try
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", "Microsoft.WindowsDesktop.App");
                if (!Directory.Exists(d)) return false;
                foreach (string sub in Directory.GetDirectories(d))
                    if (Path.GetFileName(sub).StartsWith("10.", StringComparison.Ordinal)) return true;
            }
            catch { }
            return false;
        }

        // The app turns "Start with Windows" on by itself the first time it runs. Because the user already chose in Setup,
        // mark that first-run step as done so the app does not override the choice.
        static void MarkStartupInit()
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MouseGhost");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "settings.ini");
                List<string> lines = new List<string>();
                if (File.Exists(file))
                    foreach (string l in File.ReadAllLines(file))
                        if (!l.StartsWith("startupInit=", StringComparison.OrdinalIgnoreCase)) lines.Add(l);
                lines.Add("startupInit=1");
                File.WriteAllText(file, string.Join("\r\n", lines.ToArray()) + "\r\n");
            }
            catch { }
        }

        // returns null on success, otherwise a message for the user
        internal static string Launch()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(ExePath);
                psi.UseShellExecute = true;
                psi.WorkingDirectory = InstallDir;
                Process.Start(psi);

                for (int i = 0; i < 20; i++) // wait up to ~4 s for the app to appear
                {
                    Thread.Sleep(200);
                    if (Process.GetProcessesByName("MouseGhost").Length > 0) return null;
                }
                return "Mouse Ghost was started but did not stay running.\r\n\r\nIf you installed the .NET 10 build, make sure the .NET 10 Desktop Runtime is installed. " +
                       "You can also start Mouse Ghost from the Start menu.";
            }
            catch (Exception ex)
            {
                return "Mouse Ghost could not be started:\r\n" + ex.Message + "\r\n\r\nYou can start it from the Start menu.";
            }
        }

        // ---------------- install ----------------
        internal static bool Install(bool desktopShortcut, bool startup, Action<string> log, Action<int, string> progress)
        {
            try
            {
                bool uia = InSecureLocation(InstallDir);

                progress(5, "Stopping Mouse Ghost if it is running...");
                StopApp();

                progress(15, "Copying files...");
                log("Installing to " + InstallDir);
                Directory.CreateDirectory(InstallDir);
                string cfg = Path.Combine(InstallDir, "MouseGhost.exe.config");
                bool hasCfg = Extract("MouseGhost.exe.config", cfg, false);
                if (!hasCfg && File.Exists(cfg)) File.Delete(cfg);
                Extract(uia ? "MouseGhost.uiaccess.exe" : "MouseGhost.normal.exe", ExePath, true);
                File.WriteAllText(Path.Combine(InstallDir, "onewin.flag"), "1"); // one-window mode is always on

                if (!hasCfg && !DesktopRuntime10Present())
                    log("WARNING: the .NET 10 Desktop Runtime was not found. Install it from https://dotnet.microsoft.com/download/dotnet/10.0 or the app will not start.");

                if (uia)
                {
                    progress(35, "Creating a local certificate and signing the app...");
                    RunPowerShell(SignScript, "-Target \"" + ExePath + "\"", log);
                }
                else
                {
                    log("NOTE: the folder is outside Program Files, so the ghosts cannot appear above Task Manager (Windows only allows that from Program Files).");
                }

                progress(60, "Creating shortcuts...");
                Directory.CreateDirectory(StartMenuDir);
                MakeShortcut(Path.Combine(StartMenuDir, "Mouse Ghost.lnk"), ExePath, InstallDir, "Mouse Ghost");
                if (desktopShortcut) MakeShortcut(DesktopLink, ExePath, InstallDir, "Mouse Ghost");
                else if (File.Exists(DesktopLink)) File.Delete(DesktopLink);

                progress(75, "Creating the uninstaller...");
                string me = Path.GetFullPath(Application.ExecutablePath);
                if (!string.Equals(me, Path.GetFullPath(UninstallerPath), StringComparison.OrdinalIgnoreCase))
                    File.Copy(me, UninstallerPath, true);
                MakeShortcut(Path.Combine(StartMenuDir, "Uninstall Mouse Ghost.lnk"), UninstallerPath, InstallDir, "Uninstall Mouse Ghost");

                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(UninstallKey))
                {
                    k.SetValue("DisplayName", "Mouse Ghost");
                    k.SetValue("DisplayVersion", AppVersion);
                    k.SetValue("Publisher", "Mouse Ghost");
                    k.SetValue("InstallLocation", InstallDir);
                    k.SetValue("DisplayIcon", ExePath);
                    k.SetValue("UninstallString", "\"" + UninstallerPath + "\"");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }

                progress(90, startup ? "Enabling Start with Windows..." : "Finishing...");
                try
                {
                    MarkStartupInit();
                    RunExe(ExePath, "--set-startup " + (startup ? "on" : "off"), 20000);
                    if (startup && !StartupTaskExists())
                        log("WARNING: Start with Windows could not be enabled. You can turn it on from the tray icon menu (Settings > Start with Windows).");
                }
                catch (Exception ex)
                {
                    log("WARNING: could not change Start with Windows (" + ex.Message + "). You can toggle it from the tray icon menu.");
                }

                progress(100, "Done");
                return true;
            }
            catch (Exception ex)
            {
                log("ERROR: " + ex.Message);
                return false;
            }
        }

        // ---------------- uninstall ----------------
        static void RunUninstaller()
        {
            string self = Path.GetFullPath(Application.ExecutablePath);
            if (Path.GetFileName(self).StartsWith("unins", StringComparison.OrdinalIgnoreCase))
                InstallDir = Path.GetDirectoryName(self);
            else
            {
                string loc = ReadInstallLocation();
                if (!string.IsNullOrEmpty(loc)) InstallDir = loc;
            }

            if (MessageBox.Show("Are you sure you want to completely remove Mouse Ghost and all of its components?",
                    "Mouse Ghost Uninstall", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            UninstallForm f = new UninstallForm();
            f.ShowDialog();
            MessageBox.Show(f.Ok ? "Mouse Ghost was successfully removed from your computer."
                                 : "Mouse Ghost was removed, but some steps failed:\r\n\r\n" + f.Details,
                "Mouse Ghost Uninstall", MessageBoxButtons.OK, f.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        internal static bool Uninstall(Action<string> log)
        {
            bool ok = true;
            try { StopApp(); }
            catch (Exception ex) { log(ex.Message); ok = false; }

            try
            {
                if (File.Exists(ExePath)) RunExe(ExePath, "--set-startup off", 20000);
            }
            catch (Exception ex) { log(ex.Message); ok = false; }

            try { RunPowerShell(RemoveCertScript, "", log); }
            catch (Exception ex) { log(ex.Message); ok = false; }

            try
            {
                if (Directory.Exists(StartMenuDir)) Directory.Delete(StartMenuDir, true);
                if (File.Exists(DesktopLink)) File.Delete(DesktopLink);
                Registry.LocalMachine.DeleteSubKey(UninstallKey, false);
            }
            catch (Exception ex) { log(ex.Message); ok = false; }

            try
            {
                // delete only the files Setup installed (never the whole folder, in case it was a shared folder)
                foreach (string name in new string[] { "MouseGhost.exe", "MouseGhost.exe.config", "onewin.flag" })
                {
                    string p = Path.Combine(InstallDir, name);
                    if (File.Exists(p)) File.Delete(p);
                }

                bool selfInside = Path.GetFullPath(Application.ExecutablePath).StartsWith(InstallDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
                if (selfInside)
                {
                    // this uninstaller is running from inside the folder: remove it (and the empty folder) a moment after we exit
                    ProcessStartInfo psi = new ProcessStartInfo("cmd.exe",
                        "/c ping -n 4 127.0.0.1 >nul & del /f /q \"" + UninstallerPath + "\" & rmdir \"" + InstallDir + "\"");
                    psi.CreateNoWindow = true;
                    psi.UseShellExecute = false;
                    Process.Start(psi);
                }
                else
                {
                    if (File.Exists(UninstallerPath)) File.Delete(UninstallerPath);
                    try { Directory.Delete(InstallDir, false); } catch { } // only succeeds if the folder is empty
                }
            }
            catch (Exception ex) { log(ex.Message); ok = false; }

            return ok;
        }
    }

    // ===================== Uninstall progress window =====================
    sealed class UninstallForm : Form
    {
        public bool Ok = true;
        readonly StringBuilder details = new StringBuilder();
        public string Details { get { return details.ToString(); } }

        public UninstallForm()
        {
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "Mouse Ghost Uninstall";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ControlBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(380, 90);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Label l = new Label();
            l.Text = "Removing Mouse Ghost...";
            l.Left = 16; l.Top = 14; l.Width = 348; l.Height = 20;
            ProgressBar pb = new ProgressBar();
            pb.Style = ProgressBarStyle.Marquee;
            pb.Left = 16; pb.Top = 44; pb.Width = 348; pb.Height = 20;
            Controls.Add(l);
            Controls.Add(pb);

            Shown += delegate
            {
                Thread t = new Thread(delegate()
                {
                    Ok = Program.Uninstall(delegate(string line) { lock (details) { details.AppendLine(line); } });
                    BeginInvoke(new Action(delegate { Close(); }));
                });
                t.IsBackground = true;
                t.Start();
            };
        }
    }

    // ===================== Setup wizard =====================
    sealed class WizardForm : Form
    {
        const int W = 600, H = 420, HeaderH = 64, BottomH = 58;

        readonly string[] titles = {
            "Welcome to the Mouse Ghost Setup Wizard",
            "Select Destination Location",
            "Select Additional Tasks",
            "Ready to Install",
            "Installing",
            "Completing the Mouse Ghost Setup Wizard"
        };
        readonly string[] subs = {
            "This wizard will guide you through the installation of Mouse Ghost.",
            "Where should Mouse Ghost be installed?",
            "Which additional tasks should be performed?",
            "Setup is now ready to begin installing Mouse Ghost on your computer.",
            "Please wait while Setup installs Mouse Ghost on your computer.",
            "Mouse Ghost has been set up on your computer."
        };

        readonly Panel[] pages = new Panel[6];
        readonly Label headTitle, headSub, lblSecure, lblReady, lblStatus, lblFinish;
        readonly Button bBack, bNext, bCancel, bBrowse;
        readonly TextBox tbDir, tbLog;
        readonly CheckBox cbDesk, cbStartup, cbLaunch;
        readonly ProgressBar pb;
        int cur;
        bool installing, installOk;

        static Label MakeLabel(string text, int x, int y, int w, int h)
        {
            Label l = new Label();
            l.Text = text;
            l.Left = x; l.Top = y; l.Width = w; l.Height = h;
            return l;
        }

        public WizardForm()
        {
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = SystemFonts.MessageBoxFont;
            Text = "Setup - Mouse Ghost";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(W, H);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // ---- header banner ----
            Panel header = new Panel();
            header.Left = 0; header.Top = 0; header.Width = W; header.Height = HeaderH;
            header.BackColor = Color.White;
            headTitle = MakeLabel("", 16, 10, W - 32, 24);
            headTitle.Font = new Font(Font.FontFamily, 11f, FontStyle.Bold);
            headSub = MakeLabel("", 28, 36, W - 44, 22);
            header.Controls.Add(headTitle);
            header.Controls.Add(headSub);
            Controls.Add(header);

            Panel line1 = new Panel();
            line1.Left = 0; line1.Top = HeaderH; line1.Width = W; line1.Height = 1;
            line1.BackColor = SystemColors.ControlDark;
            Controls.Add(line1);

            // ---- pages ----
            for (int i = 0; i < pages.Length; i++)
            {
                pages[i] = new Panel();
                pages[i].Left = 0; pages[i].Top = HeaderH + 1; pages[i].Width = W; pages[i].Height = H - HeaderH - 1 - BottomH;
                pages[i].Visible = (i == 0);
                Controls.Add(pages[i]);
            }

            // page 0: welcome
            pages[0].Controls.Add(MakeLabel(
                "Mouse Ghost makes the mouse cursor look smoother by drawing extra cursor copies between the real positions.\r\n\r\n" +
                "Setup will also create a certificate that is trusted only on this PC and sign the app with it, so the cursor can appear " +
                "above Task Manager (Windows calls this UIAccess). Uninstalling removes the certificate again.\r\n\r\n" +
                "Click Next to continue, or Cancel to exit Setup.", 28, 20, W - 56, 220));

            // page 1: destination
            pages[1].Controls.Add(MakeLabel(
                "Setup will install Mouse Ghost into the following folder.\r\n\r\n" +
                "To continue, click Next. If you would like to select a different folder, click Browse.", 28, 16, W - 56, 60));
            tbDir = new TextBox();
            tbDir.Left = 28; tbDir.Top = 90; tbDir.Width = 430; tbDir.Height = 24;
            string existing = Program.ReadInstallLocation();
            tbDir.Text = string.IsNullOrEmpty(existing) ? Program.InstallDir : existing;
            tbDir.TextChanged += delegate { UpdateSecureLabel(); };
            bBrowse = new Button();
            bBrowse.Text = "Browse...";
            bBrowse.Left = 468; bBrowse.Top = 88; bBrowse.Width = 100; bBrowse.Height = 28;
            bBrowse.Click += OnBrowse;
            lblSecure = MakeLabel("", 28, 128, W - 56, 60);
            pages[1].Controls.Add(tbDir);
            pages[1].Controls.Add(bBrowse);
            pages[1].Controls.Add(lblSecure);
            UpdateSecureLabel();

            // page 2: tasks
            pages[2].Controls.Add(MakeLabel("Select the additional tasks you would like Setup to perform while installing Mouse Ghost, then click Next.", 28, 16, W - 56, 40));
            cbDesk = new CheckBox();
            cbDesk.Text = "Create a &desktop shortcut";
            cbDesk.Checked = true;
            cbDesk.Left = 40; cbDesk.Top = 70; cbDesk.Width = 500; cbDesk.Height = 24;
            cbStartup = new CheckBox();
            cbStartup.Text = "Start Mouse Ghost when &Windows starts";
            cbStartup.Checked = true;
            cbStartup.Left = 40; cbStartup.Top = 100; cbStartup.Width = 500; cbStartup.Height = 24;
            pages[2].Controls.Add(cbDesk);
            pages[2].Controls.Add(cbStartup);

            // page 3: ready
            lblReady = MakeLabel("", 28, 16, W - 56, 230);
            pages[3].Controls.Add(lblReady);

            // page 4: installing
            lblStatus = MakeLabel("Preparing...", 28, 24, W - 56, 22);
            pb = new ProgressBar();
            pb.Left = 28; pb.Top = 52; pb.Width = W - 56; pb.Height = 22;
            pb.Minimum = 0; pb.Maximum = 100;
            tbLog = new TextBox();
            tbLog.Multiline = true; tbLog.ReadOnly = true; tbLog.ScrollBars = ScrollBars.Vertical;
            tbLog.Left = 28; tbLog.Top = 90; tbLog.Width = W - 56; tbLog.Height = 150;
            pages[4].Controls.Add(lblStatus);
            pages[4].Controls.Add(pb);
            pages[4].Controls.Add(tbLog);

            // page 5: finished
            lblFinish = MakeLabel("", 28, 20, W - 56, 170);
            cbLaunch = new CheckBox();
            cbLaunch.Text = "&Launch Mouse Ghost";
            cbLaunch.Checked = true;
            cbLaunch.Left = 40; cbLaunch.Top = 205; cbLaunch.Width = 400; cbLaunch.Height = 24;
            pages[5].Controls.Add(lblFinish);
            pages[5].Controls.Add(cbLaunch);

            // ---- bottom bar ----
            Panel line2 = new Panel();
            line2.Left = 0; line2.Top = H - BottomH; line2.Width = W; line2.Height = 1;
            line2.BackColor = SystemColors.ControlDark;
            Controls.Add(line2);

            bBack = new Button();
            bBack.Text = "< Back";
            bBack.Left = 322; bBack.Top = H - BottomH + 14; bBack.Width = 84; bBack.Height = 28;
            bBack.Click += delegate { if (cur > 0 && cur <= 3) Go(cur - 1); };
            bNext = new Button();
            bNext.Text = "Next >";
            bNext.Left = 410; bNext.Top = H - BottomH + 14; bNext.Width = 84; bNext.Height = 28;
            bNext.Click += OnNext;
            bCancel = new Button();
            bCancel.Text = "Cancel";
            bCancel.Left = 504; bCancel.Top = H - BottomH + 14; bCancel.Width = 84; bCancel.Height = 28;
            bCancel.Click += delegate { Close(); };
            Controls.Add(bBack);
            Controls.Add(bNext);
            Controls.Add(bCancel);
            AcceptButton = bNext;

            FormClosing += OnFormClosing;
            Go(0);
        }

        void UpdateSecureLabel()
        {
            bool ok = Program.InSecureLocation(tbDir.Text.Trim());
            lblSecure.ForeColor = ok ? Color.DarkGreen : Color.DarkOrange;
            lblSecure.Text = ok
                ? "This folder is in Program Files: the app will be signed and can show the cursor above Task Manager."
                : "This folder is outside Program Files: Windows only allows the cursor above Task Manager from Program Files, so that feature will be unavailable.";
        }

        void Go(int i)
        {
            cur = i;
            for (int k = 0; k < pages.Length; k++) pages[k].Visible = (k == i);
            headTitle.Text = titles[i];
            headSub.Text = subs[i];
            bBack.Enabled = (i >= 1 && i <= 3);
            bNext.Text = (i == 3) ? "Install" : (i == 5 ? "Finish" : "Next >");
            bNext.Enabled = (i != 4);
            bCancel.Visible = (i <= 3);
            if (i == 3)
            {
                lblReady.Text = "Destination folder:\r\n      " + Program.InstallDir + "\r\n\r\nAdditional tasks:\r\n" +
                    (cbDesk.Checked ? "      Create a desktop shortcut\r\n" : "") +
                    (cbStartup.Checked ? "      Start Mouse Ghost when Windows starts\r\n" : "") +
                    ((!cbDesk.Checked && !cbStartup.Checked) ? "      (none)\r\n" : "") +
                    "\r\nClick Install to continue with the installation, or Back if you want to review or change any settings.";
            }
        }

        void OnBrowse(object sender, EventArgs e)
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "Select the folder where Setup should install Mouse Ghost, then click OK.";
                try { if (Directory.Exists(tbDir.Text)) d.SelectedPath = tbDir.Text; } catch { }
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string p = d.SelectedPath;
                try
                {
                    // if an existing folder that is not ours was chosen, install into a MouseGhost subfolder so Setup never mixes with other files
                    bool hasOurs = File.Exists(Path.Combine(p, "MouseGhost.exe"));
                    bool nonEmpty = Directory.Exists(p) && Directory.GetFileSystemEntries(p).Length > 0;
                    if (nonEmpty && !hasOurs && !string.Equals(Path.GetFileName(p.TrimEnd('\\')), "MouseGhost", StringComparison.OrdinalIgnoreCase))
                        p = Path.Combine(p, "MouseGhost");
                }
                catch { }
                tbDir.Text = p;
            }
        }

        bool ValidateDir()
        {
            string d = tbDir.Text.Trim().Trim('"');
            if (d.Length == 0 || !Path.IsPathRooted(d))
            {
                MessageBox.Show("Please enter a full folder path, for example C:\\Program Files\\MouseGhost.", "Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            try { d = Path.GetFullPath(d); }
            catch
            {
                MessageBox.Show("The folder path is not valid.", "Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            if (string.Equals(Path.GetPathRoot(d), d, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show("Please choose a folder, not the root of a drive.", "Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            if (!Program.InSecureLocation(d))
            {
                if (MessageBox.Show("This folder is outside Program Files.\r\n\r\nMouse Ghost will work, but the cursor cannot appear above Task Manager " +
                        "(Windows only allows that from Program Files).\r\n\r\nContinue with this folder?",
                        "Setup", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return false;
            }
            Program.InstallDir = d;
            return true;
        }

        void OnNext(object sender, EventArgs e)
        {
            switch (cur)
            {
                case 0: Go(1); break;
                case 1: if (ValidateDir()) Go(2); break;
                case 2: Go(3); break;
                case 3: StartInstall(); break;
                case 5:
                    if (installOk && cbLaunch.Checked)
                    {
                        Cursor = Cursors.WaitCursor;
                        string err = Program.Launch();
                        Cursor = Cursors.Default;
                        if (err != null) MessageBox.Show(err, "Mouse Ghost", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    Close();
                    break;
            }
        }

        void Log(string msg)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(Log), msg); return; }
            tbLog.AppendText(msg + "\r\n");
        }

        void Progress(int pct, string text)
        {
            if (InvokeRequired) { BeginInvoke(new Action<int, string>(Progress), pct, text); return; }
            pb.Value = Math.Max(0, Math.Min(100, pct));
            lblStatus.Text = text;
        }

        void StartInstall()
        {
            Go(4);
            installing = true;
            bool desk = cbDesk.Checked, startup = cbStartup.Checked;
            Thread t = new Thread(delegate()
            {
                bool ok = Program.Install(desk, startup, Log, Progress);
                BeginInvoke(new Action(delegate
                {
                    installing = false;
                    installOk = ok;
                    ShowFinish(ok);
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        void ShowFinish(bool ok)
        {
            Go(5);
            if (ok)
            {
                headTitle.Text = titles[5];
                lblFinish.Text = "Setup has finished installing Mouse Ghost on your computer. The application can be started from its shortcut or from the tray icon.\r\n\r\n" +
                                 "Click Finish to exit Setup.";
                StringBuilder warn = new StringBuilder();
                foreach (string l in tbLog.Lines)
                    if (l.StartsWith("WARNING") || l.StartsWith("NOTE")) warn.AppendLine(l);
                if (warn.Length > 0) lblFinish.Text += "\r\n\r\n" + warn.ToString();
                cbLaunch.Visible = true;
            }
            else
            {
                headTitle.Text = "Setup Failed";
                headSub.Text = "Mouse Ghost could not be installed.";
                lblFinish.Text = "Setup could not finish the installation. Details:\r\n\r\n" + tbLog.Text;
                cbLaunch.Visible = false;
            }
        }

        void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (installing) { e.Cancel = true; return; }
            if (cur < 4 && e.CloseReason == CloseReason.UserClosing)
            {
                if (MessageBox.Show("Setup is not complete. If you exit now, Mouse Ghost will not be installed.\r\n\r\nExit Setup?",
                        "Exit Setup", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    e.Cancel = true;
            }
        }
    }
}
