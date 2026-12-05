// SSH Drive 설치 프로그램: 필수 구성요소(WinFsp, SSHFS-Win)가 없으면 함께 설치하고, SshDrive.exe 를
// %LOCALAPPDATA%\Programs\SshDrive 에 놓고 시작 메뉴·자동 실행·"설정 > 앱" 제거 항목을 등록한 뒤 실행한다.
// 세 파일(SshDrive.exe, winfsp.msi, sshfs-win.msi)은 리소스로 들어 있어 인터넷 없이 설치된다.
// 관리자 권한은 필수 구성요소 설치 때 한 번만 요청한다(이미 있으면 요청하지 않음). /quiet = 묻지 않고 설치.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("SSH Drive Setup")]
[assembly: AssemblyProduct("SSH Drive")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

static class Setup
{
    const string Title = "SSH Drive Setup";
    const string Sshfs = @"C:\Program Files\SSHFS-Win\bin\sshfs.exe";

    static bool HasWinFsp()
    {
        foreach (string k in new string[] { @"SOFTWARE\WOW6432Node\WinFsp", @"SOFTWARE\WinFsp" })
            using (RegistryKey r = Registry.LocalMachine.OpenSubKey(k)) if (r != null && r.GetValue("InstallDir") != null) return true;
        return false;
    }

    static string Extract(string name, string dir)
    {
        string path = Path.Combine(dir, name);
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        using (FileStream f = File.Create(path)) s.CopyTo(f);
        return path;
    }

    static void Shortcut(string lnk, string target, string args)
    {
        Type t = Type.GetTypeFromProgID("WScript.Shell");
        object sh = Activator.CreateInstance(t);
        object l = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
        Type lt = l.GetType();
        lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, l, new object[] { target });
        lt.InvokeMember("Arguments", BindingFlags.SetProperty, null, l, new object[] { args });
        lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, l, new object[] { Path.GetDirectoryName(target) });
        lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, l, new object[] { target + ",0" });
        lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, l, null);
    }

    [STAThread]
    static int Main(string[] args)
    {
        bool quiet = Array.IndexOf(args, "/quiet") >= 0;
        Application.EnableVisualStyles();
        bool needFsp = !HasWinFsp(), needSshfs = !File.Exists(Sshfs);
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\SshDrive");
        string exe = Path.Combine(dir, "SshDrive.exe");
        bool upgrade = File.Exists(exe);

        if (!quiet)
        {
            string msg = (upgrade ? "Update" : "Install") + " SSH Drive.\n\nLocation: " + dir;
            if (needFsp || needSshfs)
                msg += "\n\nRequired components will also be installed (you will see one administrator prompt):"
                     + (needFsp ? "\n  - WinFsp" : "") + (needSshfs ? "\n  - SSHFS-Win" : "");
            if (MessageBox.Show(msg, Title, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return 1;
        }
        try
        {
            if (needFsp || needSshfs)
            {
                string tmp = Path.Combine(Path.GetTempPath(), "SshDriveSetup-" + Process.GetCurrentProcess().Id);
                Directory.CreateDirectory(tmp);
                string cmd = "";
                if (needFsp) cmd += "msiexec /i \"" + Extract("winfsp.msi", tmp) + "\" /qb /norestart";
                if (needSshfs) cmd += (cmd.Length > 0 ? " & " : "") + "msiexec /i \"" + Extract("sshfs-win.msi", tmp) + "\" /qb /norestart";
                var psi = new ProcessStartInfo("cmd.exe", "/c \"" + cmd + "\"");
                psi.Verb = "runas"; psi.UseShellExecute = true; psi.WindowStyle = ProcessWindowStyle.Hidden;
                try { using (Process p = Process.Start(psi)) p.WaitForExit(); }
                catch (System.ComponentModel.Win32Exception)
                {
                    MessageBox.Show("The administrator prompt was canceled, so the required components were not installed.", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 2;
                }
                finally { try { Directory.Delete(tmp, true); } catch { } }
                if (!File.Exists(Sshfs))
                {
                    MessageBox.Show("Could not confirm the SSHFS-Win installation. Please run setup again.", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 3;
                }
            }

            // 실행 중이면 끝낸다(남은 sshfs 는 새로 뜨는 SSH Drive 가 state.json 을 보고 정리한다).
            foreach (Process p in Process.GetProcessesByName("SshDrive")) { try { p.Kill(); p.WaitForExit(3000); } catch { } }
            Directory.CreateDirectory(dir);
            Extract("SshDrive.exe", dir);

            Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "SSH Drive.lnk"), exe, "--show");
            if (!upgrade)        // 자동 실행은 처음 설치할 때만 켠다. 이후에는 사용자가 프로그램에서 켜고 끈 상태를 따른다
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                    k.SetValue("SshDrive", "\"" + exe + "\"");
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\SshDrive"))
            {
                k.SetValue("DisplayName", "SSH Drive"); k.SetValue("DisplayVersion", "1.0.0"); k.SetValue("DisplayIcon", exe);
                k.SetValue("InstallLocation", dir); k.SetValue("UninstallString", "\"" + exe + "\" --uninstall");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord); k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            Process.Start(exe, quiet ? "" : "--show");
            return 0;
        }
        catch (Exception ex)
        {
            if (!quiet) MessageBox.Show("Setup failed:\n" + ex.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            else Console.Error.WriteLine(ex);
            return 4;
        }
    }
}
