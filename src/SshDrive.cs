// SSH Drive: SSH 로 접속 가능한 서버·장비를 Windows 네트워크 드라이브(SSHFS/WinFsp)로 붙이고,
// 끊기면 스스로 다시 붙이는 트레이 프로그램. 단일 exe, .NET Framework 4.8(Windows 10/11 기본 포함) 외 의존성 없음.
// 빌드: build.bat (Windows 내장 csc.exe 사용 → C# 5 문법만 쓴다: $"" / ?. / out var 금지)
// 설정·로그는 exe 와 같은 폴더(쓰기 불가면 %APPDATA%\SshDrive): connections.json, state.json, ssh-drive.log
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("SSH Drive")]
[assembly: AssemblyProduct("SSH Drive")]
[assembly: AssemblyDescription("Mount SSH servers as Windows drives and keep them connected")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

// ---- 최소 JSON 읽기/쓰기 (외부 어셈블리를 불러오지 않기 위해 직접 구현) ----------------------------
static class Json
{
    public static object Parse(string s) { int i = 0; return Val(s, ref i); }

    static void Ws(string s, ref int i) { while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == '\uFEFF')) i++; }

    static object Val(string s, ref int i)
    {
        Ws(s, ref i);
        char c = s[i];
        if (c == '{')
        {
            i++;
            var d = new Dictionary<string, object>();
            Ws(s, ref i);
            if (s[i] == '}') { i++; return d; }
            while (true)
            {
                Ws(s, ref i);
                string k = Str(s, ref i);
                Ws(s, ref i);
                if (s[i] != ':') throw new FormatException("JSON: missing ':'");
                i++;
                d[k] = Val(s, ref i);
                Ws(s, ref i);
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; return d; }
                throw new FormatException("JSON: bad object");
            }
        }
        if (c == '[')
        {
            i++;
            var l = new List<object>();
            Ws(s, ref i);
            if (s[i] == ']') { i++; return l; }
            while (true)
            {
                l.Add(Val(s, ref i));
                Ws(s, ref i);
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; return l; }
                throw new FormatException("JSON: bad array");
            }
        }
        if (c == '"') return Str(s, ref i);
        if (string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
        if (string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
        if (string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
        int st = i;
        while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
        if (i == st) throw new FormatException("JSON: bad value");
        return double.Parse(s.Substring(st, i - st), CultureInfo.InvariantCulture);
    }

    static string Str(string s, ref int i)
    {
        if (s[i] != '"') throw new FormatException("JSON: bad string");
        i++;
        var sb = new StringBuilder();
        while (true)
        {
            char c = s[i++];
            if (c == '"') break;
            if (c != '\\') { sb.Append(c); continue; }
            char e = s[i++];
            switch (e)
            {
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'u': sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16)); i += 4; break;
                default: sb.Append(e); break;
            }
        }
        return sb.ToString();
    }

    public static string Q(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (char c in s ?? "")
        {
            if (c == '"') sb.Append("\\\"");
            else if (c == '\\') sb.Append("\\\\");
            else if (c == '\n') sb.Append("\\n");
            else if (c == '\r') sb.Append("\\r");
            else if (c == '\t') sb.Append("\\t");
            else if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
            else sb.Append(c);
        }
        return sb.Append('"').ToString();
    }

    public static string S(Dictionary<string, object> d, string k, string def)
    {
        object v;
        return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : def;
    }
    public static int I(Dictionary<string, object> d, string k, int def)
    {
        object v;
        if (!d.TryGetValue(k, out v) || v == null) return def;
        try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { return def; }
    }
    public static bool B(Dictionary<string, object> d, string k, bool def)
    {
        object v;
        return d.TryGetValue(k, out v) && v is bool ? (bool)v : def;
    }
}

sealed class Conn
{
    public string Name = "", Host = "", User = "root", Auth = "password", PasswordEnc = "", KeyFile = "", Folder = "/", Drive = "", ExtraOptions = "";
    public int Port = 22;
    public bool Enabled = true;

    public Conn Clone() { return (Conn)MemberwiseClone(); }
    public string Sig() { return string.Join("\u0001", Name, Host, Port.ToString(), User, Auth, PasswordEnc, KeyFile, Folder, Drive, ExtraOptions, Enabled ? "1" : "0"); }
    public string Target() { return User + "@" + Host + (Port != 22 ? ":" + Port : "") + " " + Folder; }
}

sealed class Mount
{
    public Conn Cfg;
    public Process Proc;
    public Task<string> Err;
    public string State = "offline", Detail = "";
    public int Fail;
    public DateTime Since = DateTime.Now, RetryAt = DateTime.MinValue;
    public bool Paused;
}

// ---- 설정 / 마운트 감시 --------------------------------------------------------------------------
static class Core
{
    public const string DefaultSshfs = @"C:\Program Files\SSHFS-Win\bin\sshfs.exe";
    public static string Dir, CfgPath, LogPath, StatePath;
    public static int Interval = 5;
    static string customBin = "";
    static DateTime cfgStamp = DateTime.MinValue;
    static string stateSig;
    public static readonly SortedDictionary<string, Mount> Mounts = new SortedDictionary<string, Mount>(StringComparer.OrdinalIgnoreCase);

    // Windows 를 끄거나 다시 시작하는 중인지. 이때 sshfs 를 새로 띄우면 세션이 닫히는 중이라 시작하지 못하고
    // "응용 프로그램을 제대로 시작하지 못했습니다(0xc0000142)" 팝업이 뜬다.
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    public static volatile bool Ending;
    public static bool SessionEnding { get { return Ending || GetSystemMetrics(0x2000 /* SM_SHUTTINGDOWN */) != 0; } }

    public static string SshfsBin { get { return customBin.Length > 0 ? customBin : DefaultSshfs; } }

    public static string Label(string state)
    {
        switch (state)
        {
            case "connected": return "Connected";
            case "connecting": return "Connecting";
            case "offline": return "Offline";
            case "error": return "Error";
            case "paused": return "Disabled";
        }
        return state;
    }

    public static void Init()
    {
        Dir = Path.GetDirectoryName(Application.ExecutablePath);
        try { string t = Path.Combine(Dir, ".write-test"); File.WriteAllText(t, ""); File.Delete(t); }
        catch
        {   // Program Files 등 쓰기 불가 위치에 둔 경우
            Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SshDrive");
            Directory.CreateDirectory(Dir);
        }
        CfgPath = Path.Combine(Dir, "connections.json");
        LogPath = Path.Combine(Dir, "ssh-drive.log");
        StatePath = Path.Combine(Dir, "state.json");
    }

