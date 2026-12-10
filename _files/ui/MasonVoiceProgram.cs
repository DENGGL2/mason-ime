using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Mason.Common;

[assembly: AssemblyTitle("麻绳输入法 · 语音输入")]
[assembly: AssemblyProduct("Mason")]
[assembly: AssemblyVersion("2.5.0.0")]
[assembly: AssemblyFileVersion("2.5.0.0")]

namespace Mason.Voice {
  internal static class VoiceProgram {
    [STAThread]
    internal static int Main(string[] args) {
      if (args.Length != 1 || !Directory.Exists(args[0])) return 1;
      string directory = Path.GetFullPath(args[0]);
      string name = VoiceOptions.InstanceName(directory);
      using (var instance = new Mutex(false, name)) {
        try {
          if (!instance.WaitOne(1600)) return 0;
        } catch (AbandonedMutexException) { }
        try {
          string modelDirectory = VoiceOptions.FindModelDirectory(directory);
          if (!VoiceOptions.Read(directory).Enabled || modelDirectory == null || !Environment.Is64BitProcess) return 0;
          using (var stop = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-Stop")) {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var notice = new VoiceNotice(directory);
            try {
              using (var host = new VoiceHost(directory, stop, app.Shutdown, notice, modelDirectory)) return app.Run();
            } finally { notice.Release(); }
          }
        } finally { instance.ReleaseMutex(); }
      }
    }
  }

  internal sealed class VoiceHost : IDisposable {
    private const int HotkeyId = 1;
    private readonly string directory;
    private readonly EventWaitHandle stop;
    private readonly Action shutdown;
    private readonly HwndSource messages;
    private readonly VoiceNotice notice;
    private readonly Task<OnlineMandarinModel> onlineModel;
    private readonly DispatcherTimer preferences = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer recording = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
    private VoiceOptions options;
    private bool registered;
    private Session active;

    private sealed class Session {
      internal readonly VoiceTarget Target;
      internal readonly VoiceCapture Capture;
      internal readonly StreamingVoiceSession Streaming;
      internal readonly CancellationTokenSource Cancel = new CancellationTokenSource();
      internal readonly Stopwatch Started = Stopwatch.StartNew();
      internal bool Finishing;
      internal Session(VoiceTarget target, Task<OnlineMandarinModel> model) {
        Target = target;
        if (model != null) Streaming = new StreamingVoiceSession(model, Cancel.Token);
        Capture = new VoiceCapture(Streaming == null ? null : (Action<byte[], int>)Streaming.Push);
      }
    }

    internal VoiceHost(string directory, EventWaitHandle stop, Action shutdown, VoiceNotice notice, string modelDirectory) {
      this.directory = directory;
      this.stop = stop;
      this.shutdown = shutdown;
      this.notice = notice;
      onlineModel = OnlineMandarinModel.BeginLoad(modelDirectory);
      messages = new HwndSource(new HwndSourceParameters("Mason Voice Shortcut") {
        WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080, Width = 0, Height = 0
      });
      messages.AddHook(WindowMessage);
      preferences.Tick += delegate { Reload(); };
      recording.Tick += delegate { TickRecording(); };
      Reload();
      preferences.Start();
    }

    private void ShowNotice(string text, bool temporary, bool listening = false) {
      if (text == null) notice.Dismiss();
      else notice.ShowText(text, temporary, active == null ? null : active.Target, listening);
    }

    private void Reload() {
      if (stop.WaitOne(0)) {
        shutdown();
        return;
      }
      var current = VoiceOptions.Read(directory);
      if (!current.Enabled) {
        shutdown();
        return;
      }
      if (notice.IsVisible) notice.RefreshTheme();
      if (VoiceOptions.ShortcutBeingEdited(directory)) {
        if (options != null) Cancel(null);
        if (registered) VoiceOptions.UnregisterHotKey(messages.Handle, HotkeyId);
        registered = false;
        options = null;
        return;
      }
      if (current.SameShortcut(options) && current.Trigger == options.Trigger) return;
      Cancel(null);
      if (!current.SameShortcut(options)) {
        if (registered) VoiceOptions.UnregisterHotKey(messages.Handle, HotkeyId);
        registered = VoiceOptions.RegisterHotKey(messages.Handle, HotkeyId, current.Modifiers | VoiceOptions.NoRepeat, (uint)current.Key);
        if (!registered) ShowNotice(current.Shortcut + " 无法注册，请在 Mason 设置中更换快捷键。", true);
      }
      options = current;
    }

    private IntPtr WindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled) {
      if (message == 0x312 && wParam.ToInt32() == HotkeyId) {
        handled = true;
        messages.Dispatcher.BeginInvoke(new Action(PressShortcut));
      }
      return IntPtr.Zero;
    }

