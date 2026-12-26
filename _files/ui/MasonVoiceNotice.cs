using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Mason.Common;
using Microsoft.Win32;

namespace Mason.Voice {
  internal sealed class VoiceNotice : Window {
    private readonly Grid frame = new Grid();
    private readonly TextBlock label = new TextBlock {
      FontSize = 14, TextAlignment = TextAlignment.Left, TextWrapping = TextWrapping.Wrap,
      HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock transcript = new TextBlock {
      FontSize = 13, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None,
      HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 286,
      Margin = new Thickness(0, 3, 0, 0), Opacity = .86,
      VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed
    };
    private readonly SolidColorBrush ink = new SolidColorBrush();
    private readonly SolidColorBrush[] dotInk = { new SolidColorBrush(), new SolidColorBrush(), new SolidColorBrush() };
    private readonly Viewbox microphone;
    internal Action StopRequested { get; set; }
    private readonly Button stopButton = new Button {
      Focusable = false, IsTabStop = false, Visibility = Visibility.Collapsed,
      Margin = new Thickness(12, 0, 0, 0), Cursor = System.Windows.Input.Cursors.Hand,
      HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border capsule;
    private readonly ScaleTransform scale = new ScaleTransform(1, 1);
    private readonly DispatcherTimer hide = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer tracking = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(75) };
    private readonly DispatcherTimer dots = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly FileInfo appearance;
    private DateTime? appearanceStamp;
    private string themeMode = "system";
    private bool? darkTheme;
    private VoiceTarget target;
    private bool bottomPlacement;
    private Rect lastAnchor = Rect.Empty;
    private Point lastPlacement = new Point(Double.NaN, Double.NaN);
    private int visibleDots, transition;
    private bool closed, leaving;

    internal VoiceNotice(string directory) {
      appearance = new FileInfo(Path.Combine(directory, "weasel.custom.yaml"));
      SizeToContent = SizeToContent.WidthAndHeight;
      WindowStyle = WindowStyle.None;
      ResizeMode = ResizeMode.NoResize;
      AllowsTransparency = true;
      Background = Brushes.Transparent;
      ShowActivated = false;
      ShowInTaskbar = false;
      IsHitTestVisible = false;
      Topmost = true;
      UseLayoutRounding = true;
      label.Foreground = ink;
      transcript.Foreground = ink;
      microphone = VoiceIcons.Create(VoiceIcons.MicrophoneGeometry, ink);
      microphone.Visibility = Visibility.Collapsed;
      microphone.VerticalAlignment = VerticalAlignment.Top;
      microphone.Margin = new Thickness(0, 2, 6, 0);
      DockPanel.SetDock(microphone, Dock.Left);
      var message = new DockPanel();
      message.Children.Add(microphone);
      var copy = new StackPanel { Orientation = Orientation.Vertical };
      var heading = new DockPanel();
      var stopContent = new StackPanel { Orientation = Orientation.Horizontal };
      stopContent.Children.Add(new Border {
        Width = 8, Height = 8, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 5, 0),
        Background = new SolidColorBrush(Color.FromRgb(0xE1, 0x49, 0x42))
      });
      stopContent.Children.Add(new TextBlock { Text = "结束", FontSize = 12, Foreground = ink });
      var stopFace = new Border {
        Padding = new Thickness(9, 3, 9, 3), CornerRadius = new CornerRadius(10),
        Background = new SolidColorBrush(Color.FromArgb(32, 205, 120, 105)), Child = stopContent
      };
      stopButton.Content = stopFace;
      stopButton.Template = new ControlTemplate(typeof(Button)) {
        VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
      };
      System.Windows.Automation.AutomationProperties.SetName(stopButton, "结束听写并输入");
      stopButton.MouseEnter += delegate { stopFace.Background = new SolidColorBrush(Color.FromArgb(66, 205, 120, 105)); };
      stopButton.MouseLeave += delegate { stopFace.Background = new SolidColorBrush(Color.FromArgb(32, 205, 120, 105)); };
      stopButton.Click += delegate {
        var stop = StopRequested;
        if (stop != null && !leaving && stopButton.IsVisible) stop();
      };
      DockPanel.SetDock(stopButton, Dock.Right);
      heading.Children.Add(stopButton);
      heading.Children.Add(label);
      copy.Children.Add(heading);
      copy.Children.Add(transcript);
      message.Children.Add(copy);
      capsule = new Border {
        Child = message, MaxWidth = 336, Padding = new Thickness(14, 9, 14, 9),
        CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(1), RenderTransform = scale
      };
      frame.Children.Add(capsule);
      Content = frame;
      SourceInitialized += delegate {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle).AddHook(HitTestStop);
        SetStopEnabled(stopButton.Visibility == Visibility.Visible);
      };
      hide.Tick += delegate { Dismiss(); };
      tracking.Tick += delegate { PlaceAtAnchor(); };
      dots.Tick += delegate {
        if (SystemParameters.ClientAreaAnimation) SetVisibleDots(visibleDots % dotInk.Length + 1);
        else { SetVisibleDots(dotInk.Length); dots.Stop(); }
      };
      Closed += delegate {
        closed = true;
        hide.Stop();
        tracking.Stop();
        dots.Stop();
        NoticeMotion.Reset(capsule, scale);
      };
    }

