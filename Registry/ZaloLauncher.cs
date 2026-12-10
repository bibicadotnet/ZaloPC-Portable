using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("ZaloPC Portable")]
[assembly: AssemblyProduct("ZaloPC Portable")]
[assembly: AssemblyVersion("2.0.0.0")]

internal static class ZaloLauncher
{
    private const string Repo = "bibicadotnet/ZaloPC-Portable";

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

    private static int RunPowerShell(string scriptPath, string mode)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = string.Format("-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{0}\" -Mode {1}", scriptPath, mode),
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        using (var proc = Process.Start(psi))
        {
            proc.WaitForExit();
            return proc.ExitCode;
        }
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
                // Non-fatal on update: continue launching existing App\Zalo.exe
                return true;
            }
            return true;
        }
    }

    private static void RedirectStartupRunKey(string appExe, string launcherExe)
    {
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true))
            {
                if (key == null) return;
                object valObj = key.GetValue("Zalo");
                if (valObj == null) return;
                string val = valObj.ToString();
                int idx = val.IndexOf(appExe, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    string updated = val.Substring(0, idx) + launcherExe + val.Substring(idx + appExe.Length);
                    key.SetValue("Zalo", updated, RegistryValueKind.String);
                }
            }
        }
        catch { }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string portableRoot = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        string regDir = Path.Combine(portableRoot, "Registry");
        string appExe = Path.Combine(portableRoot, "App", "Zalo.exe");
        string launcherExe = Path.Combine(portableRoot, "Zalo.exe");
        string envScript = Path.Combine(regDir, "zalo_env.ps1");
        string errLog = Path.Combine(portableRoot, "Data", "last_error.log");
        string argStr = args.Length > 0 ? string.Join(" ", Array.ConvertAll(args, a => "\"" + a + "\"")) : "";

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

            if (RunPowerShell(envScript, "Setup") != 0 || RunPowerShell(envScript, "Verify") != 0)
            {
                string msg = File.Exists(errLog)
                    ? File.ReadAllText(errLog)
                    : "Failed to create portable folder junctions (ZaloData / ZaloPC may be locked on drive C). Please close all running Zalo processes and try again.";
                MessageBox.Show(msg, "ZaloPC Portable", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }

            using (var appProc = Process.Start(new ProcessStartInfo { FileName = appExe, Arguments = argStr, UseShellExecute = false }))
            {
                if (appProc != null)
                {
                    while (!appProc.WaitForExit(5000))
                    {
                        RedirectStartupRunKey(appExe, launcherExe);
                    }
                }
            }

            RunPowerShell(envScript, "Cleanup");
        }

        return 0;
    }
}
