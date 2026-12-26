using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Windows.Foundation;
using Mason.Common;
using Windows.Media.Control;

namespace Mason.VoiceProbe {
  internal static class Program {
    [STAThread]
    private static void Main() {
      var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
      app.Run(new ProbeWindow());
    }
  }

  internal sealed class ProbeWindow : Window {
    private readonly TextBox output;
    private readonly string logPath;
    private readonly object logLock = new object();
    private readonly HashSet<GlobalSystemMediaTransportControlsSession> mediaSessions = new HashSet<GlobalSystemMediaTransportControlsSession>();
    private readonly List<Action> mediaEventUnsubscribers = new List<Action>();
    private readonly List<AudioEndpointVolumeMonitor> volumeMonitors = new List<AudioEndpointVolumeMonitor>();
    private VoiceKeyboardHook keyboard;
    private HwndSource source;
    private GlobalSystemMediaTransportControlsSessionManager mediaSessionManager;

    internal ProbeWindow() {
      Title = "Mason · 耳机按键探测";
      Width = 680;
      Height = 440;
      MinWidth = 560;
      MinHeight = 340;
      WindowStartupLocation = WindowStartupLocation.CenterScreen;
      Background = new SolidColorBrush(Color.FromRgb(0xF2, 0xF3, 0xF5));
      logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "earphone-events.log");

      var root = new Grid { Margin = new Thickness(20) };
      root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
      root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