    // The control must never take focus from the text field. All other parts
    // of the overlay stay click-through, including its transparent margins.
    private IntPtr HitTestStop(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled) {
      const int mouseActivate = 0x21, hitTest = 0x84;
      if (message == mouseActivate) { handled = true; return new IntPtr(3); } // MA_NOACTIVATE
      if (message == hitTest) {
        handled = true;
        if (stopButton.IsVisible && !leaving && StopRequested != null) {
          long xy = lParam.ToInt64();
          Point p = stopButton.PointFromScreen(new Point(unchecked((short)xy), unchecked((short)(xy >> 16))));
          if (new Rect(stopButton.RenderSize).Contains(p)) return new IntPtr(1); // HTCLIENT
        }
        return new IntPtr(-1); // HTTRANSPARENT
      }
      return IntPtr.Zero;
    }

    private void SetStopEnabled(bool listening) {
      stopButton.Visibility = listening ? Visibility.Visible : Visibility.Collapsed;
      IsHitTestVisible = listening;
      IntPtr handle = new WindowInteropHelper(this).Handle;
      if (handle == IntPtr.Zero) return;
      int style = GetWindowLong(handle, -20) | 0x08000000 | 0x00000080;
      SetWindowLong(handle, -20, listening ? style & ~0x20 : style | 0x20);
    }

    internal void WarmUp() {
      if (closed || IsVisible) return;
      double previousOpacity = Opacity;
      string previousText = label.Text;
      string previousTranscript = transcript.Text;
      Visibility previousMicrophone = microphone.Visibility;
      Visibility previousTranscriptVisibility = transcript.Visibility;
      try {
        RefreshTheme();
        label.Text = "正在听写";
        transcript.Text = String.Empty;
        transcript.Visibility = Visibility.Collapsed;
        microphone.Visibility = Visibility.Visible;
        stopButton.Visibility = Visibility.Visible;
        Opacity = 0;
        Left = SystemParameters.VirtualScreenLeft - 4096;
        Top = SystemParameters.VirtualScreenTop - 4096;
        capsule.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
        double overshoot = NoticeMotion.PeakScale - 1;
        double horizontal = Math.Ceiling(capsule.DesiredSize.Width * overshoot) + 1;
        double vertical = Math.Ceiling(capsule.DesiredSize.Height * overshoot) + 1;
        frame.Margin = new Thickness(horizontal, vertical, horizontal, vertical);
        Show();
        UpdateLayout();
      } catch { }
      finally {
        if (IsVisible) Hide();
        label.Text = previousText;
        transcript.Text = previousTranscript;
        transcript.Visibility = previousTranscriptVisibility;
        microphone.Visibility = previousMicrophone;
        SetStopEnabled(false);
        Opacity = previousOpacity;
        target = null;
        lastAnchor = Rect.Empty;
        lastPlacement = new Point(Double.NaN, Double.NaN);
        NoticeMotion.Reset(capsule, scale);
      }
    }

    internal void Dismiss() {
      if (!closed) SetStopEnabled(false);
      hide.Stop();
      tracking.Stop();
      dots.Stop();
      if (closed || leaving || !IsVisible) return;
      if (!SystemParameters.ClientAreaAnimation) {
        FinishDismiss();
        return;
      }
      leaving = true;
      int dismissal = ++transition;
      NoticeMotion.Leave(capsule, scale, delegate {
        if (!closed && dismissal == transition) FinishDismiss();
      });
    }

    private void FinishDismiss() {
      Hide();
      NoticeMotion.Reset(capsule, scale);
      leaving = false;
      target = null;
      bottomPlacement = false;
      lastAnchor = Rect.Empty;
    }

    internal void Release() { if (!closed) Close(); }