    public static void Log(string msg)
    {
        try
        {
            var fi = new FileInfo(LogPath);
            if (fi.Exists && fi.Length > 1024 * 1024) { File.Delete(LogPath + ".1"); File.Move(LogPath, LogPath + ".1"); }
            File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + msg + "\r\n", new UTF8Encoding(false));
        }
        catch { }
    }

    // 비밀번호는 DPAPI(현재 Windows 계정 전용)로 암호화해 저장한다. PowerShell ConvertFrom-SecureString 과 같은 형식.
    public static string Protect(string plain)
    {
        byte[] b = ProtectedData.Protect(Encoding.Unicode.GetBytes(plain), null, DataProtectionScope.CurrentUser);
        var sb = new StringBuilder(b.Length * 2);
        foreach (byte x in b) sb.Append(x.ToString("x2"));
        return sb.ToString();
    }
    public static string Unprotect(string hex)
    {
        try
        {
            var b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return Encoding.Unicode.GetString(ProtectedData.Unprotect(b, null, DataProtectionScope.CurrentUser));
        }
        catch { return ""; }
    }

    public static List<Conn> Conns()
    {
        var l = new List<Conn>();
        foreach (var m in Mounts.Values) l.Add(m.Cfg.Clone());
        return l;
    }

    public static void SaveConns(List<Conn> list)
    {
        list.Sort(delegate(Conn a, Conn b) { return string.CompareOrdinal(a.Drive, b.Drive); });
        var sb = new StringBuilder();
        sb.Append("{\r\n  \"intervalSec\": ").Append(Interval).Append(",\r\n");
        if (customBin.Length > 0) sb.Append("  \"sshfsBinary\": ").Append(Json.Q(customBin)).Append(",\r\n");
        sb.Append("  \"connections\": [");
        for (int i = 0; i < list.Count; i++)
        {
            Conn c = list[i];
            sb.Append(i == 0 ? "\r\n" : ",\r\n").Append("    {\r\n");
            sb.Append("      \"name\": ").Append(Json.Q(c.Name)).Append(",\r\n");
            sb.Append("      \"host\": ").Append(Json.Q(c.Host)).Append(",\r\n");
            sb.Append("      \"port\": ").Append(c.Port).Append(",\r\n");
            sb.Append("      \"user\": ").Append(Json.Q(c.User)).Append(",\r\n");
            sb.Append("      \"auth\": ").Append(Json.Q(c.Auth)).Append(",\r\n");
            sb.Append("      \"passwordEnc\": ").Append(Json.Q(c.PasswordEnc)).Append(",\r\n");
            sb.Append("      \"keyFile\": ").Append(Json.Q(c.KeyFile)).Append(",\r\n");
            sb.Append("      \"folder\": ").Append(Json.Q(c.Folder)).Append(",\r\n");
            sb.Append("      \"drive\": ").Append(Json.Q(c.Drive)).Append(",\r\n");
            sb.Append("      \"extraOptions\": ").Append(Json.Q(c.ExtraOptions)).Append(",\r\n");
            sb.Append("      \"enabled\": ").Append(c.Enabled ? "true" : "false").Append("\r\n    }");
        }
        sb.Append(list.Count > 0 ? "\r\n  ]\r\n}\r\n" : "]\r\n}\r\n");
        File.WriteAllText(CfgPath, sb.ToString(), new UTF8Encoding(false));
    }

    public static void Reload(bool force)
    {
        if (!File.Exists(CfgPath)) SaveConns(new List<Conn>());
        DateTime stamp = File.GetLastWriteTimeUtc(CfgPath);
        if (!force && stamp == cfgStamp) return;
        var list = new List<Conn>();
        bool migrated = false;
        try
        {
            var root = (Dictionary<string, object>)Json.Parse(File.ReadAllText(CfgPath, Encoding.UTF8));
            Interval = Math.Max(2, Json.I(root, "intervalSec", 5));
            customBin = Json.S(root, "sshfsBinary", "");
            object arr;
            if (root.TryGetValue("connections", out arr) && arr is List<object>)
            {
                foreach (object o in (List<object>)arr)
                {
                    var d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    var c = new Conn();
                    c.Name = Json.S(d, "name", ""); c.Host = Json.S(d, "host", ""); c.Port = Json.I(d, "port", 22);
                    c.User = Json.S(d, "user", "root"); c.Auth = Json.S(d, "auth", "password") == "key" ? "key" : "password";
                    c.PasswordEnc = Json.S(d, "passwordEnc", ""); c.KeyFile = Json.S(d, "keyFile", "");
                    c.Folder = Json.S(d, "folder", ""); c.Drive = Json.S(d, "drive", "").ToUpperInvariant();
                    c.ExtraOptions = Json.S(d, "extraOptions", ""); c.Enabled = Json.B(d, "enabled", true);
                    string plain = Json.S(d, "password", "");      // 평문으로 적힌 비밀번호는 읽는 즉시 암호화해 다시 저장
                    if (plain.Length > 0) { c.PasswordEnc = Protect(plain); migrated = true; }
                    list.Add(c);
                }
            }
        }
        catch (Exception ex) { Log("Failed to read connections.json: " + ex.Message); cfgStamp = stamp; return; }
        if (migrated) SaveConns(list);
        cfgStamp = File.GetLastWriteTimeUtc(CfgPath);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        foreach (Conn c in list)
        {
            if (c.Drive.Length != 2 || c.Drive[1] != ':' || c.Drive[0] < 'A' || c.Drive[0] > 'Z' || !seen.Add(c.Drive))
            { Log("Ignored invalid or duplicate drive letter: " + c.Name + " '" + c.Drive + "'"); continue; }
            names.Add(c.Drive + " " + c.User + "@" + c.Host);
            Mount m;
            if (Mounts.TryGetValue(c.Drive, out m))
            {
                if (m.Cfg.Sig() != c.Sig())
                {
                    StopMount(m, "settings changed");
                    m.Cfg = c; m.Paused = false; m.RetryAt = DateTime.MinValue;
                    SetState(m, "offline", "settings changed");
                }
            }
            else { m = new Mount(); m.Cfg = c; Mounts[c.Drive] = m; }
        }
        foreach (string k in new List<string>(Mounts.Keys))
            if (!seen.Contains(k)) { StopMount(Mounts[k], "removed from settings"); Mounts.Remove(k); }
        Log("Settings loaded: " + (names.Count > 0 ? string.Join(", ", names.ToArray()) : "(no connections)"));
    }

    public static void SetState(Mount m, string state, string detail)
    {
        if (m.State != state)
        {
            Log("[" + m.Cfg.Drive + " " + m.Cfg.Name + "] " + Label(m.State) + " → " + Label(state) + " " + detail);
            m.State = state; m.Since = DateTime.Now;
        }
        m.Detail = detail;
    }

    static void KillTree(int pid)
    {
        try
        {
            var psi = new ProcessStartInfo("taskkill.exe", "/PID " + pid + " /T /F");
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            using (Process k = Process.Start(psi)) k.WaitForExit(3000);
        }
        catch { }
    }

    public static void StopMount(Mount m, string why)
    {
        if (m.Proc != null)
        {
            try
            {
                if (!m.Proc.HasExited)
                {
                    Log("[" + m.Cfg.Drive + " " + m.Cfg.Name + "] Unmount: " + why + " (pid " + m.Proc.Id + ")");
                    KillTree(m.Proc.Id);
                    m.Proc.WaitForExit(3000);
                }
            }
            catch { }
            m.Proc.Dispose();
        }
        m.Proc = null; m.Err = null;
    }

    public static void StopAll(string why) { foreach (var m in Mounts.Values) StopMount(m, why); }

    static string Arg(string a) { return a.IndexOf(' ') >= 0 || a.IndexOf('\t') >= 0 ? "\"" + a + "\"" : a; }

    static void StartMount(Mount m)
    {
        if (SessionEnding) return;
        Conn d = m.Cfg;
        string bin = SshfsBin;
        if (!File.Exists(bin))
        {
            SetState(m, "error", "sshfs.exe not found - run SshDriveSetup.exe or install WinFsp and SSHFS-Win first");
            m.RetryAt = DateTime.Now.AddSeconds(60); return;
        }
        var slug = new StringBuilder();
        foreach (char c in d.Name) slug.Append(char.IsLetterOrDigit(c) && c < 128 || c == '.' || c == '_' || c == '-' ? c : '-');
        string vol = slug.ToString().Trim('-'); if (vol.Length == 0) vol = "drive";
        // -f: 포그라운드(프로세스 = 마운트 수명). reconnect 는 쓰지 않는다: 끊기면 sshfs 가 종료해 드라이브가
        // 깨끗이 사라지고, 감시 루프가 서버가 돌아왔을 때 다시 붙인다(죽은 드라이브에서 탐색기가 멈추는 것 방지).
        var a = new List<string>();
        a.Add(d.User + "@" + d.Host + ":" + d.Folder); a.Add(d.Drive); a.Add("-f"); a.Add("-p" + d.Port);
        a.Add("-ovolname=" + d.Name);
        a.AddRange(new string[] { "-oStrictHostKeyChecking=no", "-oUserKnownHostsFile=/dev/null", "-oConnectTimeout=5",
            "-oServerAliveInterval=5", "-oServerAliveCountMax=2", "-oidmap=user", "-ouid=-1", "-ogid=-1", "-oumask=000",
            "-ocreate_umask=000", "-omax_readahead=1GB", "-oallow_other", "-olarge_read", "-okernel_cache", "-ofollow_symlinks" });
        a.Add("-oVolumePrefix=/sshfs/" + vol);            // 네트워크 드라이브로 마운트(로컬 디스크형은 쓰기 거부됨)
        if (d.Auth == "key")
        {
            a.Add("-oPreferredAuthentications=publickey"); a.Add("-oBatchMode=yes");
            a.Add("-oIdentityFile=" + d.KeyFile.Replace('\\', '/'));
        }
        else { a.Add("-oPreferredAuthentications=password"); a.Add("-opassword_stdin"); }
        var line = new StringBuilder();
        foreach (string x in a) line.Append(line.Length > 0 ? " " : "").Append(Arg(x));
        if (d.ExtraOptions.Length > 0) line.Append(' ').Append(d.ExtraOptions);

        var psi = new ProcessStartInfo(bin, line.ToString());
        psi.UseShellExecute = false; psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true; psi.RedirectStandardError = true; psi.RedirectStandardOutput = true;
        psi.EnvironmentVariables["PATH"] = Path.GetDirectoryName(bin);
        try
        {
            Process p = Process.Start(psi);
            if (d.Auth != "key") p.StandardInput.WriteLine(Unprotect(d.PasswordEnc));
            p.StandardInput.Close();
            m.Err = p.StandardError.ReadToEndAsync();
            p.StandardOutput.ReadToEndAsync();
            m.Proc = p;
            SetState(m, "connecting", "pid " + p.Id);
        }
        catch (Exception ex)
        {
            SetState(m, "error", "Failed to start sshfs: " + ex.Message);
            m.RetryAt = DateTime.Now.AddSeconds(30);
        }
    }

    static string ExitReason(Mount m)
    {
        string txt = "";
        try { if (m.Err != null && m.Err.Wait(500)) txt = m.Err.Result; } catch { }
        var keep = new List<string>();
        foreach (string raw in txt.Split('\n'))
        {
            string l = raw.Trim();
            if (l.Length == 0 || l.Contains("Permanently added") || l.Contains("service sshfs has been")) continue;
            keep.Add(l);
        }
        txt = keep.Count == 0 ? "" : keep.Count == 1 ? keep[0] : keep[keep.Count - 2] + " / " + keep[keep.Count - 1];
        if (txt.Contains("Permission denied")) return "Authentication failed (check user, password or key)";
        if (txt.Contains("UNPROTECTED PRIVATE KEY") || txt.Contains("bad permissions")) return "Key file permissions are too open";
        if (txt.Contains("No such file or directory")) return "Path not found: " + txt;
        if (txt.Contains("mount point in use")) return "Drive letter in use";
        if (txt.Length > 0) return txt;
        try { return "exit " + m.Proc.ExitCode; } catch { return "exited"; }
    }

    static async Task<bool> Probe(string host, int port)
    {
        using (var c = new TcpClient())
        {
            try
            {
                Task t = c.ConnectAsync(host, port);
                if (await Task.WhenAny(t, Task.Delay(800)) != t)
                {
                    var ignore = t.ContinueWith(delegate(Task x) { var e = x.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    return false;
                }
                await t;
                return c.Connected;
            }
            catch { return false; }
        }
    }

    static bool DriveExists(string drive) { return Directory.Exists(drive + "\\"); }

    // 한 번의 감시 주기. UI 스레드에서 호출되며 네트워크 확인만 비동기로 기다린다.
    public static async Task Tick()
    {
        if (SessionEnding) return;
        Reload(false);
        var ms = new List<Mount>(Mounts.Values);
        var probes = new Task<bool>[ms.Count];
        for (int i = 0; i < ms.Count; i++) probes[i] = Probe(ms[i].Cfg.Host, ms[i].Cfg.Port);
        await Task.WhenAll(probes);
        DateTime now = DateTime.Now;
        for (int i = 0; i < ms.Count; i++)
        {
            Mount m = ms[i];
            Mount cur;
            if (!Mounts.TryGetValue(m.Cfg.Drive, out cur) || cur != m) continue;      // 기다리는 사이 삭제됨
            bool up = probes[i].Result;
            Conn d = m.Cfg;
            if (!d.Enabled || m.Paused)
            {
                if (m.Proc != null) StopMount(m, "disabled");
                SetState(m, "paused", ""); continue;
            }
            bool alive = false;
            try { alive = m.Proc != null && !m.Proc.HasExited; } catch { }
            if (alive)
            {
                m.Fail = up ? 0 : m.Fail + 1;
                if (m.Fail >= 3) { StopMount(m, "server not responding"); SetState(m, "offline", "server not responding"); continue; }   // 약 15초
                if (m.State == "connecting")
                {
                    if (DriveExists(d.Drive)) SetState(m, "connected", "pid " + m.Proc.Id);
                    else if ((now - m.Since).TotalSeconds > 30)
                    {
                        StopMount(m, "not mounted within 30 s"); SetState(m, "error", "Mount timed out"); m.RetryAt = now.AddSeconds(20);
                    }
                }
                continue;
            }
            if (m.Proc != null)                                  // 방금 종료됨
            {
                string why = ExitReason(m);
                Log("[" + d.Drive + " " + d.Name + "] sshfs exited: " + why);
                bool was = m.State == "connected";
                m.Proc.Dispose(); m.Proc = null; m.Err = null;
                if (was) SetState(m, "offline", "connection lost");
                else { SetState(m, "error", why); m.RetryAt = now.AddSeconds(20); }
            }
            if (!up) { if (m.State != "error") SetState(m, "offline", "No response (server off or network down)"); continue; }
            if (now < m.RetryAt) continue;
            if (DriveExists(d.Drive)) { SetState(m, "error", d.Drive + " is used by another device"); m.RetryAt = now.AddSeconds(30); continue; }
            m.Fail = 0;
            StartMount(m);
        }
    }

    public static string UiSig()
    {
        var sb = new StringBuilder();
        foreach (var m in Mounts.Values) sb.Append(m.Cfg.Sig()).Append('|').Append(m.State).Append('|').Append(m.Detail).Append('|').Append(m.Paused).Append(';');
        return sb.ToString();
    }

    // state.json: 외부 도구(sshfs_device.py list)가 읽는 현재 상태. 상태가 바뀔 때만 쓴다.
    public static void SaveState()
    {
        string sig = UiSig();
        if (sig == stateSig) return;
        stateSig = sig;
        try
        {
            var sb = new StringBuilder();
            sb.Append("{\"updated\":").Append(Json.Q(DateTime.Now.ToString("s"))).Append(",\"pid\":").Append(Process.GetCurrentProcess().Id).Append(",\"connections\":[");
            bool first = true;
            foreach (var m in Mounts.Values)
            {
                sb.Append(first ? "" : ",").Append("{\"drive\":").Append(Json.Q(m.Cfg.Drive)).Append(",\"name\":").Append(Json.Q(m.Cfg.Name))
                  .Append(",\"host\":").Append(Json.Q(m.Cfg.Host)).Append(",\"state\":").Append(Json.Q(m.State))
                  .Append(",\"detail\":").Append(Json.Q(m.Detail)).Append(",\"pid\":").Append(m.Proc != null ? m.Proc.Id.ToString() : "null").Append('}');
                first = false;
            }
            File.WriteAllText(StatePath, sb.Append("]}").ToString(), new UTF8Encoding(false));
        }
        catch { }
    }

    // 비정상 종료한 이전 실행이 남긴 sshfs 를 정리한다(같은 드라이브 문자를 잡고 있으면 다시 붙일 수 없음).
    public static void KillStale()
    {
        try
        {
            var root = (Dictionary<string, object>)Json.Parse(File.ReadAllText(StatePath, Encoding.UTF8));
            foreach (object o in (List<object>)root["connections"])
            {
                int pid = Json.I((Dictionary<string, object>)o, "pid", 0);
                if (pid <= 0) continue;
                try
                {
                    using (Process p = Process.GetProcessById(pid))
                        if (p.ProcessName.Equals("sshfs", StringComparison.OrdinalIgnoreCase)) { Log("Cleaned up leftover sshfs pid " + pid); KillTree(pid); }
                }
                catch { }
            }
        }
        catch { }
    }

    public static List<string> FreeDrives(string keep)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string d in Environment.GetLogicalDrives()) used.Add(d.Substring(0, 2));
        foreach (string k in Mounts.Keys) used.Add(k);
        var l = new List<string>();
        for (char c = 'D'; c <= 'Z'; c++) { string d = c + ":"; if (d == keep || !used.Contains(d)) l.Add(d); }
        return l;
    }

    // ---- Windows 시작 시 자동 실행: HKCU Run 값의 유무가 곧 설정값 ----
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool AutoStart
    {
        get { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("SshDrive") != null; }
        set
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (value) k.SetValue("SshDrive", "\"" + Application.ExecutablePath + "\"");
                else k.DeleteValue("SshDrive", false);
            }
            Log(value ? "Start with Windows: on" : "Start with Windows: off");
        }
    }
}

