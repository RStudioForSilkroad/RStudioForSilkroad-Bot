using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

// Installer of Silkroad R Studio: one exe that carries the program (resource "app.exe") and its version ("version.txt").
//   Setup.exe                 installs with a small window (folder, shortcuts, launch)
//   Setup.exe /S              silent install; /dir=PATH, /nodesktop, /nostartmenu, /start
//   Uninstall.exe             (copied next to the program) removes it; /S silent, /purge also deletes settings and logs
// Per-user install: no administrator rights, nothing outside the install folder, the Start menu / desktop shortcuts and one registry key
// under HKCU. The program updates itself in place, so the install folder must be writable by the user.
// Exit codes: 0 done, 1 error, 2 cancelled, 3 the program is still running.

sealed class Options
{
    internal string Dir;
    internal bool Desktop = true, StartMenu = true, Launch = true, Silent, Purge;
}

static class Setup
{
    internal const string AppName = "Silkroad R Studio";
    internal const string ExeName = "SilkroadRStudio.exe";
    internal const string UninstallName = "Uninstall.exe";
    const string RegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SilkroadRStudio";

    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    internal static string Version
    {
        get
        {
            using (var s = Resource("version.txt"))
            using (var r = new StreamReader(s))
                return r.ReadToEnd().Trim();
        }
    }

    internal static Stream Resource(string name)
    {
        var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (s == null)
            throw new InvalidOperationException("Kurulum dosyası eksik: " + name);
        return s;
    }