    internal void ShowText(string text, bool temporary, VoiceTarget anchor, bool listening, string initialTranscript) {
      if (closed) return;
      hide.Stop();
      tracking.Stop();
      dots.Stop();
      bool animate = SystemParameters.ClientAreaAnimation;
      bool nextBottomPlacement = anchor == null;
      bool sameAnchor = ReferenceEquals(target, anchor) && bottomPlacement == nextBottomPlacement;
      bool updateVisibleNotice = IsVisible && !leaving && sameAnchor;
      double fromOpacity = leaving ? Math.Max(NoticeMotion.StartOpacity, capsule.Opacity) : NoticeMotion.StartOpacity;
      double fromScale = leaving ? Math.Max(NoticeMotion.StartScale, scale.ScaleX) : NoticeMotion.StartScale;
      leaving = false;
      ++transition;
      if (!sameAnchor) lastAnchor = Rect.Empty;
      target = anchor;
      bottomPlacement = nextBottomPlacement;
      RefreshTheme();
      microphone.Visibility = listening ? Visibility.Visible : Visibility.Collapsed;
      SetStopEnabled(listening && StopRequested != null);
      bool hasTranscript = !String.IsNullOrWhiteSpace(initialTranscript);
      transcript.Text = hasTranscript ? initialTranscript : String.Empty;
      transcript.Visibility = hasTranscript ? Visibility.Visible : Visibility.Collapsed;
      label.Text = text;
      if (listening) {
        foreach (var dot in dotInk) label.Inlines.Add(new Run(".") { Foreground = dot });
        SetVisibleDots(animate ? 1 : dotInk.Length);
        if (animate) dots.Start();
      }

      // The compositor scales after layout. Leave space for the full 1.1x
      // overshoot even when the caret is at a corner of the capsule.
      capsule.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
      double overshoot = NoticeMotion.PeakScale - 1;
      double horizontal = Math.Ceiling(capsule.DesiredSize.Width * overshoot) + 1;
      double vertical = Math.Ceiling(capsule.DesiredSize.Height * overshoot) + 1;
      frame.Margin = new Thickness(horizontal, vertical, horizontal, vertical);
      if (!IsVisible) {
        Opacity = 0;
        lastPlacement = new Point(Double.NaN, Double.NaN);
        Show();
      }
      UpdateLayout();
      PlaceAtAnchor();
      if (!animate) {
        NoticeMotion.Reset(capsule, scale);
      } else if (!updateVisibleNotice) {
        NoticeMotion.Enter(capsule, scale, fromOpacity, fromScale);
      }
      Opacity = 1;
      if (temporary) hide.Start();
      else if (target != null) tracking.Start();
    }

    internal void UpdateTranscript(string text) {
      if (closed || leaving || !IsVisible || String.IsNullOrWhiteSpace(text)) return;
      if (transcript.Visibility == Visibility.Visible && String.Equals(transcript.Text, text, StringComparison.Ordinal)) return;
      transcript.Text = text;
      transcript.Visibility = Visibility.Visible;
      capsule.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
      double overshoot = NoticeMotion.PeakScale - 1;
      double horizontal = Math.Ceiling(capsule.DesiredSize.Width * overshoot) + 1;
      double vertical = Math.Ceiling(capsule.DesiredSize.Height * overshoot) + 1;
      frame.Margin = new Thickness(horizontal, vertical, horizontal, vertical);
      UpdateLayout();
      PlaceAtAnchor();
    }

    private void SetVisibleDots(int count) {
      visibleDots = count;
      for (int index = 0; index < dotInk.Length; ++index)
        dotInk[index].Opacity = index < count ? 1 : 0;
    }