static class Ui
{
    public static float Scale = 1f;
    public static Font Font = new Font("Segoe UI", 9f);
    public static Icon AppIcon, TrayOk, TrayPart, TrayNone;

    public static int Px(int n) { return (int)(n * Scale); }

    static Stream Res(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }

    public static void Init()
    {
        using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Scale = g.DpiX / 96f;
        AppIcon = new Icon(Res("ssh-drive.ico"));
        TrayOk = Tray("tray-ok.png"); TrayPart = Tray("tray-part.png"); TrayNone = Tray("tray-none.png");
    }
    static Icon Tray(string name) { using (var b = new Bitmap(Res(name))) return Icon.FromHandle(b.GetHicon()); }

    public static Button Btn(string text)
    {
        var b = new Button(); b.Text = text; b.AutoSize = true; b.Margin = new Padding(Px(3));
        return b;
    }
}

// ---- 연결 추가/편집 창 ---------------------------------------------------------------------------
sealed class EditDialog : Form
{
    protected override bool ShowWithoutActivation { get { return Shots.On; } }
    protected override CreateParams CreateParams { get { CreateParams p = base.CreateParams; if (Shots.On) p.ExStyle |= Shots.ExStyle; return p; } }
    public Conn Result;
    readonly Conn src;
    readonly TextBox tbName, tbHost, tbPort, tbUser, tbPass, tbKey, tbFolder, tbExtra;
    readonly ComboBox cbAuth, cbDrive;
    readonly Button btKey;
    readonly CheckBox ckOn;
    readonly TableLayoutPanel t;
    int row;