    private void PressShortcut() {
      if (!registered || VoiceOptions.ShortcutBeingEdited(directory) || (active != null && active.Finishing)) return;
      var action = options.ActionFor(active != null, true, options.Trigger == VoiceTrigger.Hold && options.IsDown());
      if (action == VoiceShortcutAction.Stop) { Finish(); return; }
      if (action != VoiceShortcutAction.Start) return;
      var target = VoiceTarget.Capture();
      if (target == null) {
        ShowNotice("请点进可编辑的输入框，再使用语音输入。", true);
        return;
      }
      var model = onlineModel;
      if (model != null && model.IsCompleted && model.Result == null) model = null;
      if (model == null && !MandarinSpeech.IsInstalled()) {
        ShowNotice("请先在 Windows 中安装普通话语音识别组件。", true);
        return;
      }
      active = new Session(target, model);
      active.Capture.Start();
      ShowNotice("正在打开麦克风…", false);
      recording.Start();
      AnnounceRecording(active);
      Complete(active);
    }

    private async void AnnounceRecording(Session session) {
      if (await session.Capture.Ready && active == session && !session.Finishing)
        ShowNotice("正在听写", false, listening: true);
    }

    private void TickRecording() {
      if (active == null) return;
      if (!active.Target.IsFocused()) {
        Cancel("输入位置已变化，本次听写已取消。");
        return;
      }
      if (!active.Finishing && (active.Started.Elapsed.TotalSeconds >= VoiceCapture.MaximumSeconds ||
          options.ActionFor(true, false, options.IsDown()) == VoiceShortcutAction.Stop)) Finish();
    }

    private void Finish() {
      active.Finishing = true;
      active.Capture.Stop();
      ShowNotice("正在识别…", false);
    }

    private async void Complete(Session session) {
      try {
        byte[] audio;
        try { audio = await session.Capture.Audio; }
        catch (Exception error) {
          if (active == session) ShowNotice("无法使用麦克风。 " + error.Message, true);
          return;
        }
        if (session.Streaming != null) session.Streaming.FinishInput();
        if (active != session) return;
        if (!session.Finishing) {
          ShowNotice("麦克风录音已中断。", true);
          return;
        }
        if (audio.Length < VoiceCapture.MinimumBytes) {
          ShowNotice("录音太短，请再说一次。", true);
          return;
        }
        int peak = session.Capture.PeakSample;
        if (peak < VoiceCapture.MinimumSignalPeak) {
          ShowNotice(VoiceCapture.HasInputDevice
            ? "几乎没录到声音。请检查 Windows 的输入设备和麦克风是否静音。"
            : "麦克风已断开。请重新连接后再试。", true);
          return;
        }
        string text = session.Streaming == null ? null : await session.Streaming.Text;
        if (text == null && active == session) {
          if (!MandarinSpeech.IsInstalled()) {
            ShowNotice("离线语音模型未能启动，Windows 普通话识别组件也未安装。", true);
            return;
          }
          VoiceCapture.NormalizeQuietAudio(audio, peak);
          text = await MandarinSpeech.Recognize(audio, session.Cancel.Token);
        } else if (active == session && peak < VoiceCapture.QuietSignalPeak && String.IsNullOrWhiteSpace(text)) {
          var model = await onlineModel;
          text = await model.RetryQuietAudio(audio, peak, session.Cancel.Token);
        }
        if (active != session) return;
        if (String.IsNullOrWhiteSpace(text)) {
          string reason;
          if (!VoiceCapture.HasInputDevice) reason = "麦克风已断开。请重新连接后再试。";
          else if (peak < VoiceCapture.QuietSignalPeak)
            reason = String.Format("麦克风录音信号很弱（峰值 {0:0.0}%）。请检查 Windows 的输入设备和麦克风音量。", peak * (100.0 / 32768));
          else reason = "已录到声音，没识别出普通话。请等到“正在听写”再开口。";
          ShowNotice(reason, true);
          return;
        }
        var wait = Stopwatch.StartNew();
        while (VoiceOptions.ModifierDown && wait.ElapsedMilliseconds < 1500) await Task.Delay(25, session.Cancel.Token);
        if (active != session) return;
        if (VoiceOptions.ModifierDown) ShowNotice("请松开快捷键后重试。", true);
        else if (session.Target.Write(text)) ShowNotice("已输入", true);
        else ShowNotice("原输入框已变化或暂时无法写入。", true);
      } catch (OperationCanceledException) { }
        catch (Exception) { if (active == session) ShowNotice("语音识别未完成，请重试。", true); }
      finally {
        if (active == session) {
          active = null;
          recording.Stop();
        }
        ReleaseSession(session);
      }
    }

    private static async void ReleaseSession(Session session) {
      session.Cancel.Cancel();
      try {
        if (session.Streaming != null) await session.Streaming.Text.ConfigureAwait(false);
      } catch (OperationCanceledException) { }
        catch (Exception error) { Trace.TraceWarning("Could not release the voice session: {0}", error.Message); }
      finally {
        if (session.Streaming != null) session.Streaming.Dispose();
        session.Cancel.Dispose();
      }
    }

    private void Cancel(string message) {
      var session = active;
      active = null;
      recording.Stop();
      if (session != null) {
        session.Cancel.Cancel();
        session.Capture.Stop();
      }
      ShowNotice(message, message != null);
    }

    public void Dispose() {
      preferences.Stop();
      Cancel(null);
      if (registered) VoiceOptions.UnregisterHotKey(messages.Handle, HotkeyId);
      messages.Dispose();
    }
  }

}
