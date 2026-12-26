using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Mason.Common;

namespace Mason.Service {
  // A single companion of this session's engine. No microphone access or shortcut registration.
  internal static class VoiceRecovery {
    internal const string Argument = "--watch-voice";
    private static string Scope(string user) { return VoiceOptions.InstanceName(user) + "-Watch"; }

    internal static void Start(string engine) {
      using (Process.Start(new ProcessStartInfo(Path.Combine(engine, "Mason.Server.exe"), Argument) {
        UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
        WorkingDirectory = engine
      })) { }
    }

    // Hold the stop event through /quit. A late watcher must not race the installer.
    internal static EventWaitHandle Suspend(string user) {
      string name = Scope(user);
      var stop = new EventWaitHandle(false, EventResetMode.ManualReset, name + "-Stop");
      stop.Set();
      try {
        using (var owner = new Mutex(false, name)) {
          bool locked = false;
          try {
            try { locked = owner.WaitOne(3500); } catch (AbandonedMutexException) { locked = true; }
            if (!locked) throw new TimeoutException("语音监控尚未退出，请重试。");
          } finally { if (locked) owner.ReleaseMutex(); }
        }
        return stop;
      } catch { stop.Dispose(); throw; }
    }

    private static Process FindEngine(string engine) {
      string expected = Path.GetFullPath(Path.Combine(engine, "WeaselServer.exe"));
      int session;
      using (var current = Process.GetCurrentProcess()) session = current.SessionId;
      Process match = null;
      foreach (var p in Process.GetProcessesByName("WeaselServer")) {
        try {
          if (match == null && p.SessionId == session && !p.HasExited &&
              String.Equals(p.MainModule.FileName, expected, StringComparison.OrdinalIgnoreCase)) match = p;
        } catch (InvalidOperationException) { }
          catch (System.ComponentModel.Win32Exception) { }
        finally { if (p != match) p.Dispose(); }
      }
      return match;
    }

    private static void Log(string app, string message) {
      try {
        string path = Path.Combine(MasonPaths.Logs(app), "语音自动恢复.log");
        File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message +
          Environment.NewLine, new UTF8Encoding(false));
      } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    internal static void Run(string engine, string app) {
      if (!String.Equals(Path.GetFullPath(engine).TrimEnd('\\'), Path.GetFullPath(MasonPaths.Program(app)).TrimEnd('\\'),
          StringComparison.OrdinalIgnoreCase)) return;
      string user = MasonPaths.UserData(app), name = Scope(user);
      using (var stop = new EventWaitHandle(false, EventResetMode.ManualReset, name + "-Stop"))
      using (var owner = new Mutex(false, name)) {
        bool locked = false;
        try {
          try { locked = owner.WaitOne(0); } catch (AbandonedMutexException) { locked = true; }
          if (!locked || stop.WaitOne(0)) return;
          // At login the launcher and engine can finish starting in either order.
          for (int attempt = 0; attempt < 30 && !stop.WaitOne(0); ++attempt) {
            using (var server = FindEngine(engine)) {
              if (server != null) { Watch(server, app, user, stop); return; }
            }
            if (stop.WaitOne(300)) return;
          }
        } finally { if (locked) owner.ReleaseMutex(); }
      }
    }

    private static void Watch(Process server, string app, string user, WaitHandle stop) {
      var clock = Stopwatch.StartNew();
      long retryAt = 0, healthySince = -1;
      int delay = 2000;
      string ui = MasonPaths.RuntimeFile(app, "ui");
      Log(app, "watch.started engine=" + server.Id);
      try {
        while (!stop.WaitOne(1000) && !server.HasExited) {
          try {
            long now = clock.ElapsedMilliseconds;
            if (VoiceOptions.IsRunning(user)) {
              if (healthySince < 0) healthySince = now;
              if (now - healthySince >= 30000) { delay = 2000; retryAt = 0; }
              continue;
            }
            healthySince = -1;
            if (now < retryAt) continue;
            if (!VoiceOptions.Read(user).Enabled || VoiceOptions.ShortcutBeingEdited(user)) continue;
            if (!File.Exists(Path.Combine(ui, "Mason.Voice.exe")) ||
                (VoiceOptions.FindModelDirectory(user) == null && VoiceOptions.FindModelDirectory(ui) == null)) continue;
            // Slow down repeated startup failures, but keep checking the stop signal every second.
            retryAt = now + delay;
            delay = Math.Min(delay * 2, 60000);
            if (stop.WaitOne(0) || server.HasExited || VoiceOptions.IsRunning(user) || !VoiceOptions.Read(user).Enabled) continue;
            VoiceOptions.Start(app);
            Log(app, "voice.restart_requested");
          } catch (Exception error) {
            retryAt = clock.ElapsedMilliseconds + delay;
            delay = Math.Min(delay * 2, 60000);
            Log(app, "voice.restart_failed type=" + error.GetType().Name);
          }
        }
      } finally { Log(app, "watch.stopped"); }
    }
  }
}