    internal void RefreshTheme() {
      try {
        appearance.Refresh();
        var modified = appearance.LastWriteTimeUtc;
        if (appearanceStamp != modified) {
          themeMode = appearance.Exists ? ReadTheme(appearance.FullName) : "system";
          appearanceStamp = modified;
        }
      } catch (IOException) { }
        catch (UnauthorizedAccessException) { }

      bool dark = themeMode == "dark" || (themeMode == "system" && SystemDark());
      if (darkTheme == dark) return;
      darkTheme = dark;
      ink.Color = dark ? Color.FromRgb(0xEF, 0xEF, 0xEF) : Color.FromRgb(0x20, 0x20, 0x20);
      foreach (var dot in dotInk) dot.Color = ink.Color;
      capsule.Background = dark ? new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)) : Brushes.White;
      capsule.BorderBrush = new SolidColorBrush(dark ? Color.FromRgb(0x55, 0x55, 0x55) : Color.FromRgb(0xE0, 0xE0, 0xE0));
    }

    private static string ReadTheme(string path) {
      const string themePrefix = "# rime-mini-ui:", schemePrefix = "style/color_scheme:";
      string scheme = null;
      using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
      using (var reader = new StreamReader(file)) {
        string line;
        while ((line = reader.ReadLine()) != null) {
          line = line.Trim();
          if (line.StartsWith(themePrefix, StringComparison.Ordinal)) {
            string mode = line.Substring(themePrefix.Length).Trim();
            if (mode == "light" || mode == "dark" || mode == "system") return mode;
          }
          if (line.StartsWith(schemePrefix, StringComparison.Ordinal))
            scheme = line.Substring(schemePrefix.Length).Trim().Trim('\'', '"');
        }
      }
      return String.IsNullOrEmpty(scheme) ? "system" : scheme.EndsWith("_dark", StringComparison.Ordinal) ? "dark" : "light";
    }

    private static bool SystemDark() {
      try {
        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
          return key != null && Convert.ToInt32(key.GetValue("AppsUseLightTheme", 1)) == 0;
      } catch { return false; }
    }

    private void PlaceAtAnchor() {
      Rect anchor;
      if (!bottomPlacement && target != null && target.TryGetAnchor(out anchor)) lastAnchor = anchor;
      anchor = bottomPlacement ? VoiceTarget.ForegroundBounds() :
        lastAnchor.IsEmpty ? VoiceTarget.ForegroundBounds() : lastAnchor;
      if (anchor.IsEmpty) anchor = new Rect(0, 0, 1, 1);
      var pixels = new VoiceScreenRect {
        Left = (int)Math.Floor(anchor.Left), Top = (int)Math.Floor(anchor.Top),
        Right = (int)Math.Ceiling(anchor.Right), Bottom = (int)Math.Ceiling(anchor.Bottom)
      };
      var information = new MonitorInformation { Size = Marshal.SizeOf(typeof(MonitorInformation)) };
      IntPtr monitor = MonitorFromRect(ref pixels, 2);
      if (!GetMonitorInfo(monitor, ref information)) return;
      uint dpiX, dpiY;
      double scale = GetDpiForMonitor(monitor, 0, out dpiX, out dpiY) == 0 ? dpiX / 96.0 : 1.0;
      var size = new Size(Math.Ceiling(ActualWidth * scale), Math.Ceiling(ActualHeight * scale));
      Point position;
      if (bottomPlacement) {
        position = PlaceAtBottom(information.Work.Bounds, size, scale);
        capsule.RenderTransformOrigin = new Point(.5, 1);
      } else {
        position = PlaceNear(anchor, information.Work.Bounds, size, frame.Margin, scale);
        double contentLeft = position.X + frame.Margin.Left * scale;
        double contentBottom = position.Y + size.Height - frame.Margin.Bottom * scale;
        capsule.RenderTransformOrigin = new Point(
          Clamp((anchor.Left - contentLeft) / Math.Max(1, capsule.ActualWidth * scale), 0, 1),
          contentBottom <= anchor.Top ? 1 : 0);
      }
      if (position == lastPlacement) return;
      lastPlacement = position;
      const uint noSize = 0x0001, noZOrder = 0x0004, noActivate = 0x0010, noOwnerZOrder = 0x0200;
      SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero, (int)position.X, (int)position.Y,
        0, 0, noSize | noZOrder | noActivate | noOwnerZOrder);
    }

    internal static Point PlaceNear(Rect anchor, Rect work, Size notice, Thickness padding, double scale) {
      double margin = 8 * scale;
      double gap = 13 * scale;
      double left = anchor.Left - padding.Left * scale;
      double above = anchor.Top - gap - notice.Height + padding.Bottom * scale;
      double below = anchor.Bottom + gap - padding.Top * scale;
      double top = above >= work.Top + margin || below + notice.Height > work.Bottom - margin ? above : below;
      return new Point(
        Math.Round(Clamp(left, work.Left + margin, work.Right - notice.Width - margin)),
        Math.Round(Clamp(top, work.Top + margin, work.Bottom - notice.Height - margin)));
    }

    internal static Point PlaceAtBottom(Rect work, Size notice, double scale) {
      double margin = 18 * scale;
      return new Point(
        Math.Round(Clamp(work.Left + (work.Width - notice.Width) / 2, work.Left + margin, work.Right - notice.Width - margin)),
        Math.Round(Clamp(work.Bottom - notice.Height - margin, work.Top + margin, work.Bottom - notice.Height - margin)));
    }

    private static double Clamp(double value, double lower, double upper) {
      return Math.Max(lower, Math.Min(value, upper));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInformation {
      internal int Size;
      internal VoiceScreenRect Monitor, Work;
      internal uint Flags;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref VoiceScreenRect rect, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInformation information);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
  }
}
