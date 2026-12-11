using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Cache;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

[assembly: AssemblyTitle("ZaloPC Portable Launcher")]
[assembly: AssemblyCompany("bibica.net")]
[assembly: AssemblyProduct("ZaloPC Portable")]
[assembly: AssemblyCopyright("Copyright (c) bibica.net")]
[assembly: AssemblyVersion("2.0.3.0")]
[assembly: AssemblyFileVersion("2.0.3.0")]

internal static class JunctionHelper
{
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint GENERIC_READ = 0x80000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint FILE_SHARE_DELETE = 0x00000004;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const uint FSCTL_SET_REPARSE_POINT = 0x000900A4;
    private const uint FSCTL_GET_REPARSE_POINT = 0x000900A8;
    private const uint IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        byte[] lpInBuffer,
        int nInBufferSize,
        byte[] lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        IntPtr lpOverlapped);

    public static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }

    public static string GetTarget(string junctionPath)
    {
        if (!IsReparsePoint(junctionPath)) return null;
        using (SafeFileHandle handle = CreateFile(
            junctionPath,
            GENERIC_READ,
            FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS,
            IntPtr.Zero))
        {
            if (handle.IsInvalid) return null;
            byte[] outBuf = new byte[16384];
            int bytesReturned;
            if (!DeviceIoControl(handle, FSCTL_GET_REPARSE_POINT, null, 0, outBuf, outBuf.Length, out bytesReturned, IntPtr.Zero))
                return null;

            uint tag = BitConverter.ToUInt32(outBuf, 0);
            if (tag != IO_REPARSE_TAG_MOUNT_POINT) return null;

            ushort subOffset = BitConverter.ToUInt16(outBuf, 8);
            ushort subLen = BitConverter.ToUInt16(outBuf, 10);
            string target = Encoding.Unicode.GetString(outBuf, 16 + subOffset, subLen);
            if (target.StartsWith(@"\??\", StringComparison.Ordinal))
                target = target.Substring(4);
            return target.TrimEnd('\\');
        }
    }

    public static void Create(string junctionPath, string targetDir)
    {
        string fullTarget = Path.GetFullPath(targetDir).TrimEnd('\\');
        Directory.CreateDirectory(fullTarget);
        Directory.CreateDirectory(junctionPath);

        byte[] subBytes = Encoding.Unicode.GetBytes(@"\??\" + fullTarget);
        byte[] printBytes = Encoding.Unicode.GetBytes(fullTarget);
        ushort reparseDataLen = (ushort)(8 + subBytes.Length + 2 + printBytes.Length + 2);
        byte[] inBuf = new byte[8 + reparseDataLen];

        using (var ms = new MemoryStream(inBuf))
        using (var bw = new BinaryWriter(ms))
        {
            bw.Write(IO_REPARSE_TAG_MOUNT_POINT);
            bw.Write(reparseDataLen);
            bw.Write((ushort)0);
            bw.Write((ushort)0);
            bw.Write((ushort)subBytes.Length);
            bw.Write((ushort)(subBytes.Length + 2));
            bw.Write((ushort)printBytes.Length);
            bw.Write(subBytes);
            bw.Write((ushort)0);
            bw.Write(printBytes);
            bw.Write((ushort)0);
        }

        using (SafeFileHandle handle = CreateFile(
            junctionPath,
            GENERIC_WRITE,
            0,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS,
            IntPtr.Zero))
        {
            if (handle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot open directory for junction: " + junctionPath);

            int bytesReturned;
            if (!DeviceIoControl(handle, FSCTL_SET_REPARSE_POINT, inBuf, inBuf.Length, null, 0, out bytesReturned, IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                try { Directory.Delete(junctionPath, false); } catch { }
                throw new Win32Exception(err, "Failed to set junction: " + junctionPath);
            }
        }
    }

    public static void DeleteJunctionOnly(string junctionPath)
    {
        if (IsReparsePoint(junctionPath))
            Directory.Delete(junctionPath, false);
    }
}

internal static class ZaloLauncher
{
    private const string BaseUrl = "https://zalo.bibica.net";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool DeleteFile(string lpFileName);

    private sealed class TimeoutWebClient : WebClient
    {
        private readonly int _timeoutMs;
        public TimeoutWebClient(int timeoutMs = 15000) { _timeoutMs = timeoutMs; }
        protected override WebRequest GetWebRequest(Uri address)
        {
            var req = base.GetWebRequest(address);
            if (req != null) req.Timeout = _timeoutMs;
            return req;
        }
    }

    private sealed class JunctionMapping
    {
        public string Link;
        public string Target;
    }

    private sealed class PortablePaths
    {
        public string PortableRoot;
        public string DataRoot;
        public string ErrLog;
        public JunctionMapping[] Junctions;
    }

    private static PortablePaths BuildPaths(string portableRoot)
    {
        string dataRoot = Path.Combine(portableRoot, "Data");
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(docs))
            docs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents");

        return new PortablePaths
        {
            PortableRoot = portableRoot,
            DataRoot = dataRoot,
            ErrLog = Path.Combine(dataRoot, "last_error.log"),
            Junctions = new[]
            {
                new JunctionMapping
                {
                    Link = Path.Combine(appData, "ZaloData"),
                    Target = Path.Combine(dataRoot, "Roaming", "ZaloData")
                },
                new JunctionMapping
                {
                    Link = Path.Combine(localAppData, "ZaloPC"),
                    Target = Path.Combine(dataRoot, "Local", "ZaloPC")
                },
                new JunctionMapping
                {
                    Link = Path.Combine(docs, "Zalo Received Files"),
                    Target = Path.Combine(dataRoot, "Documents", "Zalo Received Files")
                }
            }
        };
    }

    private static void WithRetry(Action action, int retries = 5, int delayMs = 500)
    {
        for (int i = 0; i < retries; i++)
        {
            try
            {
                action();
                return;
            }
            catch
            {
                if (i == retries - 1) throw;
                Thread.Sleep(delayMs);
            }
        }
    }

    private static bool RegistryKeyExists(string subKey)
    {
        using (var k = Registry.CurrentUser.OpenSubKey(subKey, false))
            return k != null;
    }

    private static void DeleteRegistryKey(string subKey)
    {
        if (RegistryKeyExists(subKey))
            Registry.CurrentUser.DeleteSubKeyTree(subKey, false);
    }

    private static bool IsJunctionValid(JunctionMapping j)
    {
        string target = JunctionHelper.GetTarget(j.Link);
        return target != null && string.Equals(target, j.Target.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    private static void SetupJunction(JunctionMapping j)
    {
        Directory.CreateDirectory(j.Target);
        Directory.CreateDirectory(Path.GetDirectoryName(j.Link));

        if (JunctionHelper.IsReparsePoint(j.Link))
        {
            if (IsJunctionValid(j)) return;
            // Stale junction (drive letter changed, drive removed...): delete and recreate
            WithRetry(() => JunctionHelper.DeleteJunctionOnly(j.Link));
        }
        else if (Directory.Exists(j.Link))
        {
            // Never delete an existing backup: pick a new name instead
            string bakPath = j.Link + "_bak";
            if (Directory.Exists(bakPath))
                bakPath = j.Link + "_bak_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            while (Directory.Exists(bakPath))
                bakPath += "_x";
            WithRetry(() => Directory.Move(j.Link, bakPath));
        }

        JunctionHelper.Create(j.Link, j.Target);
        if (!IsJunctionValid(j))
            throw new IOException("Failed to verify junction: " + j.Link + " -> " + j.Target);
    }

    private static void SetupPortableEnvironment(PortablePaths p)
    {
        Directory.CreateDirectory(p.DataRoot);

        foreach (var j in p.Junctions)
            SetupJunction(j);

        foreach (var j in p.Junctions)
        {
            if (!IsJunctionValid(j))
                throw new IOException("Junction verification failed: " + j.Link);
        }

        // If the previous session ended abnormally the exit cleanup never ran
        RemoveZaloSelfRegistration();
    }

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    // Process.Handle opens with PROCESS_ALL_ACCESS and throws for every protected process.
    // The limited-information right is enough for the image path and never throws.
    private static string TryGetProcessPath(int pid)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    private static void WaitPortableAppExit(PortablePaths p)
    {
        string appPrefix = Path.Combine(p.PortableRoot, "App").TrimEnd('\\') + "\\";
        string zaloPcPrefix = Path.Combine(p.DataRoot, "Local", "ZaloPC").TrimEnd('\\') + "\\";

        while (true)
        {
            bool anyRunning = false;
            foreach (var proc in Process.GetProcesses())
            {
                using (proc)
                {
                    string exePath = TryGetProcessPath(proc.Id);
                    if (exePath != null && (
                        exePath.StartsWith(appPrefix, StringComparison.OrdinalIgnoreCase) ||
                        exePath.StartsWith(zaloPcPrefix, StringComparison.OrdinalIgnoreCase)))
                    {
                        anyRunning = true;
                        break;
                    }
                }
            }
            if (!anyRunning) break;
            Thread.Sleep(500);
        }
        Thread.Sleep(500);
    }

    // Entries the Zalo app registers on the host by itself (Start Menu shortcut,
    // zalo:// protocol handler, autostart). Safe to repeat.
    private static void RemoveZaloSelfRegistration()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string lnk = Path.Combine(appData, @"Microsoft\Windows\Start Menu\Programs\Zalo.lnk");
        try { if (File.Exists(lnk)) File.Delete(lnk); } catch { }
        try { DeleteRegistryKey(@"SOFTWARE\Classes\zalo"); } catch { }
        try
        {
            using (var runKey = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true))
            {
                if (runKey != null && runKey.GetValue("Zalo") != null)
                    runKey.DeleteValue("Zalo", false);
            }
        }
        catch { }
    }

    // Registered under our own name; the "Zalo" value the app creates itself is removed elsewhere
    private const string AutostartValueName = "ZaloPortable";

    // Keep the Run entry pointing at this exe, so moving the folder fixes itself on the next launch
    private static void EnsureAutostart()
    {
        try
        {
            string exe = "\"" + Application.ExecutablePath + "\"";
            using (var key = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"))
            {
                if (key == null) return;
                string cur = key.GetValue(AutostartValueName) as string;
                if (!string.Equals(cur, exe, StringComparison.OrdinalIgnoreCase))
                    key.SetValue(AutostartValueName, exe, RegistryValueKind.String);
            }
        }
        catch { }
    }

    // Remove the "downloaded from Internet" mark (Zone.Identifier stream) from this exe,
    // so autostart at logon doesn't trigger a security warning popup.
    // Win32 DeleteFile is required: .NET Framework File.Delete rejects paths containing ':'.
    private static void UnblockSelf()
    {
        try { DeleteFile(Application.ExecutablePath + ":Zone.Identifier"); }
        catch { }
    }

    private static void CleanupPortableEnvironment(PortablePaths p)
    {
        WaitPortableAppExit(p);
        RemoveZaloSelfRegistration();
    }

    private static Version GetShortVersion(string appExe)
    {
        if (!File.Exists(appExe)) return null;
        try
        {
            string pv = FileVersionInfo.GetVersionInfo(appExe).ProductVersion;
            if (string.IsNullOrWhiteSpace(pv)) return null;
            string[] parts = pv.Split('.');
            if (parts.Length >= 3)
            {
                Version v;
                if (Version.TryParse(parts[0] + "." + parts[1] + "." + parts[2], out v))
                    return v;
            }
            Version full;
            return Version.TryParse(pv, out full) ? full : null;
        }
        catch { return null; }
    }

    private static string JsonString(string json, string name)
    {
        var m = Regex.Match(json, "\"" + name + "\"\\s*:\\s*\"([^\"]*)\"");
        return m.Success ? m.Groups[1].Value : null;
    }

    // Reads latest-versions.json from the site instead of calling the GitHub API (no rate limit)
    private static string GetLatestRelease(int timeoutMs, out Version latestVersion)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        using (var wc = new TimeoutWebClient(timeoutMs))
        {
            wc.Headers.Add("User-Agent", "ZaloPC-Portable-Launcher");
            wc.CachePolicy = new RequestCachePolicy(RequestCacheLevel.BypassCache);
            string json = wc.DownloadString(BaseUrl + "/latest-versions.json");

            string tag = JsonString(json, "tag");
            string file = JsonString(json, "file");
            Version ver;
            if (!Version.TryParse(JsonString(json, "version"), out ver) ||
                string.IsNullOrEmpty(tag) || string.IsNullOrEmpty(file))
                throw new Exception("Invalid latest-versions.json from " + BaseUrl);

            latestVersion = ver;
            return BaseUrl + "/" + Uri.EscapeDataString(tag) + "/" + Uri.EscapeDataString(file);
        }
    }

    private static void ReplaceAppDirectory(string srcRoot, string appDir)
    {
        string backupDir = appDir + "_old_" + Guid.NewGuid().ToString("N").Substring(0, 6);
        bool movedOld = false;
        try
        {
            if (Directory.Exists(appDir))
            {
                Directory.Move(appDir, backupDir);
                movedOld = true;
            }
            Directory.Move(srcRoot, appDir);
        }
        catch
        {
            if (movedOld && !Directory.Exists(appDir) && Directory.Exists(backupDir))
            {
                try { Directory.Move(backupDir, appDir); } catch { }
            }
            throw;
        }
        if (movedOld && Directory.Exists(backupDir))
        {
            try { Directory.Delete(backupDir, true); } catch { }
        }
    }

    // ---- Launcher self-update -------------------------------------------------
    // Windows lets us RENAME a running exe but not overwrite it, so:
    //   Zalo.exe -> Zalo.exe.old, Zalo.exe.new -> Zalo.exe, relaunch, delete .old on next start.
    // The new exe is only accepted if its SHA-256 matches the one published in launcher.json.
    private const long MaxLauncherSize = 2L * 1024 * 1024;

    private static void CleanupOldLauncher()
    {
        string self = Application.ExecutablePath;
        try
        {
            string tmp = self + ".new";
            if (File.Exists(tmp)) File.Delete(tmp);
        }
        catch { }

        string old = self + ".old";
        if (!File.Exists(old)) return;

        // Right after a self-update the previous launcher process may still be exiting
        // and holding its image, so retry in the background (up to ~10s) without delaying startup.
        var t = new Thread(() =>
        {
            for (int i = 0; i < 20; i++)
            {
                try { File.Delete(old); return; }
                catch { Thread.Sleep(500); }
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    // Leftovers from an interrupted update (App_old_xxxxxx, ZaloSetupTemp_xxxxxxxx)
    private static void CleanupLeftovers(string portableRoot)
    {
        try
        {
            foreach (string d in Directory.GetDirectories(portableRoot))
            {
                string name = Path.GetFileName(d);
                if (name.StartsWith("App_old_", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("ZaloSetupTemp_", StringComparison.OrdinalIgnoreCase))
                {
                    try { Directory.Delete(d, true); } catch { }
                }
            }
        }
        catch { }
    }

    // Returns true if Zalo.exe was replaced and the caller must relaunch it.
    private static bool TrySelfUpdate()
    {
        string tmp = null;
        try
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string self = Application.ExecutablePath;
            Version current = Assembly.GetExecutingAssembly().GetName().Version;

            string json;
            using (var wc = new TimeoutWebClient(4000))
            {
                wc.Headers.Add("User-Agent", "ZaloPC-Portable-Launcher");
                wc.CachePolicy = new RequestCachePolicy(RequestCacheLevel.BypassCache);
                json = wc.DownloadString(BaseUrl + "/launcher.json");
            }

            Version latest;
            string file = JsonString(json, "file");
            string sha = JsonString(json, "sha256");
            if (!Version.TryParse(JsonString(json, "version"), out latest) ||
                string.IsNullOrEmpty(file) || string.IsNullOrEmpty(sha))
                return false;
            if (latest <= current) return false; // also prevents downgrade / update loops

            tmp = self + ".new";
            if (File.Exists(tmp)) File.Delete(tmp);
            using (var wc = new TimeoutWebClient(15000))
            {
                wc.Headers.Add("User-Agent", "ZaloPC-Portable-Launcher");
                wc.DownloadFile(BaseUrl + "/setup/" + Uri.EscapeDataString(file), tmp);
            }

            byte[] data = File.ReadAllBytes(tmp);
            if (data.Length < 1024 || data.Length > MaxLauncherSize || data[0] != (byte)'M' || data[1] != (byte)'Z')
                throw new InvalidDataException("Invalid launcher download.");

            string actual;
            using (var h = SHA256.Create())
                actual = BitConverter.ToString(h.ComputeHash(data)).Replace("-", "");
            if (!string.Equals(actual, sha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Launcher checksum mismatch.");

            string old = self + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(self, old);
            try
            {
                File.Move(tmp, self);
            }
            catch
            {
                try { File.Move(old, self); } catch { }
                throw;
            }
            return true;
        }
        catch
        {
            try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch { }
            return false; // offline / any error: just keep running the current launcher
        }
    }

    private static bool DownloadAndInstallZalo(string portableRoot, string appExe, Version latestVer, string zipUrl, bool isFirstInstall)
    {
        Application.EnableVisualStyles();
        using (var form = new Form())
        {
            form.Text = isFirstInstall ? "ZaloPC Portable - First-Time Setup" : "ZaloPC Portable - Updating";
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.StartPosition = FormStartPosition.CenterScreen;
            form.MaximizeBox = false;
            form.MinimizeBox = false;
            form.ControlBox = false;
            form.ClientSize = new Size(420, 110);

            var label = new Label
            {
                Text = string.Format("Preparing ZaloPC {0}...", latestVer),
                Location = new Point(16, 18),
                Size = new Size(388, 22),
                AutoEllipsis = true
            };
            var bar = new ProgressBar
            {
                Location = new Point(16, 50),
                Size = new Size(388, 24),
                Style = ProgressBarStyle.Continuous,
                Value = 0
            };
            form.Controls.Add(label);
            form.Controls.Add(bar);

            Exception downloadError = null;

            form.Shown += (s, e) =>
            {
                var t = new Thread(() =>
                {
                    string tempDir = Path.Combine(portableRoot, "ZaloSetupTemp_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    try
                    {
                        string zipFile = Path.Combine(tempDir, "zalo.zip");
                        string extractDir = Path.Combine(tempDir, "extracted");
                        Directory.CreateDirectory(tempDir);

                        using (var wc = new WebClient())
                        {
                            wc.Headers.Add("User-Agent", "ZaloPC-Portable-Launcher");
                            var done = new ManualResetEventSlim(false);
                            Exception asyncErr = null;
                            long lastProgressTicks = DateTime.UtcNow.Ticks;

                            wc.DownloadProgressChanged += (ps, pe) =>
                            {
                                Interlocked.Exchange(ref lastProgressTicks, DateTime.UtcNow.Ticks);
                                try
                                {
                                    form.BeginInvoke((Action)(() =>
                                    {
                                        bar.Value = Math.Min(100, Math.Max(0, pe.ProgressPercentage));
                                        label.Text = string.Format(
                                            "{0} ZaloPC {1}... {2}%",
                                            isFirstInstall ? "Downloading" : "Updating to",
                                            latestVer,
                                            pe.ProgressPercentage
                                        );
                                    }));
                                } catch { }
                            };
                            wc.DownloadFileCompleted += (cs, ce) =>
                            {
                                asyncErr = ce.Error ?? (ce.Cancelled ? new TimeoutException("Download stalled (no data for 30s).") : null);
                                done.Set();
                            };
                            wc.DownloadFileAsync(new Uri(zipUrl), zipFile);
                            // The form has no close button, so a stalled download must not hang forever
                            while (!done.Wait(1000))
                            {
                                if (new TimeSpan(DateTime.UtcNow.Ticks - Interlocked.Read(ref lastProgressTicks)).TotalSeconds > 30)
                                    wc.CancelAsync();
                            }
                            if (asyncErr != null) throw asyncErr;
                        }

                        form.Invoke((Action)(() =>
                        {
                            bar.Style = ProgressBarStyle.Marquee;
                            label.Text = string.Format("Installing ZaloPC {0}...", latestVer);
                        }));

                        ZipFile.ExtractToDirectory(zipFile, extractDir);

                        string[] topDirs = Directory.GetDirectories(extractDir);
                        string[] topFiles = Directory.GetFiles(extractDir);
                        string srcRoot = (topDirs.Length == 1 && topFiles.Length == 0) ? topDirs[0] : extractDir;
                        if (!File.Exists(Path.Combine(srcRoot, "Zalo.exe")))
                            throw new Exception("Downloaded package does not contain Zalo.exe.");

                        ReplaceAppDirectory(srcRoot, Path.Combine(portableRoot, "App"));
                    }
                    catch (Exception ex)
                    {
                        downloadError = ex;
                    }
                    finally
                    {
                        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
                        try { form.BeginInvoke((Action)(() => form.Close())); } catch { }
                    }
                });
                t.IsBackground = true;
                t.Start();
            };

            Application.Run(form);

            if (downloadError != null || !File.Exists(appExe))
            {
                if (isFirstInstall)
                {
                    string errText = downloadError != null ? downloadError.Message : "Unknown error.";
                    MessageBox.Show(
                        "Failed to download ZaloPC automatically:\n\n" + errText + "\n\nPlease check your internet connection and try again.",
                        "ZaloPC Portable",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error
                    );
                    return false;
                }
                return true;
            }
            return true;
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string portableRoot = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        string appExe = Path.Combine(portableRoot, "App", "Zalo.exe");
        string argStr = args.Length > 0 ? string.Join(" ", Array.ConvertAll(args, a => "\"" + a + "\"")) : "";
        var paths = BuildPaths(portableRoot);

        bool createdNew;
        string mutexName = "Local\\ZaloPCPortable_" + portableRoot.ToLowerInvariant().GetHashCode().ToString("X8");
        using (var mutex = new Mutex(true, mutexName, out createdNew))
        {
            if (!createdNew)
            {
                if (File.Exists(appExe))
                    Process.Start(new ProcessStartInfo { FileName = appExe, Arguments = argStr, UseShellExecute = true });
                return 0;
            }

            CleanupOldLauncher();
            CleanupLeftovers(portableRoot);
            if (TrySelfUpdate())
            {
                // Close our handle on the named mutex first, otherwise the new
                // process would think another instance is running and just exit.
                try { mutex.ReleaseMutex(); } catch { }
                mutex.Close();
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = Application.ExecutablePath, Arguments = argStr, UseShellExecute = true });
                }
                catch { }
                return 0;
            }

            EnsureAutostart();
            UnblockSelf();

            bool appExists = File.Exists(appExe);
            Version currentVer = GetShortVersion(appExe);
            try
            {
                Version latestVer;
                string zipUrl = GetLatestRelease(appExists ? 4000 : 15000, out latestVer);
                if (!appExists || (currentVer != null && latestVer > currentVer))
                {
                    if (!DownloadAndInstallZalo(portableRoot, appExe, latestVer, zipUrl, !appExists))
                        return 1;
                }
            }
            catch (Exception ex)
            {
                if (!appExists)
                {
                    MessageBox.Show(
                        "Failed to check latest ZaloPC release:\n\n" + ex.Message + "\n\nPlease check your internet connection and try again.",
                        "ZaloPC Portable",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error
                    );
                    return 1;
                }
            }

            try
            {
                SetupPortableEnvironment(paths);
            }
            catch (Exception ex)
            {
                try
                {
                    Directory.CreateDirectory(paths.DataRoot);
                    File.WriteAllText(paths.ErrLog, "[" + DateTime.Now.ToString("o") + "] " + ex.ToString(), Encoding.UTF8);
                }
                catch { }
                MessageBox.Show(
                    "Failed to set up portable environment:\n\n" + ex.Message + "\n\nPlease close any running Zalo processes and try again.",
                    "ZaloPC Portable",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
                return 1;
            }

            using (var appProc = Process.Start(new ProcessStartInfo { FileName = appExe, Arguments = argStr, UseShellExecute = false }))
            {
                if (appProc != null) appProc.WaitForExit();
            }

            try
            {
                CleanupPortableEnvironment(paths);
            }
            catch (Exception ex)
            {
                try
                {
                    Directory.CreateDirectory(paths.DataRoot);
                    File.WriteAllText(paths.ErrLog, "[" + DateTime.Now.ToString("o") + "] Cleanup: " + ex.ToString(), Encoding.UTF8);
                }
                catch { }
            }
        }

        return 0;
    }
}