    [STAThread]
    static int Main(string[] args)
    {
        var o = new Options();
        bool uninstall = false, explicitLaunch = false;
        string shot = null;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i], low = a.ToLowerInvariant();
            if (low == "/s" || low == "/silent")
                o.Silent = true;
            else if (low == "/uninstall")
                uninstall = true;
            else if (low == "/nodesktop")
                o.Desktop = false;
            else if (low == "/nostartmenu")
                o.StartMenu = false;
            else if (low == "/nostart")
                o.Launch = false;
            else if (low == "/start")
                explicitLaunch = true;
            else if (low == "/purge")
                o.Purge = true;
            else if (low.StartsWith("/dir="))
                o.Dir = a.Substring(5).Trim('"');
            else if (low == "/dir" && i + 1 < args.Length)
                o.Dir = args[++i];
            else if (low == "/shot" && i + 1 < args.Length)
                shot = args[++i];
        }
        if (o.Silent && !explicitLaunch)
            o.Launch = false;
        string self = Application.ExecutablePath;
        if (Path.GetFileName(self).StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase))
            uninstall = true;
        if (Environment.OSVersion.Version.Major >= 6)
            SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            if (uninstall)
                return RunUninstall(o, self);
            if (string.IsNullOrEmpty(o.Dir))
                o.Dir = DefaultDir();
            if (o.Silent)
                return RunSilentInstall(o);
            var form = new SetupForm(o);
            if (shot != null)
            {
                form.Show();
                Application.DoEvents();
                using (var bmp = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                    bmp.Save(shot, System.Drawing.Imaging.ImageFormat.Png);
                }
                form.Dispose();
                return 0;
            }
            Application.Run(form);
            return form.ExitCode;
        }
        catch (Exception e)
        {
            if (!o.Silent)
                MessageBox.Show(e.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    // ---- install ----------------------------------------------------------------------------------------------------------------------

    internal static string DefaultDir()
    {
        string existing = InstalledDir();
        if (existing != null && Directory.Exists(existing))
            return existing;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);
    }

    internal static string InstalledDir()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(RegKey))
            return k == null ? null : k.GetValue("InstallLocation") as string;
    }

    internal static string DesktopLink
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"); }
    }

    internal static string MenuFolder
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName); }
    }

    internal static string DataFolder
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SilkroadRStudio"); }
    }

    internal static string CheckDir(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir))
            throw new InvalidOperationException("Kurulum klasörünü yaz.");
        string full;
        try
        {
            full = Path.GetFullPath(dir.Trim());
        }
        catch (Exception)
        {
            throw new InvalidOperationException("Kurulum klasörü geçersiz.");
        }
        if (Path.GetPathRoot(full).TrimEnd('\\') == full.TrimEnd('\\'))
            throw new InvalidOperationException("Diskin kök klasörüne kurulmaz; bir alt klasör seç.");
        return full.TrimEnd('\\');
    }

    // The program's own processes that run from this folder.
    internal static List<Process> Running(string dir)
    {
        var list = new List<Process>();
        string exe = Path.Combine(dir, ExeName);
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)))
        {
            try
            {
                if (string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(p);
                    continue;
                }
            }
            catch (Exception) { }
            p.Dispose();
        }
        return list;
    }

    // Asks the running program to close (the way a user does) and waits; returns how many are still alive.
    internal static int CloseRunning(string dir)
    {
        var list = Running(dir);
        foreach (var p in list)
            try { p.CloseMainWindow(); } catch (Exception) { }
        int left = 0;
        foreach (var p in list)
        {
            try
            {
                if (!p.WaitForExit(10000))
                    left++;
            }
            catch (Exception) { }
            p.Dispose();
        }
        return left;
    }

    internal static void Install(Options o, Action<int, string> progress)
    {
        string dir = CheckDir(o.Dir);
        progress(3, "Klasör hazırlanıyor");
        Directory.CreateDirectory(dir);
        string probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(probe, "x");
            File.Delete(probe);
        }
        catch (Exception)
        {
            throw new InvalidOperationException("Bu klasöre yazılamıyor: " + dir + "\nKullanıcı klasörünün altında bir klasör seç (yönetici izni gerekmez).");
        }
        string exe = Path.Combine(dir, ExeName), uninstaller = Path.Combine(dir, UninstallName);
        string temp = Path.Combine(dir, ".setup-" + Guid.NewGuid().ToString("N") + ".tmp");
        long total;
        try
        {
            using (var src = Resource("app.exe"))
            using (var dst = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                total = src.Length;
                var buf = new byte[256 * 1024];
                long done = 0;
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    dst.Write(buf, 0, n);
                    done += n;
                    progress(5 + (int)(done * 75 / Math.Max(1, total)), "Program dosyası yazılıyor");
                }
            }
            if (File.Exists(exe))
                File.Delete(exe);
            File.Move(temp, exe);
        }
        catch (Exception)
        {
            try { File.Delete(temp); } catch (Exception) { }
            throw;
        }
        progress(82, "Kaldırma programı yazılıyor");
        string self = Application.ExecutablePath;
        if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(uninstaller), StringComparison.OrdinalIgnoreCase))
            File.Copy(self, uninstaller, true);
        progress(88, "Kısayollar");
        if (o.StartMenu)
        {
            MakeShortcut(Path.Combine(MenuFolder, AppName + ".lnk"), exe, dir, AppName, exe + ",0");
            MakeShortcut(Path.Combine(MenuFolder, AppName + " kaldır.lnk"), uninstaller, dir, AppName + " kaldır", exe + ",0", "/uninstall");
        }
        if (o.Desktop)
            MakeShortcut(DesktopLink, exe, dir, AppName, exe + ",0");
        progress(95, "Windows kaydı");
        using (var k = Registry.CurrentUser.CreateSubKey(RegKey))
        {
            k.SetValue("DisplayName", AppName);
            k.SetValue("DisplayVersion", Version);
            k.SetValue("Publisher", AppName);
            k.SetValue("InstallLocation", dir);
            k.SetValue("DisplayIcon", exe + ",0");
            k.SetValue("UninstallString", "\"" + uninstaller + "\" /uninstall");
            k.SetValue("QuietUninstallString", "\"" + uninstaller + "\" /uninstall /S");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.SetValue("EstimatedSize", (int)((new FileInfo(exe).Length + new FileInfo(uninstaller).Length) / 1024), RegistryValueKind.DWord);
            k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
        }
        progress(100, "Kurulum tamamlandı");
    }

    internal static void MakeShortcut(string link, string target, string workDir, string description, string icon, string arguments = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link));
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(shellType);
        object sc = null;
        try
        {
            sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { link });
            Type t = sc.GetType();
            t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
            t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { workDir });
            t.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { description });
            t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { icon });
            if (arguments != null)
                t.InvokeMember("Arguments", BindingFlags.SetProperty, null, sc, new object[] { arguments });
            t.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }
        finally
        {
            if (sc != null)
                Marshal.ReleaseComObject(sc);
            Marshal.ReleaseComObject(shell);
        }
    }

    static int RunSilentInstall(Options o)
    {
        string dir = CheckDir(o.Dir);
        o.Dir = dir;
        if (Running(dir).Count > 0 && CloseRunning(dir) > 0)
            return 3;
        Install(o, delegate { });
        if (o.Launch)
            Launch(dir);
        return 0;
    }

    internal static void Launch(string dir)
    {
        Process.Start(new ProcessStartInfo(Path.Combine(dir, ExeName)) { UseShellExecute = false, WorkingDirectory = dir });
    }

    // ---- uninstall --------------------------------------------------------------------------------------------------------------------

    static int RunUninstall(Options o, string self)
    {
        string dir = o.Dir;
        if (string.IsNullOrEmpty(dir))
            dir = InstalledDir();
        if (string.IsNullOrEmpty(dir) && Path.GetFileName(self).StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase))
            dir = Path.GetDirectoryName(self);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            if (!o.Silent)
                MessageBox.Show(AppName + " kurulu görünmüyor.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return o.Silent ? 1 : 0;
        }
        dir = Path.GetFullPath(dir).TrimEnd('\\');
        // This file lives in the install folder and cannot delete itself there: run a copy from the temp folder.
        string selfDir = Path.GetDirectoryName(Path.GetFullPath(self)).TrimEnd('\\');
        if (string.Equals(selfDir, dir, StringComparison.OrdinalIgnoreCase))
        {
            string copy = Path.Combine(Path.GetTempPath(), "SilkroadRStudio-kaldir-" + Guid.NewGuid().ToString("N") + ".exe");
            File.Copy(self, copy, true);
            string args = "/uninstall /dir \"" + dir + "\"" + (o.Silent ? " /S" : "") + (o.Purge ? " /purge" : "");
            Process.Start(new ProcessStartInfo(copy, args) { UseShellExecute = false });
            return 0;
        }
        try
        {
            if (!o.Silent)
            {
                if (MessageBox.Show(AppName + " bilgisayardan kaldırılsın mı?", AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return 2;
                o.Purge = MessageBox.Show("Ayarlar, öğrenilen yollar ve günlükler de silinsin mi?\n" + DataFolder + "\n\nSonra yeniden kurarsan ayarların kalmasını istiyorsan Hayır'ı seç.",
                    AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            }
            if (Running(dir).Count > 0 && CloseRunning(dir) > 0)
            {
                if (!o.Silent)
                    MessageBox.Show(AppName + " hâlâ açık. Programı kapatıp kaldırmayı yeniden çalıştır.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 3;
            }
            Remove(dir, o.Purge);
            if (!o.Silent)
                MessageBox.Show(AppName + " kaldırıldı.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        finally
        {
            ScheduleSelfDelete(self);
        }
    }

    static void Remove(string dir, bool purge)
    {
        string exe = Path.Combine(dir, ExeName);
        if (File.Exists(exe))
            File.Delete(exe);
        foreach (string leftover in new[] { exe + ".previous.exe", Path.Combine(dir, UninstallName) })
            DeleteQuiet(leftover);
        if (Directory.Exists(dir))
            foreach (string f in Directory.GetFiles(dir, ".silkroadrstudio-update-*.tmp"))
                DeleteQuiet(f);
        DeleteQuiet(DesktopLink);
        DeleteQuiet(Path.Combine(MenuFolder, AppName + ".lnk"));
        DeleteQuiet(Path.Combine(MenuFolder, AppName + " kaldır.lnk"));
        RemoveIfEmpty(MenuFolder);
        Registry.CurrentUser.DeleteSubKeyTree(RegKey, false);
        RemoveIfEmpty(dir);
        if (purge && Directory.Exists(DataFolder))
            Directory.Delete(DataFolder, true);
    }

    static void DeleteQuiet(string file)
    {
        try
        {
            if (File.Exists(file))
                File.Delete(file);
        }
        catch (Exception) { }
    }

    static void RemoveIfEmpty(string dir)
    {
        try
        {
            if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0)
                Directory.Delete(dir);
        }
        catch (Exception) { }
    }

    static void ScheduleSelfDelete(string self)
    {
        try
        {
            if (!Path.GetFileName(self).StartsWith("SilkroadRStudio-kaldir-", StringComparison.OrdinalIgnoreCase))
                return;
            Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 >nul & del /f /q \"" + self + "\"") { CreateNoWindow = true,
                UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        }
        catch (Exception) { }
    }
}

sealed class SetupForm : Form
{
    static readonly Color Stone = Color.FromArgb(46, 43, 39), Bronze = Color.FromArgb(176, 141, 87), Paper = Color.FromArgb(245, 243, 239),
        Ink = Color.FromArgb(38, 36, 33), Muted = Color.FromArgb(110, 104, 96), Bad = Color.FromArgb(176, 52, 40);

    readonly Options o;
    readonly TextBox path = new TextBox();
    readonly CheckBox desktop = new CheckBox(), menu = new CheckBox(), launch = new CheckBox();
    readonly Button install = new Button(), cancel = new Button(), browse = new Button();
    readonly ProgressBar bar = new ProgressBar();
    readonly Label status = new Label();
    bool busy, finished;
    internal int ExitCode = 2;

    internal SetupForm(Options options)
    {
        o = options;
        bool update = Setup.InstalledDir() != null;
        Text = Setup.AppName + " kurulum";
        Font = new Font("Segoe UI", 9F);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        ClientSize = new Size(560, 428);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Paper;
        ForeColor = Ink;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

        var header = new Panel { Dock = DockStyle.Top, Height = 92, BackColor = Stone };
        header.Controls.Add(new Label { Text = Setup.AppName, Font = new Font("Segoe UI Semibold", 20F), ForeColor = Color.White, AutoSize = true,
            Location = new Point(26, 12), BackColor = Color.Transparent });
        header.Controls.Add(new Label { Text = (update ? "Güncelleme" : "Kurulum") + " · sürüm " + Setup.Version, ForeColor = Color.FromArgb(214, 190, 150),
            AutoSize = true, Location = new Point(30, 58), BackColor = Color.Transparent });
        Controls.Add(header);

        AddLabel("Kurulum klasörü", 28, 110, Ink, true);
        path.Location = new Point(28, 134);
        path.Width = 410;
        path.Text = o.Dir;
        Controls.Add(path);
        browse.Text = "Gözat…";
        browse.Location = new Point(446, 132);
        browse.Size = new Size(86, 27);
        browse.FlatStyle = FlatStyle.System;
        browse.Click += delegate { Browse(); };
        Controls.Add(browse);

        Check(desktop, "Masaüstüne kısayol koy", 28, 182, o.Desktop);
        Check(menu, "Başlat menüsüne kısayol koy", 28, 210, o.StartMenu);
        Check(launch, "Kurulum bitince programı aç", 28, 238, o.Launch);

        var note = AddLabel("Yönetici izni gerekmez. Ayarlar ve günlükler ayrı bir klasörde tutulur (" + Setup.DataFolder + "), program yeni sürümleri kendisi " +
            "indirip kurar. Kaldırmak için Ayarlar > Uygulamalar'ı kullan.", 28, 276, Muted, false);
        note.Size = new Size(504, 58);

        bar.Location = new Point(28, 340);
        bar.Size = new Size(504, 10);
        bar.Visible = false;
        Controls.Add(bar);
        status.Location = new Point(28, 356);
        status.Size = new Size(504, 20);
        status.ForeColor = Muted;
        Controls.Add(status);

        install.Text = update ? "Güncelle" : "Kur";
        install.Location = new Point(332, 384);
        install.Size = new Size(100, 32);
        install.FlatStyle = FlatStyle.Flat;
        install.FlatAppearance.BorderColor = Bronze;
        install.BackColor = Bronze;
        install.ForeColor = Color.White;
        install.Font = new Font("Segoe UI Semibold", 9F);
        install.Click += delegate { OnInstallClick(); };
        Controls.Add(install);
        cancel.Text = "İptal";
        cancel.Location = new Point(440, 384);
        cancel.Size = new Size(92, 32);
        cancel.FlatStyle = FlatStyle.System;
        cancel.Click += delegate { Close(); };
        Controls.Add(cancel);
        AcceptButton = install;
        CancelButton = cancel;
    }

    Label AddLabel(string text, int x, int y, Color color, bool bold)
    {
        var l = new Label { Text = text, Location = new Point(x, y), AutoSize = !text.Contains(" · ") && text.Length < 40, ForeColor = color };
        if (bold)
            l.Font = new Font(Font, FontStyle.Bold);
        Controls.Add(l);
        return l;
    }

    void Check(CheckBox box, string text, int x, int y, bool value)
    {
        box.Text = text;
        box.Location = new Point(x, y);
        box.AutoSize = true;
        box.Checked = value;
        Controls.Add(box);
    }

    void Browse()
    {
        using (var d = new FolderBrowserDialog { Description = "Kurulum klasörünü seç", SelectedPath = path.Text })
            if (d.ShowDialog(this) == DialogResult.OK)
                path.Text = d.SelectedPath;
    }

    void SetBusy(bool value)
    {
        busy = value;
        path.Enabled = browse.Enabled = desktop.Enabled = menu.Enabled = launch.Enabled = !value;
        install.Enabled = !value;
        cancel.Enabled = !value;
    }

    void OnInstallClick()
    {
        if (finished)
        {
            if (ExitCode == 0 && launch.Checked)
                try { Setup.Launch(Setup.CheckDir(path.Text)); } catch (Exception) { }
            Close();
            return;
        }
        string dir;
        try
        {
            dir = Setup.CheckDir(path.Text);
        }
        catch (Exception e)
        {
            Fail(e.Message);
            return;
        }
        o.Dir = dir;
        o.Desktop = desktop.Checked;
        o.StartMenu = menu.Checked;
        if (Setup.Running(dir).Count > 0)
        {
            if (MessageBox.Show(this, Setup.AppName + " şu an açık. Kapatılıp kuruluma devam edilsin mi?", Setup.AppName, MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            SetBusy(true);
            status.ForeColor = Muted;
            status.Text = "Program kapatılıyor…";
            Application.DoEvents();
            if (Setup.CloseRunning(dir) > 0)
            {
                SetBusy(false);
                Fail(Setup.AppName + " kapanmadı. Programdan çık ve yeniden dene.");
                return;
            }
        }
        SetBusy(true);
        bar.Visible = true;
        bar.Value = 0;
        status.ForeColor = Muted;
        var worker = new BackgroundWorker { WorkerReportsProgress = true };
        worker.DoWork += delegate(object s, DoWorkEventArgs e)
        {
            Setup.Install(o, delegate(int percent, string text) { worker.ReportProgress(Math.Min(100, Math.Max(0, percent)), text); });
        };
        worker.ProgressChanged += delegate(object s, ProgressChangedEventArgs e)
        {
            bar.Value = e.ProgressPercentage;
            status.Text = (string)e.UserState + "…";
        };
        worker.RunWorkerCompleted += delegate(object s, RunWorkerCompletedEventArgs e)
        {
            SetBusy(false);
            if (e.Error != null)
            {
                bar.Visible = false;
                Fail(e.Error.Message);
                return;
            }
            finished = true;
            ExitCode = 0;
            bar.Value = 100;
            status.ForeColor = Muted;
            status.Text = "Kurulum tamamlandı: " + o.Dir;
            install.Text = "Bitir";
            cancel.Visible = false;
            launch.Enabled = true;
        };
        worker.RunWorkerAsync();
    }

    void Fail(string message)
    {
        status.ForeColor = Bad;
        status.Text = message.Replace('\n', ' ');
        ExitCode = 1;
        MessageBox.Show(this, message, Setup.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (busy)
            e.Cancel = true;
        base.OnFormClosing(e);
    }
}