    // src: 채워 둘 값(없으면 새 연결). keepDrive: 편집 중인 연결의 드라이브(목록에 남겨 둘 문자, 새 연결이면 "")
    public EditDialog(string title, Conn src, string keepDrive, bool passwordOptional)
    {
        this.src = src ?? new Conn();
        Text = title; Font = Ui.Font; Icon = Ui.AppIcon;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(Ui.Px(12));
        t = new TableLayoutPanel(); t.ColumnCount = 3; t.AutoSize = true; t.AutoSizeMode = AutoSizeMode.GrowAndShrink; t.Dock = DockStyle.Fill;
        Controls.Add(t);

        tbName = Text_(this.src.Name, 260); tbHost = Text_(this.src.Host, 260); tbPort = Text_(this.src.Port.ToString(), 70);
        tbUser = Text_(this.src.User, 260);
        cbAuth = new ComboBox(); cbAuth.DropDownStyle = ComboBoxStyle.DropDownList; cbAuth.Width = Ui.Px(160);
        cbAuth.Items.AddRange(new object[] { "Password", "Key file" }); cbAuth.SelectedIndex = this.src.Auth == "key" ? 1 : 0;
        tbPass = Text_("", 260); tbPass.UseSystemPasswordChar = true;
        tbKey = Text_(this.src.KeyFile, 260);
        btKey = Ui.Btn("Browse...");
        tbFolder = Text_(this.src.Folder, 260);
        cbDrive = new ComboBox(); cbDrive.DropDownStyle = ComboBoxStyle.DropDownList; cbDrive.Width = Ui.Px(70);
        foreach (string d in Core.FreeDrives(keepDrive)) cbDrive.Items.Add(d);
        if (keepDrive.Length > 0 && cbDrive.Items.Contains(keepDrive)) cbDrive.SelectedItem = keepDrive;
        else if (cbDrive.Items.Count > 0) cbDrive.SelectedIndex = 0;
        tbExtra = Text_(this.src.ExtraOptions, 260);
        ckOn = new CheckBox(); ckOn.Text = "Keep connected automatically"; ckOn.AutoSize = true; ckOn.Checked = this.src.Enabled;

        Row("Name", tbName, null);
        Row("Host (IP or domain)", tbHost, null);
        Row("Port", tbPort, null);
        Row("User", tbUser, null);
        Row("Authentication", cbAuth, null);
        Row(passwordOptional ? "Password (blank = keep)" : "Password", tbPass, null);
        Row("Key file", tbKey, btKey);
        Row("Remote folder (blank = home)", tbFolder, null);
        Row("Drive", cbDrive, null);
        Row("Extra sshfs options", tbExtra, null);
        Row("", ckOn, null);

        var bp = new FlowLayoutPanel(); bp.FlowDirection = FlowDirection.RightToLeft; bp.AutoSize = true; bp.Dock = DockStyle.Fill;
        bp.Margin = new Padding(0, Ui.Px(10), 0, 0);
        Button cancel = Ui.Btn("Cancel"); cancel.DialogResult = DialogResult.Cancel;
        Button ok = Ui.Btn("Save");
        bp.Controls.Add(cancel); bp.Controls.Add(ok);
        t.Controls.Add(bp, 0, row); t.SetColumnSpan(bp, 3);
        AcceptButton = ok; CancelButton = cancel;

        cbAuth.SelectedIndexChanged += delegate { SyncAuth(); };
        SyncAuth();
        btKey.Click += delegate
        {
            using (var f = new OpenFileDialog())
            {
                f.Title = "Select private key file";
                f.InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
                if (f.ShowDialog(this) == DialogResult.OK) tbKey.Text = f.FileName;
            }
        };
        ok.Click += delegate { Accept(); };
    }

    TextBox Text_(string v, int w) { var b = new TextBox(); b.Width = Ui.Px(w); b.Text = v; return b; }

    void Row(string label, Control c, Control extra)
    {
        var l = new Label(); l.Text = label; l.AutoSize = true; l.Anchor = AnchorStyles.Left;
        l.Margin = new Padding(0, Ui.Px(6), Ui.Px(10), Ui.Px(6));
        t.Controls.Add(l, 0, row);
        c.Anchor = AnchorStyles.Left; t.Controls.Add(c, 1, row);
        if (extra != null) { extra.Anchor = AnchorStyles.Left; t.Controls.Add(extra, 2, row); }
        row++;
    }

    void SyncAuth() { bool k = cbAuth.SelectedIndex == 1; tbPass.Enabled = !k; tbKey.Enabled = k; btKey.Enabled = k; }