      var heading = new TextBlock {
        Text = "耳机按键探测", FontSize = 21, FontWeight = FontWeights.SemiBold,
        Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x27, 0x2B))
      };
      root.Children.Add(heading);

      var instructions = new TextBlock {
        Text = "播放控制请先在播放器开始播放，再单击或双击耳机按键；长按音量键时观察音量变化。关闭窗口会停止探测。",
        FontSize = 13, Margin = new Thickness(0, 8, 0, 12), TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Color.FromRgb(0x68, 0x6D, 0x73))
      };
      Grid.SetRow(instructions, 1);
      root.Children.Add(instructions);

      output = new TextBox {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        FontFamily = new FontFamily("Consolas"), FontSize = 12,
        Padding = new Thickness(12), Background = Brushes.White,
        Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x27, 0x2B)),
        BorderBrush = new SolidColorBrush(Color.FromRgb(0xD4, 0xD8, 0xDD))
      };
      Grid.SetRow(output, 2);
      root.Children.Add(output);

      var footer = new TextBlock {
        Text = "此探测器只观察、不占用媒体按键。事件记录：earphone-events.log",
        FontSize = 11, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Color.FromRgb(0x86, 0x8B, 0x91))
      };
      Grid.SetRow(footer, 3);
      root.Children.Add(footer);
      Content = root;

      SourceInitialized += OnSourceInitialized;
      Loaded += OnLoaded;
      Closed += OnClosed;
    }

    private void OnSourceInitialized(object sender, EventArgs args) {
      source = PresentationSource.FromVisual(this) as HwndSource;
      if (source != null) source.AddHook(WindowMessage);
    }

    private void OnLoaded(object sender, RoutedEventArgs args) {
      Write("探测开始。此版本不会拦截媒体按键。");
      keyboard = new VoiceKeyboardHook(null, delegate(int key) {
        Write("媒体键映射：" + VoiceOptions.KeyName(key) + " (0x" + key.ToString("X") + ")");
      }, 0, false, Write, false, 0);
      StartMediaSessionMonitor();
      StartVolumeMonitor();
    }

    private async void StartMediaSessionMonitor() {
      try {
        mediaSessionManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        SubscribeWinRtEvent(mediaSessionManager, "SessionsChanged", new TypedEventHandler<GlobalSystemMediaTransportControlsSessionManager, SessionsChangedEventArgs>(OnSessionsChanged));
        SubscribeWinRtEvent(mediaSessionManager, "CurrentSessionChanged", new TypedEventHandler<GlobalSystemMediaTransportControlsSessionManager, CurrentSessionChangedEventArgs>(OnCurrentSessionChanged));
        RefreshMediaSessions("探测启动");
      } catch (Exception error) {
        Write("系统媒体会话监听不可用：" + error.GetType().Name + "，" + error.Message);
      }
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args) {
      Dispatcher.BeginInvoke(new Action(delegate { RefreshMediaSessions("媒体会话列表变化"); }));
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) {
      Dispatcher.BeginInvoke(new Action(delegate { RefreshMediaSessions("当前媒体会话变化"); }));
    }

    private void RefreshMediaSessions(string reason) {
      if (mediaSessionManager == null) return;
      try {
        var sessions = mediaSessionManager.GetSessions();
        Write(reason + "：Windows 媒体会话 " + sessions.Count.ToString() + " 个");
        foreach (GlobalSystemMediaTransportControlsSession session in sessions) {
          if (mediaSessions.Add(session)) {
            SubscribeWinRtEvent(session, "PlaybackInfoChanged", new TypedEventHandler<GlobalSystemMediaTransportControlsSession, PlaybackInfoChangedEventArgs>(OnPlaybackInfoChanged));
            SubscribeWinRtEvent(session, "MediaPropertiesChanged", new TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs>(OnMediaPropertiesChanged));
          }
          Write(FormatSession("会话状态", session));
        }
      } catch (Exception error) {
        Write("读取 Windows 媒体会话失败：" + error.GetType().Name);
      }
    }

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession session, PlaybackInfoChangedEventArgs args) {
      Write(FormatSession("播放状态改变", session));
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession session, MediaPropertiesChangedEventArgs args) {
      Write("曲目或媒体信息改变：" + session.SourceAppUserModelId);
    }

    private static string FormatSession(string label, GlobalSystemMediaTransportControlsSession session) {
      try {
        var info = session.GetPlaybackInfo();
        return label + "：" + session.SourceAppUserModelId + " | " + (info == null ? "未知" : info.PlaybackStatus.ToString());
      } catch (Exception error) {
        return label + "：" + session.SourceAppUserModelId + " | 读取失败 " + error.GetType().Name;
      }
    }

    private void SubscribeWinRtEvent<TSender, TArgs>(object target, string eventName, TypedEventHandler<TSender, TArgs> handler) {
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
      mediaEventUnsubscribers.Add(delegate { WindowsRuntimeMarshal.RemoveEventHandler<TypedEventHandler<TSender, TArgs>>(remove, handler); });
    }

    private void StartVolumeMonitor() {
      try {
        volumeMonitors.AddRange(AudioEndpointVolumeMonitor.ObserveActiveRenderEndpoints(Write));
        if (volumeMonitors.Count == 0) Write("没有可监听的活动输出音量端点。");
      } catch (Exception error) {
        Write("输出音量监听不可用：" + error.GetType().Name + "，" + error.Message);
      }
    }

    private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled) {
      if (message != 0x0319) return IntPtr.Zero;
      long packed = lParam.ToInt64();
      int command = (int)((packed >> 16) & 0x07ff);
      if (command == 0) command = (int)(packed & 0x07ff);
      int key = VoiceKeyboardHook.MediaKeyFromAppCommand(command);
      Write("窗口 WM_APPCOMMAND：命令 " + command.ToString() + ", lParam=0x" + packed.ToString("X") +
        (key == 0 ? "" : ", 映射为 " + VoiceOptions.KeyName(key)));
      if (key != 0) {
        handled = true;
        return IntPtr.Zero;
      }
      return IntPtr.Zero;
    }

    private void Write(string message) {
      if (!Dispatcher.CheckAccess()) {
        Dispatcher.BeginInvoke(new Action(delegate { Write(message); }));
        return;
      }
      string line = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message;
      output.AppendText(line + Environment.NewLine);
      output.ScrollToEnd();
      try {
        lock (logLock) File.AppendAllText(logPath, line + Environment.NewLine, new UTF8Encoding(false));
      } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void OnClosed(object sender, EventArgs args) {
      if (mediaSessionManager != null) {
        foreach (Action unsubscribe in mediaEventUnsubscribers) try { unsubscribe(); } catch { }
        mediaEventUnsubscribers.Clear();
        mediaSessions.Clear();
        mediaSessionManager = null;
      }
      foreach (AudioEndpointVolumeMonitor monitor in volumeMonitors) monitor.Dispose();
      volumeMonitors.Clear();
      if (keyboard != null) {
        keyboard.Dispose();
        keyboard = null;
      }
      if (source != null) {
        source.RemoveHook(WindowMessage);
        source = null;
      }
    }
  }

  internal sealed class AudioEndpointVolumeMonitor : IDisposable {
    private const uint ActiveDevice = 1;
    private const int ClsContextAll = 23;
    private static readonly Guid AudioEndpointVolumeId = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
    private readonly string deviceId;
    private IAudioEndpointVolume endpointVolume;
    private EndpointVolumeCallback callback;

    private AudioEndpointVolumeMonitor(string id, IAudioEndpointVolume volume, EndpointVolumeCallback notify) {
      deviceId = id;
      endpointVolume = volume;
      callback = notify;
    }

    internal static List<AudioEndpointVolumeMonitor> ObserveActiveRenderEndpoints(Action<string> write) {
      var monitors = new List<AudioEndpointVolumeMonitor>();
      IMMDeviceEnumerator enumerator = null;
      IMMDeviceCollection devices = null;
      try {
        enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        int result = enumerator.EnumAudioEndpoints(AudioDataFlow.Render, ActiveDevice, out devices);
        if (result < 0) Marshal.ThrowExceptionForHR(result);
        uint count;
        result = devices.GetCount(out count);
        if (result < 0) Marshal.ThrowExceptionForHR(result);
        write("活动输出音量端点：" + count.ToString());
        for (uint index = 0; index < count; index++) {
          IMMDevice device = null;
          IAudioEndpointVolume endpoint = null;
          EndpointVolumeCallback notify = null;
          string id = "未知设备";
          try {
            result = devices.Item(index, out device);
            if (result < 0 || device == null) continue;
            IntPtr idPointer = IntPtr.Zero;
            try {
              result = device.GetId(out idPointer);
              if (result >= 0 && idPointer != IntPtr.Zero) id = Marshal.PtrToStringUni(idPointer);
            } finally {
              if (idPointer != IntPtr.Zero) Marshal.FreeCoTaskMem(idPointer);
            }

            object endpointObject;
            Guid interfaceId = AudioEndpointVolumeId;
            result = device.Activate(ref interfaceId, ClsContextAll, IntPtr.Zero, out endpointObject);
            if (result < 0) {
              write("无法监听输出音量，HRESULT=0x" + result.ToString("X8") + "，设备 " + id);
              continue;
            }
            endpoint = endpointObject as IAudioEndpointVolume;
            if (endpoint == null) {
              write("输出设备不支持端点音量通知：" + id);
              continue;
            }
            notify = new EndpointVolumeCallback(id, write);
            result = endpoint.RegisterControlChangeNotify(notify);
            if (result < 0) {
              write("注册输出音量通知失败，HRESULT=0x" + result.ToString("X8") + "，设备 " + id);
              continue;
            }
            float level;
            string initial = endpoint.GetMasterVolumeLevelScalar(out level) >= 0 ? (level * 100.0f).ToString("0") + "%" : "未知";
            write("已监听输出音量，当前 " + initial + "，设备 " + id);
            monitors.Add(new AudioEndpointVolumeMonitor(id, endpoint, notify));
            endpoint = null;
            notify = null;
          } catch (Exception error) {
            write("输出端点初始化失败：" + error.GetType().Name + "，设备 " + id);
          } finally {
            if (endpoint != null && Marshal.IsComObject(endpoint)) Marshal.ReleaseComObject(endpoint);
            if (device != null && Marshal.IsComObject(device)) Marshal.ReleaseComObject(device);
          }
        }
      } finally {
        if (devices != null && Marshal.IsComObject(devices)) Marshal.ReleaseComObject(devices);
        if (enumerator != null && Marshal.IsComObject(enumerator)) Marshal.ReleaseComObject(enumerator);
      }
      return monitors;
    }

    public void Dispose() {
      if (endpointVolume != null) {
        try { if (callback != null) endpointVolume.UnregisterControlChangeNotify(callback); } catch { }
        if (Marshal.IsComObject(endpointVolume)) Marshal.ReleaseComObject(endpointVolume);
        endpointVolume = null;
      }
      callback = null;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    private enum AudioDataFlow { Render = 0, Capture = 1, All = 2 }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator {
      [PreserveSig] int EnumAudioEndpoints(AudioDataFlow flow, uint stateMask, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection {
      [PreserveSig] int GetCount(out uint count);
      [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice {
      [PreserveSig] int Activate(ref Guid interfaceId, int classContext, IntPtr activationParameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
      [PreserveSig] int OpenPropertyStore(int storageMode, out IntPtr properties);
      [PreserveSig] int GetId(out IntPtr id);
      [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume {
      [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback callback);
      [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback callback);
      [PreserveSig] int GetChannelCount(out uint channelCount);
      [PreserveSig] int SetMasterVolumeLevel(float level, IntPtr eventContext);
      [PreserveSig] int SetMasterVolumeLevelScalar(float level, IntPtr eventContext);
      [PreserveSig] int GetMasterVolumeLevel(out float level);
      [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
    }

    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolumeCallback {
      [PreserveSig] int OnNotify(IntPtr notificationData);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioVolumeNotificationData {
      internal Guid EventContext;
      [MarshalAs(UnmanagedType.Bool)] internal bool Muted;
      internal float MasterVolume;
      internal uint ChannelCount;
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class EndpointVolumeCallback : IAudioEndpointVolumeCallback {
      private readonly string id;
      private readonly Action<string> write;
      internal EndpointVolumeCallback(string endpointId, Action<string> log) { id = endpointId; write = log; }
      public int OnNotify(IntPtr notificationData) {
        try {
          if (notificationData != IntPtr.Zero) {
            var value = (AudioVolumeNotificationData)Marshal.PtrToStructure(notificationData, typeof(AudioVolumeNotificationData));
            write("输出音量变化：" + (value.MasterVolume * 100.0f).ToString("0") + "%，静音=" + (value.Muted ? "是" : "否") + "，设备 " + id);
          }
        } catch { }
        return 0;
      }
    }
  }
}
