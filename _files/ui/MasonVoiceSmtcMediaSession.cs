using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Foundation;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Mason.Common {
  internal sealed class VoiceSmtcMediaSession : IDisposable {
    private readonly int selectedKey;
    private readonly bool captureAll;
    private readonly Action<int> buttonHandler;
    private readonly Action<string> diagnostic;
    private readonly object buttonGate = new object();
    private Windows.Media.Playback.MediaPlayer player;
    private SystemMediaTransportControls controls;
    private Action removeButtonHandler;
    private string silencePath;
    private int lastButtonKey, lastButtonTick;
    private bool hasLastButton;

    internal VoiceSmtcMediaSession(int selectedKey, Action<int> buttonHandler, Action<string> diagnostic = null) {
      if (!VoiceOptions.IsSmtcShortcutKey(selectedKey)) throw new ArgumentException("所选按键不是受支持的媒体键。", "selectedKey");
      this.selectedKey = selectedKey;
      this.buttonHandler = buttonHandler;
      this.diagnostic = diagnostic;
    }

    internal VoiceSmtcMediaSession(Action<int> buttonHandler, Action<string> diagnostic = null) {
      captureAll = true;
      this.buttonHandler = buttonHandler;
      this.diagnostic = diagnostic;
    }

    internal bool IsActive { get; private set; }

    internal void Start() {
      if (IsActive) return;
      try {
        silencePath = Path.Combine(Path.GetTempPath(), "Mason-MediaShortcut-" + Guid.NewGuid().ToString("N") + ".wav");
        WriteSilence(silencePath);

        player = new Windows.Media.Playback.MediaPlayer();
        player.CommandManager.IsEnabled = false;
        player.IsLoopingEnabled = true;
        player.Volume = 0;
        player.Source = MediaSource.CreateFromUri(new Uri(silencePath, UriKind.Absolute));
        controls = player.SystemMediaTransportControls;
        if (controls == null) throw new InvalidOperationException("Windows 未提供媒体控制会话。");

        controls.IsEnabled = true;
        controls.IsPlayEnabled = captureAll || selectedKey == 0xb3;
        controls.IsPauseEnabled = captureAll || selectedKey == 0xb3;
        controls.IsStopEnabled = captureAll || selectedKey == 0xb2;
        controls.IsNextEnabled = captureAll || selectedKey == 0xb0;
        controls.IsPreviousEnabled = captureAll || selectedKey == 0xb1;
        controls.DisplayUpdater.Type = MediaPlaybackType.Music;
        controls.DisplayUpdater.MusicProperties.Title = "Mason 语音快捷键";
        controls.DisplayUpdater.MusicProperties.Artist = "媒体键接收";
        controls.DisplayUpdater.Update();

        var handler = new TypedEventHandler<SystemMediaTransportControls, SystemMediaTransportControlsButtonPressedEventArgs>(OnButtonPressed);
        removeButtonHandler = SubscribeWinRtEvent(controls, "ButtonPressed", handler);
        player.Play();
        controls.PlaybackStatus = MediaPlaybackStatus.Playing;
        IsActive = true;
      } catch {
        Dispose();
        throw;
      }
    }

    // The command manager is disabled, so acknowledge a play/pause toggle
    // ourselves. Keep the existing event subscription through the HFP switch.
    internal void SetListening(bool listening, bool refresh = false) {
      if (!IsActive || captureAll || selectedKey != 0xb3 || controls == null || player == null) return;
      try {
        var status = listening ? MediaPlaybackStatus.Paused : MediaPlaybackStatus.Playing;
        if (listening) {
          if (player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) player.Pause();
        } else player.Play();
        if (refresh) {
          controls.IsEnabled = true;
          controls.IsPlayEnabled = true;
          controls.IsPauseEnabled = true;
          controls.DisplayUpdater.Update();
        }
        controls.PlaybackStatus = status;
        WriteDiagnostic("state=" + status + " refreshed=" + refresh.ToString());
      } catch (Exception error) {
        WriteDiagnostic("state_failed type=" + error.GetType().Name);
      }
    }

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args) {
      int key = KeyForButton(args.Button);
      bool matches = key != 0 && (captureAll || key == selectedKey);
      WriteDiagnostic("button=" + args.Button.ToString() + " key=0x" + key.ToString("X2") + " matches=" + matches.ToString());
      if (!matches) return;
      int now = Environment.TickCount;
      bool duplicate;
      uint elapsed = 0;
      lock (buttonGate) {
        elapsed = hasLastButton && lastButtonKey == key ? unchecked((uint)(now - lastButtonTick)) : 0;
        duplicate = hasLastButton && lastButtonKey == key && elapsed < 90;
        if (!duplicate) {
          lastButtonKey = key;
          lastButtonTick = now;
          hasLastButton = true;
        }
      }
      WriteDiagnostic("button_dispatch key=0x" + key.ToString("X2") + " since_previous_ms=" + elapsed.ToString() + " duplicate=" + duplicate.ToString());
      if (duplicate) return;
      Action<int> callback = buttonHandler;
      if (callback != null) {
        try { callback(key); } catch { }
      }
    }

    private void WriteDiagnostic(string message) {
      if (diagnostic != null) {
        try { diagnostic(message); } catch { }
      }
    }

    private static int KeyForButton(SystemMediaTransportControlsButton button) {
      switch (button) {
        case SystemMediaTransportControlsButton.Play:
        case SystemMediaTransportControlsButton.Pause:
          return 0xb3;
        case SystemMediaTransportControlsButton.Stop:
          return 0xb2;
        case SystemMediaTransportControlsButton.Next:
          return 0xb0;
        case SystemMediaTransportControlsButton.Previous:
          return 0xb1;
        default:
          return 0;
      }
    }

    private static Action SubscribeWinRtEvent<TSender, TArgs>(object target, string eventName, TypedEventHandler<TSender, TArgs> handler) {
      Type targetType = target.GetType();
      MethodInfo addMethod = targetType.GetMethod("add_" + eventName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
      MethodInfo removeMethod = targetType.GetMethod("remove_" + eventName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
      if (addMethod == null || removeMethod == null) throw new MissingMethodException(targetType.FullName, eventName);
      Func<TypedEventHandler<TSender, TArgs>, EventRegistrationToken> add = delegate(TypedEventHandler<TSender, TArgs> value) {
        return (EventRegistrationToken)addMethod.Invoke(target, new object[] { value });
      };
      Action<EventRegistrationToken> remove = delegate(EventRegistrationToken token) {
        removeMethod.Invoke(target, new object[] { token });
      };
      WindowsRuntimeMarshal.AddEventHandler<TypedEventHandler<TSender, TArgs>>(add, remove, handler);
      return delegate { WindowsRuntimeMarshal.RemoveEventHandler<TypedEventHandler<TSender, TArgs>>(remove, handler); };
    }

    private static void WriteSilence(string path) {
      const int sampleRate = 8000;
      const int channels = 1;
      const int bitsPerSample = 16;
      const int seconds = 2;
      int dataLength = sampleRate * seconds * channels * (bitsPerSample / 8);
      using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
      using (var writer = new BinaryWriter(stream, Encoding.ASCII)) {
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataLength);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * (bitsPerSample / 8));
        writer.Write((short)(channels * (bitsPerSample / 8)));
        writer.Write((short)bitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataLength);
        writer.Write(new byte[dataLength]);
      }
    }

    public void Dispose() {
      IsActive = false;
      if (removeButtonHandler != null) {
        try { removeButtonHandler(); } catch { }
        removeButtonHandler = null;
      }
      if (controls != null) {
        try {
          controls.PlaybackStatus = MediaPlaybackStatus.Stopped;
          controls.IsEnabled = false;
          controls.IsPlayEnabled = false;
          controls.IsPauseEnabled = false;
          controls.IsStopEnabled = false;
          controls.IsNextEnabled = false;
          controls.IsPreviousEnabled = false;
        } catch { }
        controls = null;
      }
      if (player != null) {
        try { player.Pause(); } catch { }
        try { player.Source = null; } catch { }
        try { player.Dispose(); } catch { }
        player = null;
      }
      if (!String.IsNullOrEmpty(silencePath)) {
        try { File.Delete(silencePath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        silencePath = null;
      }
    }
  }
}