    void Accept()
    {
        bool key = cbAuth.SelectedIndex == 1;
        int port;
        string err = null, enc = src.PasswordEnc;
        if (tbName.Text.Trim().Length == 0) err = "Enter a name.";
        else if (tbHost.Text.Trim().Length == 0) err = "Enter a host.";
        else if (!int.TryParse(tbPort.Text, out port) || port < 1 || port > 65535) err = "Port must be a number from 1 to 65535.";
        else if (tbUser.Text.Trim().Length == 0) err = "Enter a user.";
        else if (key && !File.Exists(tbKey.Text.Trim())) err = "Key file not found.";
        else if (!key && tbPass.Text.Length == 0 && enc.Length == 0) err = "Enter a password.";
        else if (cbDrive.SelectedItem == null) err = "No free drive letter.";
        if (err != null) { MessageBox.Show(this, err, "SSH Drive", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        if (tbPass.Text.Length > 0) enc = Core.Protect(tbPass.Text);
        var c = new Conn();
        c.Name = tbName.Text.Trim(); c.Host = tbHost.Text.Trim(); c.Port = int.Parse(tbPort.Text); c.User = tbUser.Text.Trim();
        c.Auth = key ? "key" : "password"; c.PasswordEnc = key ? "" : enc; c.KeyFile = tbKey.Text.Trim();
        c.Folder = tbFolder.Text.Trim(); c.Drive = (string)cbDrive.SelectedItem; c.ExtraOptions = tbExtra.Text.Trim(); c.Enabled = ckOn.Checked;
        Result = c;
        DialogResult = DialogResult.OK;
    }
}

// ---- 로그 뷰어: 파일의 늘어난 부분만 읽어 가상 목록에 표시 ------------------------------------------
sealed class LogForm : Form
{
    protected override bool ShowWithoutActivation { get { return Shots.On; } }
    protected override CreateParams CreateParams { get { CreateParams p = base.CreateParams; if (Shots.On) p.ExStyle |= Shots.ExStyle; return p; } }
    sealed class Line { public string Time, Target, Text; public int Kind; }      // Kind: 0 보통, 1 문제, 2 연결됨, 3 구분선

    readonly List<Line> all = new List<Line>(), view = new List<Line>();
    long pos;
    readonly TextBox find;
    readonly CheckBox bad, follow;
    readonly Label count;
    readonly ListView lv;
    static readonly Color[] colors = { SystemColors.WindowText, Color.FromArgb(190, 55, 45), Color.FromArgb(30, 120, 70), Color.Gray };

    public LogForm()
    {
        Text = "SSH Drive Log"; Font = Ui.Font; Icon = Ui.AppIcon; StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(Ui.Px(900), Ui.Px(480)); KeyPreview = true;
        var top = new FlowLayoutPanel(); top.Dock = DockStyle.Top; top.AutoSize = true; top.WrapContents = false; top.Padding = new Padding(Ui.Px(6));
        var lb = new Label(); lb.Text = "Search"; lb.AutoSize = true; lb.Margin = new Padding(Ui.Px(3), Ui.Px(7), Ui.Px(3), 0);
        find = new TextBox(); find.Width = Ui.Px(240);
        bad = new CheckBox(); bad.Text = "Problems only"; bad.AutoSize = true; bad.Margin = new Padding(Ui.Px(14), Ui.Px(5), Ui.Px(3), 0);
        follow = new CheckBox(); follow.Text = "Follow new lines"; follow.AutoSize = true; follow.Checked = true; follow.Margin = new Padding(Ui.Px(10), Ui.Px(5), Ui.Px(3), 0);
        Button copy = Ui.Btn("Copy selected"); copy.Margin = new Padding(Ui.Px(14), Ui.Px(1), Ui.Px(3), 0);
        count = new Label(); count.AutoSize = true; count.ForeColor = Color.Gray; count.Margin = new Padding(Ui.Px(14), Ui.Px(7), Ui.Px(3), 0);
        top.Controls.AddRange(new Control[] { lb, find, bad, follow, copy, count });

        lv = new ListView(); lv.View = View.Details; lv.FullRowSelect = true; lv.HideSelection = false; lv.Dock = DockStyle.Fill; lv.VirtualMode = true;
        lv.Font = new Font("Consolas", 9.5f);
        lv.Columns.Add("Time", Ui.Px(160)); lv.Columns.Add("Target", Ui.Px(150)); lv.Columns.Add("Message", Ui.Px(560));
        typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(lv, true, null);
        lv.RetrieveVirtualItem += delegate(object s, RetrieveVirtualItemEventArgs e)
        {
            Line r = e.ItemIndex < view.Count ? view[e.ItemIndex] : null;
            var it = new ListViewItem(r != null ? r.Time : "");
            it.SubItems.Add(r != null ? r.Target : ""); it.SubItems.Add(r != null ? r.Text : "");
            if (r != null) it.ForeColor = colors[r.Kind];
            e.Item = it;
        };
        Controls.Add(lv); Controls.Add(top);

        find.TextChanged += delegate { Refresh_(true); };
        bad.CheckedChanged += delegate { Refresh_(true); };
        follow.CheckedChanged += delegate { Refresh_(true); };
        copy.Click += delegate { CopySelection(); };
        Resize += delegate { lv.Columns[2].Width = Math.Max(Ui.Px(200), lv.ClientSize.Width - lv.Columns[0].Width - lv.Columns[1].Width - Ui.Px(4)); };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.C && !find.Focused) { CopySelection(); e.Handled = true; }
        else if (e.Control && e.KeyCode == Keys.F) { find.Focus(); find.SelectAll(); e.Handled = true; }
        else if (e.KeyCode == Keys.Escape) Hide();
        base.OnKeyDown(e);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        base.OnFormClosing(e);
    }

    void CopySelection()
    {
        var sb = new StringBuilder();
        foreach (int i in lv.SelectedIndices) { Line r = view[i]; sb.Append(r.Time).Append('\t').Append(r.Target).Append('\t').Append(r.Text).Append("\r\n"); }
        if (sb.Length > 0) Clipboard.SetText(sb.ToString());
    }

    bool ReadTail()
    {
        var fi = new FileInfo(Core.LogPath);
        if (!fi.Exists) return false;
        if (fi.Length < pos) { all.Clear(); pos = 0; }             // 파일이 교체됨
        if (fi.Length == pos) return false;                        // 늘지 않았으면 파일을 열지 않는다
        string text;
        using (var fs = new FileStream(Core.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            fs.Seek(pos, SeekOrigin.Begin);
            using (var sr = new StreamReader(fs, Encoding.UTF8)) text = sr.ReadToEnd();
            pos = fi.Length;
        }
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim('\r', '\uFEFF', ' ');
            if (line.Length == 0) continue;
            var r = new Line(); r.Time = ""; r.Target = ""; r.Text = line;
            if (line.Length > 20 && line[4] == '-' && line[13] == ':' && line[19] == ' ') { r.Time = line.Substring(0, 19); r.Text = line.Substring(20); }
            if (r.Text.StartsWith("["))
            {
                int e = r.Text.IndexOf("] ", StringComparison.Ordinal);
                if (e > 0) { r.Target = r.Text.Substring(1, e - 1); r.Text = r.Text.Substring(e + 2); }
            }
            string m = r.Text;
            r.Kind = m.StartsWith("====") ? 3 : m.Contains("→ Connected") ? 2
                : (m.Contains("Error") || m.Contains("Failed") || m.Contains("failed") || m.Contains("timed out") || m.Contains("sshfs exited") || m.Contains("not responding") || m.Contains("connection lost") || m.Contains("in use") || m.Contains("used by")) ? 1 : 0;
            all.Add(r);
        }
        return true;
    }

    public void Refresh_(bool force)
    {
        if (!ReadTail() && !force) return;
        string q = find.Text.Trim();
        view.Clear();
        foreach (Line r in all)
        {
            if (bad.Checked && r.Kind != 1) continue;
            if (q.Length > 0 && (r.Time + " " + r.Target + " " + r.Text).IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
            view.Add(r);
        }
        lv.VirtualListSize = view.Count;
        lv.Invalidate();
        count.Text = view.Count + " / " + all.Count + " lines";
        if (follow.Checked && view.Count > 0) lv.EnsureVisible(view.Count - 1);
    }
}

// ---- 메인 창(연결 관리) + 트레이 -----------------------------------------------------------------
sealed class MainForm : Form
{
    protected override bool ShowWithoutActivation { get { return Shots.On; } }
    protected override CreateParams CreateParams { get { CreateParams p = base.CreateParams; if (Shots.On) p.ExStyle |= Shots.ExStyle; return p; } }

    public static readonly int WmShow = RegisterWindowMessage("SshDrive.Show");
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string s);

    readonly ListView lv;
    readonly Button btEdit, btClone, btDel, btRe, btPause, btOpen, btTerm;
    readonly CheckBox ckAuto;
    readonly NotifyIcon tray;
    readonly System.Windows.Forms.Timer timer;
    LogForm log;
    string uiSig;
    bool busy, exiting;
    int ticks;

    public MainForm()
    {
        Text = "SSH Drive"; Font = Ui.Font; Icon = Ui.AppIcon; StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(Ui.Px(860), Ui.Px(340)); MinimumSize = new Size(Ui.Px(700), Ui.Px(240));

        lv = new ListView(); lv.View = View.Details; lv.FullRowSelect = true; lv.MultiSelect = false; lv.HideSelection = false; lv.Dock = DockStyle.Fill;
        lv.Columns.Add("Drive", Ui.Px(70)); lv.Columns.Add("Name", Ui.Px(160)); lv.Columns.Add("Target", Ui.Px(250)); lv.Columns.Add("Status", Ui.Px(360));

        var bar = new FlowLayoutPanel(); bar.Dock = DockStyle.Bottom; bar.AutoSize = true; bar.Padding = new Padding(Ui.Px(6));
        Button btAdd = Ui.Btn("Add"); btEdit = Ui.Btn("Edit"); btClone = Ui.Btn("Duplicate"); btDel = Ui.Btn("Delete");
        btRe = Ui.Btn("Reconnect"); btPause = Ui.Btn("Disconnect"); btOpen = Ui.Btn("Explorer"); btTerm = Ui.Btn("SSH Terminal");
        Button btLog = Ui.Btn("Log");
        btRe.Margin = new Padding(Ui.Px(14), Ui.Px(3), Ui.Px(3), Ui.Px(3)); btOpen.Margin = btRe.Margin; btLog.Margin = btRe.Margin;
        bar.Controls.AddRange(new Control[] { btAdd, btEdit, btClone, btDel, btRe, btPause, btOpen, btTerm, btLog });

        var opt = new FlowLayoutPanel(); opt.Dock = DockStyle.Bottom; opt.AutoSize = true; opt.Padding = new Padding(Ui.Px(10), 0, Ui.Px(6), Ui.Px(8));
        ckAuto = new CheckBox(); ckAuto.Text = "Start with Windows"; ckAuto.AutoSize = true;
        opt.Controls.Add(ckAuto);
        Controls.Add(lv); Controls.Add(bar); Controls.Add(opt);

        btAdd.Click += delegate { Edit(null, false); };
        btEdit.Click += delegate { Mount m = Selected(); if (m != null) Edit(m.Cfg, false); };
        btClone.Click += delegate { Mount m = Selected(); if (m != null) Edit(m.Cfg, true); };
        lv.DoubleClick += delegate { Mount m = Selected(); if (m != null) Edit(m.Cfg, false); };
        lv.SelectedIndexChanged += delegate { UpdateButtons(); };
        btDel.Click += delegate { Delete(); };
        btRe.Click += delegate
        {
            Mount m = Selected(); if (m == null) return;
            Core.StopMount(m, "manual reconnect"); m.Paused = false; m.RetryAt = DateTime.MinValue; Core.SetState(m, "offline", "manual reconnect");
            RunTick();
        };
        btPause.Click += delegate { TogglePause(); };
        btOpen.Click += delegate { Mount m = Selected(); if (m != null) Process.Start("explorer.exe", m.Cfg.Drive + "\\"); };
        btTerm.Click += delegate { Mount m = Selected(); if (m != null) OpenTerminal(m.Cfg); };
        btLog.Click += delegate { ShowLog(); };
        ckAuto.Click += delegate
        {
            try { Core.AutoStart = ckAuto.Checked; } catch (Exception ex) { Core.Log("Failed to set start with Windows: " + ex.Message); }
            ckAuto.Checked = Core.AutoStart;
        };

        tray = new NotifyIcon(); tray.Icon = Ui.TrayNone; tray.Text = "SSH Drive"; tray.Visible = !Shots.On;
        var menu = new ContextMenuStrip();
        tray.ContextMenuStrip = menu;
        tray.MouseDoubleClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowMain(); };
        menu.Opening += delegate
        {
            menu.Items.Clear();
            foreach (Mount m in Core.Mounts.Values)
            {
                string drive = m.Cfg.Drive;
                var it = new ToolStripMenuItem(drive + "  " + m.Cfg.Name + "  -  " + Core.Label(m.State));
                it.Enabled = m.State == "connected";
                it.Click += delegate { Process.Start("explorer.exe", drive + "\\"); };
                menu.Items.Add(it);
            }
            if (Core.Mounts.Count > 0) menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Open manager", null, delegate { ShowMain(); });
            menu.Items.Add("View log", null, delegate { ShowLog(); });
            menu.Items.Add("About", null, delegate { Program.About(); });
            menu.Items.Add("Exit (unmount all drives)", null, delegate { Quit(); });
        };

        timer = new System.Windows.Forms.Timer(); timer.Interval = 1000;
        timer.Tick += delegate
        {
            if (log != null && log.Visible) log.Refresh_(false);
            if (++ticks % Core.Interval == 0) RunTick();
        };
    }

