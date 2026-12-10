using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

[assembly: AssemblyTitle("ZaloPC Portable Launcher")]
[assembly: AssemblyCompany("bibica.net")]
[assembly: AssemblyProduct("ZaloPC Portable")]
[assembly: AssemblyCopyright("Copyright (c) bibica.net")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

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
    private const string Repo = "bibicadotnet/ZaloPC-Portable";
    private const string ZaloRegSubKey = @"Software\vng.zalo.pc";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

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

    private sealed class FileMapping
    {
        public string Host;
        public string Portable;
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
        public string SessionFile;
        public string RegFile;
        public string ErrLog;
        public string CurrentSessionId;
        public FileMapping[] Files;
        public JunctionMapping[] Junctions;
    }

    private static PortablePaths BuildPaths(string portableRoot)
    {
        string dataRoot = Path.Combine(portableRoot, "Data");
        string regDir = Path.Combine(portableRoot, "Registry");
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(docs))
            docs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents");

        return new PortablePaths
        {
            PortableRoot = portableRoot,
            DataRoot = dataRoot,
            SessionFile = Path.Combine(dataRoot, ".session_active"),
            RegFile = Path.Combine(regDir, "a.reg"),
            ErrLog = Path.Combine(dataRoot, "last_error.log"),
            CurrentSessionId = Environment.MachineName + "|" + Environment.UserName,
            Files = new[]
            {
                new FileMapping
                {
                    Host = Path.Combine(appData, "zmeta.json"),
                    Portable = Path.Combine(dataRoot, "Roaming", "zmeta.json")
                },
                new FileMapping
                {
                    Host = Path.Combine(appData, "z_u.txt"),
                    Portable = Path.Combine(dataRoot, "Roaming", "z_u.txt")
                }
            },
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

    private static int RunRegExe(string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "reg.exe",
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using (var p = Process.Start(psi))
        {
            p.WaitForExit();
            return p.ExitCode;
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

    private static void AtomicCopy(string src, string dest)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest));
        string tmp = dest + ".tmp";
        File.Copy(src, tmp, true);
        if (File.Exists(dest))
            File.Replace(tmp, dest, null);
        else
            File.Move(tmp, dest);
    }

    private static void ExportRegistryKey(string fullKey, string outFile)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outFile));
        string tmp = outFile + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);

        int code = RunRegExe(string.Format("export \"{0}\" \"{1}\" /y", fullKey, tmp));
        if (code == 0 && File.Exists(tmp) && new FileInfo(tmp).Length > 0)
        {
            if (File.Exists(outFile))
                File.Replace(tmp, outFile, null);
            else
                File.Move(tmp, outFile);
        }
        else
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    private static void ImportRegistryKey(string inFile)
    {
        if (File.Exists(inFile))
            RunRegExe(string.Format("import \"{0}\"", inFile));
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
            string bakPath = j.Link + "_bak";
            WithRetry(() =>
            {
                if (Directory.Exists(bakPath))
                    Directory.Delete(bakPath, true);
                Directory.Move(j.Link, bakPath);
            });
        }

        JunctionHelper.Create(j.Link, j.Target);
        if (!IsJunctionValid(j))
            throw new IOException("Failed to verify junction: " + j.Link + " -> " + j.Target);
    }

    private static void SetupPortableEnvironment(PortablePaths p)
    {
        Directory.CreateDirectory(p.DataRoot);
        Directory.CreateDirectory(Path.Combine(p.DataRoot, "Roaming"));
        Directory.CreateDirectory(Path.GetDirectoryName(p.RegFile));

        // A leftover .session_active on the same machine means the previous session
        // ended abnormally, so the data on the host is newer than the portable copy.
        bool unclean = false;
        if (File.Exists(p.SessionFile))
        {
            string prev = File.ReadAllText(p.SessionFile, Encoding.UTF8).Trim();
            unclean = string.Equals(prev, p.CurrentSessionId, StringComparison.Ordinal);
        }

        foreach (var fm in p.Files)
        {
            if (unclean && File.Exists(fm.Host))
                AtomicCopy(fm.Host, fm.Portable);
            else if (File.Exists(fm.Portable))
                AtomicCopy(fm.Portable, fm.Host);
        }

        if (unclean && RegistryKeyExists(ZaloRegSubKey))
        {
            ExportRegistryKey(@"HKCU\" + ZaloRegSubKey, p.RegFile);
        }
        else if (File.Exists(p.RegFile))
        {
            DeleteRegistryKey(ZaloRegSubKey);
            ImportRegistryKey(p.RegFile);
        }

        foreach (var j in p.Junctions)
            SetupJunction(j);

        foreach (var j in p.Junctions)
        {
            if (!IsJunctionValid(j))
                throw new IOException("Junction verification failed: " + j.Link);
        }

        File.WriteAllText(p.SessionFile, p.CurrentSessionId, Encoding.UTF8);
    }

    private static string TryGetProcessPath(Process proc)
    {
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            if (QueryFullProcessImageName(proc.Handle, 0, sb, ref size))
                return sb.ToString();
        }
        catch { }
        return null;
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
                    string exePath = TryGetProcessPath(proc);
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

    private static void CleanupPortableEnvironment(PortablePaths p)
    {
        WaitPortableAppExit(p);

        // Only back up to portable; nothing is deleted from the host here.
        // If power is lost midway, .session_active remains and the next run recovers from the host.
        foreach (var fm in p.Files)
        {
            if (File.Exists(fm.Host))
                AtomicCopy(fm.Host, fm.Portable);
        }

        if (RegistryKeyExists(ZaloRegSubKey))
            ExportRegistryKey(@"HKCU\" + ZaloRegSubKey, p.RegFile);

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

        // Remove the session flag last: every step above is safe to repeat
        try { if (File.Exists(p.SessionFile)) File.Delete(p.SessionFile); } catch { }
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

    private static string GetLatestRelease(int timeoutMs, out Version latestVersion)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        string apiUrl = "https://api.github.com/repos/" + Repo + "/releases?per_page=100";
        using (var wc = new TimeoutWebClient(timeoutMs))
        {
            wc.Headers.Add("User-Agent", "ZaloPC-Portable-Launcher");
            string json = wc.DownloadString(apiUrl);
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var releases = ser.Deserialize<List<Dictionary<string, object>>>(json);

            Version bestVer = null;
            string bestUrl = null;

            foreach (var rel in releases)
            {
                object tagObj;
                if (!rel.TryGetValue("tag_name", out tagObj) || tagObj == null) continue;
                string tag = tagObj.ToString();
                if (!tag.StartsWith("Zalo-", StringComparison.OrdinalIgnoreCase)) continue;

                Version ver;
                if (!Version.TryParse(tag.Substring(5), out ver)) continue;

                object assetsObj;
                if (!rel.TryGetValue("assets", out assetsObj)) continue;
                var assets = assetsObj as System.Collections.ArrayList;
                if (assets == null) continue;

                string zipUrl = null;
                foreach (Dictionary<string, object> asset in assets)
                {
                    object nameObj, urlObj;
                    if (asset.TryGetValue("name", out nameObj) && asset.TryGetValue("browser_download_url", out urlObj))
                    {
                        if (nameObj != null && nameObj.ToString().EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        {
                            zipUrl = urlObj.ToString();
                            break;
                        }
                    }
                }

                if (zipUrl != null && (bestVer == null || ver > bestVer))
                {
                    bestVer = ver;
                    bestUrl = zipUrl;
                }
            }

            if (bestUrl == null)
                throw new Exception("Could not find a valid Zalo release package on GitHub.");

            latestVersion = bestVer;
            return bestUrl;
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

            form.Shown += async (s, e) =>
            {
                string tempDir = Path.Combine(portableRoot, "ZaloSetupTemp_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                try
                {
                    await Task.Run(() =>
                    {
                        string zipFile = Path.Combine(tempDir, "zalo.zip");
                        string extractDir = Path.Combine(tempDir, "extracted");
                        Directory.CreateDirectory(tempDir);

                        using (var wc = new WebClient())
                        {
                            wc.Headers.Add("User-Agent", "ZaloPC-Portable-Launcher");
                            var done = new ManualResetEventSlim(false);
                            Exception asyncErr = null;

                            wc.DownloadProgressChanged += (ps, pe) =>
                            {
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
                                asyncErr = ce.Error;
                                done.Set();
                            };
                            wc.DownloadFileAsync(new Uri(zipUrl), zipFile);
                            done.Wait();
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
                    });
                }
                catch (Exception ex)
                {
                    downloadError = ex;
                }
                finally
                {
                    try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
                    form.Close();
                }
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
