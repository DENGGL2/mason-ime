using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Foundation;
using Windows.Media;
using Windows.Media.Control;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Mason.VoiceSmtcShortcutProof {
  internal static class Program {
    [STAThread]
    private static void Main() {
      var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
      app.Run(new ProofWindow());
    }
  }

  internal sealed class ProofWindow : Window {
    private readonly string logPath;
    private readonly object logLock = new object();
    private readonly TextBox output;
    private readonly Button captureButton;
    private readonly Button releaseButton;
    private DispatcherTimer sessionTimer;
    private GlobalSystemMediaTransportControlsSessionManager sessions;
    private Windows.Media.Playback.MediaPlayer mediaPlayer;
    private SystemMediaTransportControls mediaControls;
    private Action removeButtonHandler;
    private string lastCurrentSession;

    internal ProofWindow() {
      Title = "Mason · 蓝牙媒体键验证";
      Width = 760;
      Height = 520;
      MinWidth = 620;
      MinHeight = 420;
      Topmost = true;
      WindowStartupLocation = WindowStartupLocation.CenterScreen;
      Background = new SolidColorBrush(Color.FromRgb(0xF1, 0xF2, 0xF4));
      logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "smtc-capture-events.log");

      var root = new Grid { Margin = new Thickness(20) };
      root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
      root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

      var heading = new TextBlock {
        Text = "蓝牙耳机媒体键验证", FontSize = 21, FontWeight = FontWeights.SemiBold,
        Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x27, 0x2B))
      };
      root.Children.Add(heading);

      var instructions = new TextBlock {
        Text = "页面会先打开 Edge 静音对照音轨。点击“开始接管”后，Mason 会临时成为媒体键目标；按耳机播放/暂停、上一首/下一首，日志应显示 Mason 收到的按钮。点击“停止并恢复”后，媒体键应重新控制 Edge。",
        FontSize = 13, Margin = new Thickness(0, 8, 0, 12), TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Color.FromRgb(0x68, 0x6D, 0x73))
      };
      Grid.SetRow(instructions, 1);
      root.Children.Add(instructions);

      var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
      captureButton = new Button {
        Content = "开始接管媒体键", Padding = new Thickness(16, 9, 16, 9),
        Background = new SolidColorBrush(Color.FromRgb(0x34, 0x39, 0x40)), Foreground = Brushes.White,
        BorderThickness = new Thickness(0), Cursor = System.Windows.Input.Cursors.Hand
      };
      captureButton.Click += OnCaptureClick;
      actions.Children.Add(captureButton);

      releaseButton = new Button {
        Content = "停止并恢复", Padding = new Thickness(16, 9, 16, 9), Margin = new Thickness(10, 0, 0, 0),
        Background = new SolidColorBrush(Color.FromRgb(0xE2, 0xE4, 0xE7)), Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0x39, 0x40)),
        BorderThickness = new Thickness(0), Cursor = System.Windows.Input.Cursors.Hand, IsEnabled = false
      };
      releaseButton.Click += OnReleaseClick;
      actions.Children.Add(releaseButton);
      Grid.SetRow(actions, 2);
      root.Children.Add(actions);

      output = new TextBox {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        FontFamily = new FontFamily("Consolas"), FontSize = 12,
        Padding = new Thickness(12), Background = Brushes.White,
        Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x27, 0x2B)),
        BorderBrush = new SolidColorBrush(Color.FromRgb(0xD4, 0xD8, 0xDD))
      };
      Grid.SetRow(output, 3);
      root.Children.Add(output);

      var footer = new TextBlock {
        Text = "测试音轨无声。关闭本窗口会停止 Mason 测试会话并关闭 Edge 对照页。记录文件：smtc-capture-events.log",
        FontSize = 11, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Color.FromRgb(0x86, 0x8B, 0x91))
      };
      Grid.SetRow(footer, 4);
      root.Children.Add(footer);
      Content = root;

      Loaded += OnLoaded;
      Closed += OnClosed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs args) {
      Write("接管/恢复验证开始。测试会话只播放静音文件。");
      try {
        sessions = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        sessionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        sessionTimer.Tick += OnSessionTimer;
        sessionTimer.Start();
        RefreshCurrentSession();
      } catch (Exception error) {
        Write("Windows 媒体会话观察不可用：" + error.GetType().Name + "，" + error.Message);
      }
      LaunchEdgeBaseline();
    }

    private void LaunchEdgeBaseline() {
      string page = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bluetooth-button-test.html");
      if (!File.Exists(page)) {
        Write("Edge 对照页不存在：" + page);
        return;
      }
      string edge = FindEdge();
      if (String.IsNullOrEmpty(edge)) {
        Write("没有找到 Microsoft Edge；请先手动打开对照页：" + page);
        return;
      }
      string profile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "edge-baseline-profile");
      string uri = new Uri(page, UriKind.Absolute).AbsoluteUri;
      var start = new ProcessStartInfo {
        FileName = edge,
        Arguments = "--app=\"" + uri + "\" --autoplay-policy=no-user-gesture-required --no-first-run --user-data-dir=\"" + profile + "\"",
        UseShellExecute = false,
        WorkingDirectory = Path.GetDirectoryName(edge)
      };
      try {
        Process.Start(start);
        Write("已打开 Edge 静音对照媒体会话；请等日志显示 msedge.exe | Playing。");
      } catch (Exception error) {
        Write("启动 Edge 对照页失败：" + error.GetType().Name + "，" + error.Message);
      }
    }

    private static string FindEdge() {
      string[] roots = new string[] {
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
      };
      foreach (string root in roots) {
        string candidate = Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe");
        if (File.Exists(candidate)) return candidate;
      }
      return null;
    }

    private void OnSessionTimer(object sender, EventArgs args) { RefreshCurrentSession(); }

    private void RefreshCurrentSession() {
      if (sessions == null) return;
      try {
        var current = sessions.GetCurrentSession();
        string value;
        if (current == null) value = "无当前媒体会话";
        else {
          var info = current.GetPlaybackInfo();
          value = current.SourceAppUserModelId + " | " + (info == null ? "未知" : info.PlaybackStatus.ToString());
        }
        if (!String.Equals(value, lastCurrentSession, StringComparison.Ordinal)) {
          lastCurrentSession = value;
          Write("Windows 当前媒体目标：" + value);
        }
      } catch (Exception error) {
        Write("读取当前媒体目标失败：" + error.GetType().Name);
      }
    }

    private void OnCaptureClick(object sender, RoutedEventArgs args) {
      if (mediaPlayer != null) return;
      string wav = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "silent-media-test.wav");
      if (!File.Exists(wav)) {
        Write("静音测试音轨不存在：" + wav);
        return;
      }

      Windows.Media.Playback.MediaPlayer newPlayer = null;
      try {
        newPlayer = new Windows.Media.Playback.MediaPlayer();
        newPlayer.CommandManager.IsEnabled = false;
        newPlayer.IsLoopingEnabled = true;
        newPlayer.Source = MediaSource.CreateFromUri(new Uri(wav, UriKind.Absolute));
        SystemMediaTransportControls controls = newPlayer.SystemMediaTransportControls;
        controls.IsEnabled = true;
        controls.IsPlayEnabled = true;
        controls.IsPauseEnabled = true;
        controls.IsNextEnabled = true;
        controls.IsPreviousEnabled = true;
        controls.DisplayUpdater.Type = MediaPlaybackType.Music;
        controls.DisplayUpdater.MusicProperties.Title = "Mason 耳机按键验证";
        controls.DisplayUpdater.MusicProperties.Artist = "静音测试音轨";
        controls.DisplayUpdater.Update();

        var handler = new TypedEventHandler<SystemMediaTransportControls, SystemMediaTransportControlsButtonPressedEventArgs>(OnMediaButtonPressed);
        Action unsubscribe = SubscribeWinRtEvent(controls, "ButtonPressed", handler);
        mediaPlayer = newPlayer;
        mediaControls = controls;
        removeButtonHandler = unsubscribe;
        newPlayer.Play();
        controls.PlaybackStatus = MediaPlaybackStatus.Playing;
        captureButton.IsEnabled = false;
        releaseButton.IsEnabled = true;
        Write("Mason 媒体会话已启动并声明为 Playing，已启用 Play/Pause/Next/Previous。现在按耳机按钮，日志应出现 SMTC ButtonPressed。");
        RefreshCurrentSession();
      } catch (Exception error) {
        if (newPlayer != null) {
          try { newPlayer.Pause(); } catch { }
          try { newPlayer.Dispose(); } catch { }
        }
        mediaPlayer = null;
        mediaControls = null;
        if (removeButtonHandler != null) { try { removeButtonHandler(); } catch { } removeButtonHandler = null; }
        Write("Mason 媒体会话启动失败：" + error.GetType().Name + "，" + error.Message);
      }
    }

    private void OnMediaButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args) {
      Write("Mason 收到 SystemMediaTransportControls.ButtonPressed：" + args.Button.ToString());
    }

    private void OnReleaseClick(object sender, RoutedEventArgs args) { ReleaseCapture("用户停止接管"); }

    private void ReleaseCapture(string reason) {
      if (removeButtonHandler != null) {
        try { removeButtonHandler(); } catch (Exception error) { Write("移除媒体按钮监听失败：" + error.GetType().Name); }
        removeButtonHandler = null;
      }
      if (mediaControls != null) {
        try {
          mediaControls.PlaybackStatus = MediaPlaybackStatus.Stopped;
          mediaControls.IsEnabled = false;
          mediaControls.IsPlayEnabled = false;
          mediaControls.IsPauseEnabled = false;
          mediaControls.IsNextEnabled = false;
          mediaControls.IsPreviousEnabled = false;
        } catch { }
        mediaControls = null;
      }
      if (mediaPlayer != null) {
        try { mediaPlayer.Pause(); } catch { }
        try { mediaPlayer.Source = null; } catch { }
        try { mediaPlayer.Dispose(); } catch { }
        mediaPlayer = null;
      }
      captureButton.IsEnabled = true;
      releaseButton.IsEnabled = false;
      Write(reason + "；Mason 的媒体会话已停止并释放，后续耳机控制应恢复给其他媒体会话。");
      lastCurrentSession = null;
      RefreshCurrentSession();
    }

    private Action SubscribeWinRtEvent<TSender, TArgs>(object target, string eventName, TypedEventHandler<TSender, TArgs> handler) {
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

    private void Write(string message) {
      if (!Dispatcher.CheckAccess()) {
        Dispatcher.BeginInvoke(new Action(delegate { Write(message); }));
        return;
      }
      string line = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message;
      output.AppendText(line + Environment.NewLine);
      output.ScrollToEnd();
      try { lock (logLock) File.AppendAllText(logPath, line + Environment.NewLine, new UTF8Encoding(false)); }
      catch (IOException) { }
      catch (UnauthorizedAccessException) { }
    }

    private void OnClosed(object sender, EventArgs args) {
      if (sessionTimer != null) {
        sessionTimer.Stop();
        sessionTimer.Tick -= OnSessionTimer;
        sessionTimer = null;
      }
      ReleaseCapture("探测窗关闭");
      foreach (Process process in Process.GetProcessesByName("msedge")) {
        try {
          if (process.MainWindowTitle.IndexOf("Mason 蓝牙耳机按键测试", StringComparison.OrdinalIgnoreCase) >= 0)
            process.CloseMainWindow();
        } catch { }
        finally { process.Dispose(); }
      }
    }
  }
}