    public void Start()
    {
        IntPtr h = Handle;                      // 숨긴 채로 창 핸들을 만들어 둔다(두 번째 실행의 "창 열기" 신호 수신용)
        RunTick();
        timer.Start();
        if (Core.Mounts.Count == 0) ShowMain(); // 등록된 연결이 없으면 바로 창을 띄운다
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x11 || (m.Msg == 0x16 && m.WParam != IntPtr.Zero))   // WM_QUERYENDSESSION, WM_ENDSESSION: 끄는 중에는 다시 연결하지 않는다
        {
            if (!Core.Ending) { Core.Ending = true; timer.Stop(); Core.Log("Windows is shutting down: reconnect paused"); }
        }
        else if (m.Msg == 0x16 && Core.Ending) { Core.Ending = false; timer.Start(); Core.Log("Windows shutdown canceled: reconnect resumed"); }
        if (m.Msg == WmShow) { if (m.WParam == (IntPtr)1) ShowLog(); else ShowMain(); return; }
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !exiting) { e.Cancel = true; Hide(); }
        base.OnFormClosing(e);
    }

    void Quit()
    {
        exiting = true; timer.Stop();
        Core.StopAll("program exit");
        tray.Visible = false;
        Core.Log("==== SSH Drive exit ====");
        Application.Exit();
    }

    async void RunTick()
    {
        if (busy || exiting) return;
        busy = true;
        try { await Core.Tick(); } catch (Exception ex) { Core.Log("tick error: " + ex.Message); }
        busy = false;
        UpdateUi(false);
    }

    // 상태가 실제로 바뀐 때에만 state.json·트레이·목록을 갱신한다(대기 중 CPU 를 쓰지 않기 위함).
    void UpdateUi(bool force)
    {
        string sig = Core.UiSig();
        if (!force && sig == uiSig) return;
        uiSig = sig;
        Core.SaveState();
        int total = 0, on = 0;
        var tip = new StringBuilder("SSH Drive");
        foreach (Mount m in Core.Mounts.Values)
        {
            if (m.State != "paused") { total++; if (m.State == "connected") on++; }
            tip.Append("  ").Append(m.Cfg.Drive).Append(Core.Label(m.State));
        }
        tray.Icon = on == 0 ? Ui.TrayNone : on == total ? Ui.TrayOk : Ui.TrayPart;
        tray.Text = tip.Length > 63 ? tip.ToString(0, 63) : tip.ToString();
        if (Visible) UpdateList();
    }

    Mount Selected()
    {
        Mount m;
        return lv.SelectedItems.Count > 0 && Core.Mounts.TryGetValue((string)lv.SelectedItems[0].Tag, out m) ? m : null;
    }

    void UpdateButtons()
    {
        Mount m = Selected();
        btEdit.Enabled = btClone.Enabled = btDel.Enabled = btRe.Enabled = btPause.Enabled = btTerm.Enabled = m != null;
        btOpen.Enabled = m != null && m.State == "connected";
        btPause.Text = m != null && (m.Paused || !m.Cfg.Enabled) ? "Enable" : "Disconnect";
    }

    void UpdateList()
    {
        string sel = lv.SelectedItems.Count > 0 ? (string)lv.SelectedItems[0].Tag : "";
        lv.BeginUpdate(); lv.Items.Clear();
        foreach (Mount m in Core.Mounts.Values)
        {
            string status = Core.Label(m.State);
            if (m.State == "error" && m.Detail.Length > 0) status += " - " + m.Detail;
            var it = new ListViewItem(new string[] { m.Cfg.Drive, m.Cfg.Name, m.Cfg.Target(), status });
            it.Tag = m.Cfg.Drive;
            it.ForeColor = m.State == "connected" ? Color.FromArgb(30, 120, 70) : m.State == "error" ? Color.FromArgb(180, 60, 50)
                : m.State == "paused" ? Color.Gray : SystemColors.WindowText;
            lv.Items.Add(it);
            if (m.Cfg.Drive == sel) it.Selected = true;
        }
        lv.EndUpdate(); UpdateButtons();
    }

    // --shot 전용: 저장된 시연 상태로 목록을 채우고 첫 줄을 고른다.
    public void PrepShot()
    {
        ckAuto.Checked = true;
        UpdateList();
        if (lv.Items.Count > 0) lv.Items[0].Selected = true;
        UpdateButtons();
    }

    public void ShowMain()
    {
        ckAuto.Checked = Core.AutoStart;
        Show(); if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        ToFront(this); UpdateList();
    }

    public void ShowLog()
    {
        if (log == null) log = new LogForm();
        log.Show(); if (log.WindowState == FormWindowState.Minimized) log.WindowState = FormWindowState.Normal;
        ToFront(log); log.Refresh_(true);
    }

    // 설치 프로그램·두 번째 실행에서 창을 띄우면 Windows 포그라운드 제한으로 Activate() 가 무시되어 다른 창 뒤에 깔린다
    // (2026-11-16 클린 VM 실측). 잠깐 TopMost 로 올려 Z 순서를 맨 앞으로 가져온 뒤 해제한다.
    static void ToFront(Form f) { f.TopMost = true; f.TopMost = false; f.Activate(); }

    void Apply(List<Conn> list) { Core.SaveConns(list); Core.Reload(true); UpdateUi(true); RunTick(); }

    // clone=true: 선택한 연결을 복사해 새 연결로 등록(이름·드라이브만 새로 제안, 비밀번호는 그대로 가져옴)
    void Edit(Conn existing, bool clone)
    {
        Conn seed = existing != null ? existing.Clone() : null;
        string keep = existing != null && !clone ? existing.Drive : "";
        if (clone) seed.Name = existing.Name + " copy";
        string title = existing == null ? "Add connection" : clone ? "Duplicate connection" : "Edit connection";
        using (var dlg = new EditDialog(title, seed, keep, existing != null))
        {
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            var list = new List<Conn>();
            foreach (Conn c in Core.Conns()) if (keep.Length == 0 || c.Drive != keep) list.Add(c);
            list.Add(dlg.Result);
            Apply(list);
        }
    }

    void Delete()
    {
        Mount m = Selected(); if (m == null) return;
        if (MessageBox.Show(this, "'" + m.Cfg.Name + "' (" + m.Cfg.Drive + ") - delete this connection?", "SSH Drive", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        var list = new List<Conn>();
        foreach (Conn c in Core.Conns()) if (c.Drive != m.Cfg.Drive) list.Add(c);
        Apply(list);
    }

    void TogglePause()
    {
        Mount m = Selected(); if (m == null) return;
        if (!m.Cfg.Enabled)                     // 설정에서 꺼 둔 연결은 설정을 켠다
        {
            var list = Core.Conns();
            foreach (Conn c in list) if (c.Drive == m.Cfg.Drive) c.Enabled = true;
            Apply(list); return;
        }
        m.Paused = !m.Paused;
        RunTick();
    }

    // 선택한 연결로 SSH 터미널을 연다. 비밀번호 연결은 다시 묻지 않도록 SSH_ASKPASS 에 이 exe 를 지정한다:
    // ssh 가 비밀번호를 물을 때 이 exe 를 실행하고, exe 는 저장된(DPAPI) 비밀번호를 표준 출력으로 답한다(Program.AskPass).
    // 장비는 재설치로 호스트 키가 자주 바뀌므로 마운트와 같은 정책(호스트 키 확인 안 함)을 쓴다.
    static void OpenTerminal(Conn c)
    {
        string ssh = Path.Combine(Environment.SystemDirectory, @"OpenSSH\ssh.exe");
        if (!File.Exists(ssh)) ssh = Path.Combine(Path.GetDirectoryName(Core.SshfsBin), "ssh.exe");
        string cmd = "\"" + ssh + "\" -p " + c.Port + " -o StrictHostKeyChecking=no -o UserKnownHostsFile=NUL -o LogLevel=ERROR"
            + (c.Auth == "key" ? " -i \"" + c.KeyFile + "\"" : " -o PreferredAuthentications=password,keyboard-interactive")
            + " " + c.User + "@" + c.Host;
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", "/k \"title " + c.Name + " & " + cmd + "\"");
            psi.UseShellExecute = false;         // 환경 변수를 넘기려면 필요. 부모에 콘솔이 없으므로 새 콘솔 창이 열린다
            if (c.Auth != "key")
            {
                psi.EnvironmentVariables["SSH_ASKPASS"] = Application.ExecutablePath;
                psi.EnvironmentVariables["SSH_ASKPASS_REQUIRE"] = "force";
                psi.EnvironmentVariables["DISPLAY"] = "sshdrive";
                psi.EnvironmentVariables[Program.AskPassEnv] = c.Drive;
            }
            Process.Start(psi);
        }
        catch (Exception ex) { MessageBox.Show("Cannot open terminal: " + ex.Message, "SSH Drive"); }
    }
}

