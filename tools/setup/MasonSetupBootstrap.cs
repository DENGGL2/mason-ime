using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace Mason.SetupBootstrap {
  internal sealed class SetupProgress {
    public string Message;
    public bool Indeterminate;
    public int Percent;
  }

  internal static class Program {
    [DllImport("user32.dll", CharSet=CharSet.Unicode, EntryPoint="MessageBoxW", SetLastError=true)]
    private static extern int NativeMessageBox(IntPtr window, string text, string caption, uint type);

    [STAThread]
    private static int Main() {
      try {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var window = new SetupWindow()) Application.Run(window);
        return 0;
      } catch (Exception error) {
        ShowFailure(error);
        return 1;
      }
    }

    internal static void ShowFailure(Exception error) {
      string log = Path.Combine(Path.GetTempPath(), "Mason-setup.log");
      string message = "安装准备失败。错误日志：" + log + Environment.NewLine + Environment.NewLine + error.Message;
      try {
        File.AppendAllText(log, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + error + Environment.NewLine,
                           new UTF8Encoding(false));
      } catch { }
      try {
        NativeMessageBox(IntPtr.Zero, message, "Mason 输入法安装", 0x10);
      } catch {
        try {
          Process.Start(new ProcessStartInfo("notepad.exe", "\"" + log + "\"") { UseShellExecute=true });
        } catch { }
      }
    }
  }

  internal sealed class SetupWindow : Form {
    private readonly BackgroundWorker worker;
    private readonly Label detail;
    private readonly Label percent;
    private readonly ProgressBar progress;

    public SetupWindow() {
      Text = "Mason 输入法安装";
      ClientSize = new Size(440, 166);
      FormBorderStyle = FormBorderStyle.FixedDialog;
      StartPosition = FormStartPosition.CenterScreen;
      MaximizeBox = false;
      MinimizeBox = false;
      ControlBox = false;
      ShowInTaskbar = true;
      TopMost = true;
      BackColor = Color.FromArgb(246, 246, 248);

      var title = new Label {
        AutoSize = false,
        Location = new Point(28, 22),
        Size = new Size(384, 30),
        Font = new Font("Microsoft YaHei UI", 15, FontStyle.Bold),
        ForeColor = Color.FromArgb(35, 35, 38),
        Text = "正在准备安装"
      };
      Controls.Add(title);

      detail = new Label {
        AutoSize = false,
        Location = new Point(30, 60),
        Size = new Size(380, 22),
        Font = new Font("Microsoft YaHei UI", 9),
        ForeColor = Color.FromArgb(105, 105, 110),
        Text = "正在校验安装文件"
      };
      Controls.Add(detail);

      progress = new ProgressBar {
        Location = new Point(30, 96),
        Size = new Size(380, 12),
        Minimum = 0,
        Maximum = 100,
        Style = ProgressBarStyle.Marquee
      };
      Controls.Add(progress);

      percent = new Label {
        AutoSize = false,
        Location = new Point(30, 116),
        Size = new Size(380, 20),
        Font = new Font("Microsoft YaHei UI", 8),
        ForeColor = Color.FromArgb(120, 120, 125),
        TextAlign = ContentAlignment.MiddleRight,
        Text = ""
      };
      Controls.Add(percent);

      worker = new BackgroundWorker { WorkerReportsProgress=true };
      worker.DoWork += PrepareAndRunInstaller;
      worker.ProgressChanged += UpdateProgress;
      worker.RunWorkerCompleted += Finish;
      Shown += delegate { worker.RunWorkerAsync(); };
    }

    private void PrepareAndRunInstaller(object sender, DoWorkEventArgs args) {
      var task = (BackgroundWorker)sender;
      string infoText;
      using (Stream infoStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Mason.Setup.Info")) {
        if (infoStream == null) throw new FileNotFoundException("安装包缺少内嵌版本信息。", "Mason.Setup.Info");
        using (var reader = new StreamReader(infoStream, Encoding.ASCII)) infoText = reader.ReadToEnd();
      }
      string[] info = infoText.Split(new[] {'\r', '\n'}, StringSplitOptions.RemoveEmptyEntries);
      if (info.Length < 2) throw new InvalidDataException("安装包信息不完整。");
      string version = info[0].Trim();
      string expectedHash = info[1].Trim().ToLowerInvariant();
      if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+$") || !Regex.IsMatch(expectedHash, @"^[0-9a-f]{64}$"))
        throw new InvalidDataException("安装包版本或校验值无效。");

      string packageRoot = Path.Combine(Path.GetTempPath(), "Mason-setup-" + version + "-" + expectedHash.Substring(0, 8));
      Directory.CreateDirectory(packageRoot);
      Stream package = Assembly.GetExecutingAssembly().GetManifestResourceStream("Mason.Setup.PackageZip");
      if (package == null) throw new FileNotFoundException("安装包缺少内嵌 ZIP 数据。", "Mason.Setup.PackageZip");
      if (!package.CanSeek) {
        var seekable = new MemoryStream();
        using (package) package.CopyTo(seekable);
        seekable.Position = 0;
        package = seekable;
      }
      using (package) {
      if (package.Length <= 0 || package.Length > 1024L * 1024 * 1024) throw new InvalidDataException("安装 ZIP 大小超出预期。");
      task.ReportProgress(0, new SetupProgress { Message="正在校验安装文件", Indeterminate=true });
      string actualHash;
      using (var sha = SHA256.Create())
        actualHash = BitConverter.ToString(sha.ComputeHash(package)).Replace("-", "").ToLowerInvariant();
      if (!String.Equals(actualHash, expectedHash, StringComparison.Ordinal))
        throw new InvalidDataException("安装文件校验失败，请重新下载完整安装包。");
      package.Position = 0;

      string payloadRoot = Path.Combine(packageRoot, "payload");
      Directory.CreateDirectory(payloadRoot);
      string rootPrefix = Path.GetFullPath(payloadRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                          + Path.DirectorySeparatorChar;
      long totalBytes = 0;
      long doneBytes = 0;
      DateTime nextRefresh = DateTime.UtcNow.AddMilliseconds(100);
      byte[] buffer = new byte[131072];

      task.ReportProgress(0, new SetupProgress { Message="正在解压安装文件", Indeterminate=true });
      using (var archive = new ZipArchive(package, ZipArchiveMode.Read, true)) {
        foreach (ZipArchiveEntry entry in archive.Entries) totalBytes += entry.Length;
        if (totalBytes <= 0) throw new InvalidDataException("安装包内容为空。");
        task.ReportProgress(0, new SetupProgress { Message="正在解压安装文件", Indeterminate=false, Percent=0 });

        foreach (ZipArchiveEntry entry in archive.Entries) {
          string relativePath = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
          string targetPath = Path.GetFullPath(Path.Combine(rootPrefix, relativePath));
          if (!targetPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("安装包包含无效文件路径。");

          if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) {
            Directory.CreateDirectory(targetPath);
            continue;
          }

          string parent = Path.GetDirectoryName(targetPath);
          if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
          using (Stream input = entry.Open())
          using (var output = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None)) {
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0) {
              output.Write(buffer, 0, read);
              doneBytes += read;
              if (DateTime.UtcNow >= nextRefresh) {
                int value = (int)Math.Min(100, Math.Floor(100.0 * doneBytes / totalBytes));
                task.ReportProgress(value, new SetupProgress { Message="正在解压安装文件", Indeterminate=false, Percent=value });
                nextRefresh = DateTime.UtcNow.AddMilliseconds(100);
              }
            }
          }
        }
      }

      string installer = Path.Combine(payloadRoot, "Mason.Install.exe");
      string manifestPath = Path.Combine(payloadRoot, "_files", "install-manifest.json");
      if (!File.Exists(installer)) throw new FileNotFoundException("安装程序缺失。", installer);
      if (!File.Exists(manifestPath)) throw new FileNotFoundException("安装清单缺失。", manifestPath);
      string manifest = File.ReadAllText(manifestPath, Encoding.UTF8);
      string versionPattern = "\"Version\"\\s*:\\s*\"" + Regex.Escape(version) + "\"";
      if (!Regex.IsMatch(manifest, versionPattern)) throw new InvalidDataException("安装 ZIP 的版本与启动器不一致。");

      task.ReportProgress(100, new SetupProgress { Message="准备完成，正在打开安装向导", Indeterminate=false, Percent=100 });
      Thread.Sleep(250);
      using (Process process = Process.Start(new ProcessStartInfo(installer) {
        WorkingDirectory=payloadRoot,
        UseShellExecute=true,
        WindowStyle=ProcessWindowStyle.Normal
      })) {
        if (process == null) throw new InvalidOperationException("无法启动 Mason 安装向导。");
        BeginInvoke(new Action(Hide));
        process.WaitForExit();
      }
      }
    }

    private void UpdateProgress(object sender, ProgressChangedEventArgs args) {
      var state = args.UserState as SetupProgress;
      if (state == null) return;
      detail.Text = state.Message;
      progress.Style = state.Indeterminate ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
      if (!state.Indeterminate) progress.Value = Math.Max(0, Math.Min(100, state.Percent));
      percent.Text = state.Indeterminate ? "" : Math.Max(0, Math.Min(100, state.Percent)) + "%";
    }

    private void Finish(object sender, RunWorkerCompletedEventArgs args) {
      if (args.Error != null) Program.ShowFailure(args.Error);
      Close();
    }
  }
}