static class Program
{
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SetCurrentProcessExplicitAppUserModelID(string id);

    public const string AskPassEnv = "SSHDRIVE_ASKPASS_CONN";
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SshDrive";

    // ssh 가 SSH_ASKPASS 로 이 exe 를 부른 경우: 환경 변수에 적힌 드라이브의 비밀번호를 표준 출력으로 답하고 끝낸다.
    static int AskPass(string drive, string prompt)
    {
        if (prompt.IndexOf("assword", StringComparison.OrdinalIgnoreCase) < 0) return 1;      // 비밀번호 질문이 아니면 답하지 않는다
        try
        {
            Core.Init();
            var root = (Dictionary<string, object>)Json.Parse(File.ReadAllText(Core.CfgPath, Encoding.UTF8));
            foreach (object o in (List<object>)root["connections"])
            {
                var d = (Dictionary<string, object>)o;
                if (!Json.S(d, "drive", "").Equals(drive, StringComparison.OrdinalIgnoreCase)) continue;
                byte[] b = Encoding.UTF8.GetBytes(Core.Unprotect(Json.S(d, "passwordEnc", "")) + "\n");
                using (Stream o2 = Console.OpenStandardOutput()) o2.Write(b, 0, b.Length);
                return 0;
            }
        }
        catch { }
        return 1;
    }

    // 설정 > 앱 에서 제거할 때 실행된다(설치 프로그램이 등록). 실행 중인 SSH Drive 를 끝내고 흔적을 지운다.
    static void Uninstall()
    {
        if (MessageBox.Show("Uninstall SSH Drive?\nSaved connections will also be deleted.\n(WinFsp and SSHFS-Win stay installed. Remove them in Settings > Apps if you no longer need them.)",
            "Uninstall SSH Drive", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Core.Init();
        int me = Process.GetCurrentProcess().Id;
        foreach (Process p in Process.GetProcessesByName("SshDrive")) if (p.Id != me) { try { p.Kill(); p.WaitForExit(3000); } catch { } }
        Core.KillStale();
        try { Core.AutoStart = false; } catch { }
        try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "SSH Drive.lnk")); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        string dir = Path.GetDirectoryName(Application.ExecutablePath);
        var psi = new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"" + dir + "\"");   // exe 가 끝난 뒤 폴더 삭제
        psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.WorkingDirectory = Path.GetTempPath();
        Process.Start(psi);
    }

    public static void About()
    {
        MessageBox.Show("SSH Drive 1.0\n"
            + "Mount SSH servers as Windows drives and keep them connected.\n"
            + "https://github.com/Oakmura/ssh-drive\n\n"
            + "Licensed under the GNU GPL v3. Uses the following open source software:\n\n"
            + "WinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos\n"
            + "https://github.com/winfsp/winfsp\n\n"
            + "SSHFS-Win\n"
            + "https://github.com/winfsp/sshfs-win",
            "About SSH Drive", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    [STAThread]
    static int Main(string[] args)
    {
        int shot = Array.IndexOf(args, "--shot");
        if (shot >= 0 && shot + 1 < args.Length)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Core.Init(); Ui.Init();
            return Shots.Run(args[shot + 1]);
        }
        string ask = Environment.GetEnvironmentVariable(AskPassEnv);
        if (!string.IsNullOrEmpty(ask)) return AskPass(ask, args.Length > 0 ? args[0] : "");
        if (Array.IndexOf(args, "--uninstall") >= 0) { Application.EnableVisualStyles(); Uninstall(); return 0; }
        bool wantLog = Array.IndexOf(args, "--log") >= 0;
        bool created;
        using (var mutex = new Mutex(true, @"Local\SshDrive", out created))
        {
            if (!created)
            {   // 이미 실행 중: 기존 인스턴스에 창을 띄우라고 알리고 끝낸다
                AllowSetForegroundWindow(-1);   // 지금 포그라운드인 이 프로세스가 기존 인스턴스에 앞으로 나올 권한을 넘긴다
                PostMessage((IntPtr)0xffff, MainForm.WmShow, (IntPtr)(wantLog ? 1 : 0), IntPtr.Zero);
                return 0;
            }
            SetCurrentProcessExplicitAppUserModelID("SshDrive.Tray");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Core.Init(); Ui.Init();
            Core.Log("==== SSH Drive start (pid " + Process.GetCurrentProcess().Id + ") ====");
            Core.KillStale();
            Core.Reload(true);
            var main = new MainForm();
            main.Start();
            if (Array.IndexOf(args, "--show") >= 0) main.ShowMain();
            if (wantLog) main.ShowLog();
            Application.Run();
            GC.KeepAlive(mutex);
        }
        return 0;
    }
}

// ---- README 용 화면 캡처: SshDrive.exe --shot <폴더> -------------------------------------------------
// exe 옆의 connections.json(시연용)을 읽어 창을 화면 밖에 띄우고(포커스를 가져가지 않음) PrintWindow 로 PNG 를 만든다.
// 연결 감시는 돌리지 않으므로 sshfs 를 실행하거나 실제 드라이브를 건드리지 않는다.
static class Shots
{
    public static bool On;
    public const int ExStyle = 0x20 | 0x80000 | 0x08000000;    // WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE: 클릭이 통과하고 포커스를 받지 않음

    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }

    public static int Run(string outDir)
    {
        On = true;
        Directory.CreateDirectory(outDir);
        Core.Reload(true);
        string[] states = { "connected", "connected", "offline", "paused", "error" };
        string[] details = { "", "", "No response (server off or network down)", "", "Mount timed out" };
        int i = 0;
        foreach (Mount m in Core.Mounts.Values)
        {
            m.State = i < states.Length ? states[i] : "offline";
            m.Detail = i < details.Length ? details[i] : "";
            i++;
        }

        var main = new MainForm();
        Prep(main);
        main.PrepShot();
        Save(main, Path.Combine(outDir, "main.png"));

        foreach (Mount m in Core.Mounts.Values)
        {
            var dlg = new EditDialog("Edit connection", m.Cfg.Clone(), m.Cfg.Drive, true);
            Prep(dlg);
            Save(dlg, Path.Combine(outDir, "edit.png"));
            dlg.Dispose();
            break;
        }

        string t0 = DateTime.Now.AddMinutes(-42).ToString("yyyy-MM-dd HH:mm:");
        File.WriteAllText(Core.LogPath, string.Join("\r\n", new string[] {
            t0 + "01 ==== SSH Drive start (pid 4120) ====",
            t0 + "01 Settings loaded: N: admin@nas.local, P: pi@192.168.0.50, R: root@10.0.0.20, T: dev@10.0.0.31, W: deploy@example.com",
            t0 + "02 [N: home-nas] Offline → Connecting pid 5312",
            t0 + "02 [P: raspberry-pi] Offline → Connecting pid 5340",
            t0 + "03 [N: home-nas] Connecting → Connected pid 5312",
            t0 + "03 [P: raspberry-pi] Connecting → Connected pid 5340",
            t0 + "04 [W: web-server] Offline → Connecting pid 5388",
            t0 + "34 [W: web-server] Connecting → Error Mount timed out",
            t0 + "51 [R: dev-board] sshfs exited: connection lost",
            t0 + "51 [R: dev-board] Connected → Offline connection lost",
            "" }), new UTF8Encoding(false));
        var log = new LogForm();
        Prep(log);
        log.Size = new Size(Ui.Px(820), Ui.Px(360));
        log.Show();
        log.Refresh_(true);
        Save(log, Path.Combine(outDir, "log.png"));
        log.Dispose();
        main.Dispose();
        return 0;
    }

    static void Prep(Form f)
    {
        // 화면 밖 창은 자식 컨트롤이 그려지지 않아, 화면 안에 거의 투명(클릭 통과)하게 띄워 캡처한다.
        f.StartPosition = FormStartPosition.Manual;
        f.Location = Screen.PrimaryScreen.WorkingArea.Location;
        f.ShowInTaskbar = false;
        f.Opacity = 0.01;
    }

    static void Save(Form f, string path)
    {
        f.Show();
        for (int k = 0; k < 10; k++) { Application.DoEvents(); Thread.Sleep(50); }
        RECT w, v;
        GetWindowRect(f.Handle, out w);
        if (DwmGetWindowAttribute(f.Handle, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out v, Marshal.SizeOf(typeof(RECT))) != 0) v = w;
        using (var full = new Bitmap(w.R - w.L, w.B - w.T))
        {
            using (Graphics g = Graphics.FromImage(full))
            {
                IntPtr hdc = g.GetHdc();
                PrintWindow(f.Handle, hdc, 2 /* PW_RENDERFULLCONTENT */);
                g.ReleaseHdc(hdc);
            }
            var crop = new Rectangle(v.L - w.L, v.T - w.T, v.R - v.L, v.B - v.T);
            using (Bitmap part = full.Clone(crop, full.PixelFormat))
                part.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
        f.Hide();
    }
}
