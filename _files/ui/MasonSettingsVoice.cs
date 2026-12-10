using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Mason.Common;

namespace Mason {
  public sealed partial class SettingsWindow {
    private readonly List<Control> voiceControls = new List<Control>();
    private static readonly Color VoiceConnectedColor = Color.FromRgb(0x27, 0xA4, 0x61);

    private void BuildVoice() {
      RefreshVoice(SectionCard(10));
    }

    private void RefreshVoice(StackPanel content) {
      voiceControls.Clear();
      content.Children.Clear();
      if (VoiceOptions.FindModelDirectory(rimeDir) == null) {
        CardHeading(content, "语音输入");
        content.Children.Add(Text("通过麦克风语音转文字", 14, "muted"));
        var download = SectionAction("下载", async delegate { await DownloadVoicePack(content); });
        download.Margin = new Thickness(0, 12, 0, 0);
        download.IsEnabled = !Busy && Installed();
        voiceControls.Add(download);
        content.Children.Add(download);
        return;
      }

      var options = VoiceOptions.Read(rimeDir);
      var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
      var toggle = new SettingsSwitch(this, options.Enabled, "语音输入") { VerticalAlignment = VerticalAlignment.Center };
      DockPanel.SetDock(toggle, Dock.Right);
      row.Children.Add(toggle);
      var heading = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      var title = Text("语音输入", 16, "text");
      title.FontWeight = FontWeights.SemiBold;
      title.Margin = new Thickness(0, 0, 10, 0);
      var microphone = MicrophoneStatus();
      var phone = MobilePairingStatus();
      heading.Children.Add(title);
      heading.Children.Add(microphone);
      heading.Children.Add(phone);
      row.Children.Add(heading);
      content.Children.Add(row);
      content.Children.Add(Text("用本机麦克风听写普通话，结束后将文字填入当前输入框。", 14, "muted"));

      var triggers = new WrapPanel { Margin = new Thickness(0, 12, 0, 6) };
      content.Children.Add(triggers);
      var guidance = Text("", 14, "muted");
      var shortcutValue = Text("", 14, "text");
      var modes = new Dictionary<VoiceTrigger, SettingsButton>();
      Action refresh = delegate {
        foreach (var mode in modes) mode.Value.SetSelected(mode.Key == options.Trigger);
        shortcutValue.Text = options.Shortcut;
        guidance.Text = options.Trigger == VoiceTrigger.Hold ? "按住快捷键说话，松开结束。" : "按一次快捷键开始，再按一次结束。";
      };
      foreach (var trigger in new[] { VoiceTrigger.Tap, VoiceTrigger.Hold }) {
        var choice = trigger;
        string label = choice == VoiceTrigger.Tap ? "短按切换" : "按住说话";
        var button = Btn(label, delegate {
          var next = new VoiceOptions(options.Enabled, choice, options.Key, options.Modifiers);
          if (choice != options.Trigger && ApplyVoice(options, next)) { options = next; refresh(); }
        }, 112, "secondary", null, options.Trigger == choice, 40);
        AutomationProperties.SetName(button, "语音输入 " + label);
        button.Margin = new Thickness(0, 0, 8, 0);
        triggers.Children.Add(button);
        modes.Add(choice, button);
        voiceControls.Add(button);
      }
      content.Children.Add(guidance);

      var keys = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
      var change = Btn("选择快捷键", async delegate {
        if (Busy || !ready || modalResult != null) return;
        var next = await ChooseVoiceShortcut(options);
        if (next != null && !next.SameShortcut(options) && ApplyVoice(options, next)) { options = next; refresh(); }
      }, 112, "secondary", null, false, 40);
      keys.Children.Add(change);
      shortcutValue.Margin = new Thickness(12, 0, 0, 0);
      keys.Children.Add(shortcutValue);
      content.Children.Add(keys);
      voiceControls.Add(change);
      voiceControls.Add(toggle);
      voiceControls.Add(microphone);
      voiceControls.Add(phone);
      foreach (var control in voiceControls) control.IsEnabled = !Busy && Installed();
      refresh();

      bool restoring = false;
      RoutedEventHandler changed = delegate {
        if (restoring) return;
        var next = new VoiceOptions(toggle.IsChecked == true, options.Trigger, options.Key, options.Modifiers);
        if (ApplyVoice(options, next)) options = next;
        else {
          restoring = true;
          toggle.IsChecked = options.Enabled;
          restoring = false;
        }
      };
      toggle.Checked += changed;
      toggle.Unchecked += changed;
    }

    private async Task DownloadVoicePack(StackPanel content) {
      if (Busy || !ready || !Installed() || modalResult != null) return;
      if (!Environment.Is64BitOperatingSystem) {
        await Info("语音包暂不可用", "普通话离线语音包需要 64 位 Windows。");
        return;
      }
      await FlushQueuedSettings();
      if (Busy || !Installed() || modalResult != null) return;
      if (VoiceOptions.FindModelDirectory(rimeDir) != null) {
        RefreshVoice(content);
        return;
      }

      bool retry;
      do {
        retry = false;
        Busy = true;
        EnableDictionaryControls(false);
        string failure = null;
        bool canceled;
        using (var cancellation = new CancellationTokenSource()) {
          updateCancellation = cancellation;
          var progress = new UpdateProgressView(this, "正在准备语音包…");
          var modal = ShowModal("下载语音包", progress.Body, true, null, confirmText: null);
          var opening = Task.Delay(Motion.Enabled ? Motion.DialogMs : 0);
          try {
            var result = await backend.RunEvents("download_voice_pack", null, item => Dispatcher.BeginInvoke(new Action(delegate {
              if (updateCancellation == cancellation && !cancellation.IsCancellationRequested && !modalClosing)
                progress.Report(item);
            })), cancellation.Token);
            if (!Convert.ToBoolean(result["ok"])) throw new InvalidOperationException(Convert.ToString(result["message"]));
          } catch (OperationCanceledException) { }
            catch (Exception error) { failure = error.Message; }
          await opening;
          canceled = cancellation.IsCancellationRequested;
          updateCancellation = null;
          if (modalResult != null) await Dismiss(!canceled && failure == null);
          await modal;
        }

        Busy = false;
        EnableDictionaryControls(true);
        if (VoiceOptions.FindModelDirectory(rimeDir) != null) {
          RefreshVoice(content);
          PruneButtons();
          ShowNotice("语音包下载完成");
          if (VoiceOptions.Read(rimeDir).Enabled && !VoiceOptions.IsRunning(rimeDir)) {
            try { VoiceOptions.Start(appDir); }
            catch (Exception error) { ShowNotice("语音包已就绪，听写启动未完成。 " + error.Message); }
          }
          return;
        }
        if (!canceled)
          retry = await ShowModal("下载未完成", Text(failure ?? "语音包尚未就绪，请重试。", 14, "text"),
            true, null, "重试", "primary", 88);
      } while (retry);
    }

    private static Ellipse VoiceStatusDot() {
      return new Ellipse {
        Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 5, 4), IsHitTestVisible = false
      };
    }

    private SettingsButton MobilePairingStatus() {
      var indicator = new Grid { Width = 34, Height = 32 };
      indicator.Children.Add(VoiceIcons.Create(PhoneGeometry, BrushOf("voicePhone")));
      var dot = VoiceStatusDot();
      dot.Fill = new SolidColorBrush(VoiceConnectedColor);
      indicator.Children.Add(dot);
      var button = Btn(null, async delegate { await ShowMobilePairing(); }, 36, "secondary", null, false, 34);
      button.Content = indicator;
      button.Padding = new Thickness(0);
      AutomationProperties.SetName(button, "连接 Mason 手机版");
      Action refresh = delegate {
        bool paired = MobileReceiver.HasPaired(rimeDir);
        var status = paired ? "手机已配对" : "手机未配对";
        dot.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetHelpText(button, status);
        button.ToolTip = status + "，点击打开配对码";
      };
      var poll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
      poll.Tick += delegate { refresh(); };
      button.Loaded += delegate { refresh(); poll.Start(); };
      button.Unloaded += delegate { poll.Stop(); };
      refresh();
      return button;
    }

    private SettingsButton MicrophoneStatus() {
      var indicator = new Grid { Width = 34, Height = 32 };
      indicator.Children.Add(VoiceIcons.Create(VoiceIcons.MicrophoneGeometry, BrushOf("voiceMic")));
      var dot = VoiceStatusDot();
      indicator.Children.Add(dot);
      var connectedBrush = new SolidColorBrush(VoiceConnectedColor);
      var disconnectedBrush = new SolidColorBrush(Color.FromRgb(0xDC, 0x43, 0x50));
      SettingsButton button = null;
      bool detecting = false;
      Action<bool> showState = connected => {
        string label = connected ? "麦克风已接入" : "麦克风未接入";
        button.ToolTip = label + "，点击检测";
        AutomationProperties.SetName(button, label + "，点击检测");
        dot.Fill = connected ? connectedBrush : disconnectedBrush;
      };
      button = Btn(null, async delegate {
        if (detecting) return;
        detecting = true;
        ShowNotice("正在检测麦克风…", false);
        try {
          var device = Task.Run(() => waveInGetNumDevs() > 0);
          await Task.Delay(350);
          bool connected = await device;
          showState(connected);
          ShowNotice(connected ? "检测到麦克风" : "未检测到麦克风");
        } catch (Exception) {
          ShowNotice("麦克风检测失败");
        } finally { detecting = false; }
      }, 36, "secondary", null, false, 34);
      button.Padding = new Thickness(0);
      button.Margin = new Thickness(0, 0, 5, 0);
      button.Content = indicator;
      var poll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
      poll.Tick += delegate { if (!detecting) showState(waveInGetNumDevs() > 0); };
      button.Loaded += delegate { showState(waveInGetNumDevs() > 0); poll.Start(); };
      button.Unloaded += delegate { poll.Stop(); };
      showState(waveInGetNumDevs() > 0);
      return button;
    }

    [DllImport("winmm.dll")]
    private static extern uint waveInGetNumDevs();

    private async Task ShowMobilePairing() {
      if (Busy || !ready || modalResult != null) return;
      var content = new StackPanel();
      content.Children.Add(Text("在 Mason 手机版打开「电脑听写」，点「扫配对码」。", 14, "text"));
      var qr = new Image {
        Width = 264, Height = 264, Stretch = Stretch.None, SnapsToDevicePixels = true,
        Margin = new Thickness(0, 12, 0, 12), HorizontalAlignment = HorizontalAlignment.Center
      };
      RenderOptions.SetBitmapScalingMode(qr, BitmapScalingMode.NearestNeighbor);
      AutomationProperties.SetName(qr, "Mason 手机听写配对二维码");
      content.Children.Add(qr);
      var guidance = Text("配对后，在手机上说话，识别出的文字会填入电脑当前的输入框。", 14, "text");
      guidance.Margin = new Thickness(0, 0, 0, 10);
      content.Children.Add(guidance);
      var conditions = Text("使用条件", 13, "text");
      conditions.FontWeight = FontWeights.SemiBold;
      conditions.Margin = new Thickness(0, 0, 0, 4);
      content.Children.Add(conditions);
      var lan = Text("局域网 · 正在检测…", 13, "muted");
      var bluetooth = Text("蓝牙 · 正在检测…", 13, "muted");
      content.Children.Add(lan);
      content.Children.Add(bluetooth);

      string code = null;
      var copy = Btn("复制配对码", delegate {
        if (code == null) return;
        try { Clipboard.SetText(code); ShowNotice("已复制配对码"); }
        catch (ExternalException) { ShowNotice("暂时无法复制配对码，请重试"); }
      }, 112, "secondary", null, false, 34);
      copy.IsEnabled = false;
      copy.Margin = new Thickness(12, 0, 0, 0);
      copy.VerticalAlignment = VerticalAlignment.Center;
      var modal = ShowModal("连接 Mason 手机版", content, false, null, "关闭", "text", 64, 400, headerAction: copy);
      if (qaFolder != null) { await modal; return; }

      try {
        string profile = rimeDir;
        MobileReceiver.BeginPairing(appDir, profile);
        int misses = 0;
        while (!modal.IsCompleted) {
          var detection = Task.Run(() => MobileReceiver.ReadPairing(profile));
          if (await Task.WhenAny(modal, detection) == modal) break;
          var pairing = await detection;
          if (pairing != null) {
            misses = 0;
            if (code != pairing.Code) {
              qr.Source = PairingQrImage(pairing.QrPng, ColorOf("text"));
              code = pairing.Code;
              copy.IsEnabled = true;
            }
            lan.Text = pairing.Lan;
            bluetooth.Text = (pairing.Bluetooth ?? "").StartsWith("蓝牙 · 不可用", StringComparison.Ordinal)
              ? "蓝牙 · 不可用" : pairing.Bluetooth;
          } else if (++misses >= 3) {
            lan.Text = "局域网 · 接收服务暂不可用";
            bluetooth.Text = "蓝牙 · 接收服务暂不可用";
          }
          if (await Task.WhenAny(modal, Task.Delay(pairing == null ? 350 : 1800)) == modal) break;
        }
      } catch (Exception) {
        lan.Text = "局域网 · 无法启动接收";
        bluetooth.Text = "蓝牙 · 无法启动接收";
      }
      await modal;
    }

    private static BitmapSource PairingQrImage(string encoded, Color ink) {
      using (var png = new MemoryStream(Convert.FromBase64String(encoded))) {
        var source = BitmapDecoder.Create(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int stride = bitmap.PixelWidth * 4;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        // The blank modules and quiet zone use the dialog surface. Android already scans both polarities.
        for (int offset = 0; offset < pixels.Length; offset += 4) {
          pixels[offset + 3] = (byte)((255 - pixels[offset]) * pixels[offset + 3] / 255);
          pixels[offset] = ink.B;
          pixels[offset + 1] = ink.G;
          pixels[offset + 2] = ink.R;
        }
        var result = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
      }
    }

    private static readonly Geometry PhoneGeometry = Geometry.Parse(
      "M599.104 53.888c3.456 0 6.016 3.136 5.504 6.528-4.224 25.344-7.04 41.6-10.496 53.44-3.2 11.136-6.144 14.72-8.448 16.768-2.496 2.176-6.4 4.608-17.6 6.144-12.352 1.728-29.248 1.92-56.064 1.92-26.88 0-43.712-0.192-56.064-1.92-11.264-1.536-15.104-3.968-17.6-6.144-2.304-2.048-5.184-5.632-8.448-16.768-3.52-11.904-6.272-28.032-10.496-53.312a5.76 5.76 0 0 1 5.632-6.656C450.56 53.312 478.72 53.312 509.632 53.312h4.736c31.04 0 59.2 0 84.736 0.576z" +
      "M343.872 59.072a10.752 10.752 0 0 1 11.968 9.216l0.256 1.792 0.128 0.64 0.32 1.792c3.84 23.168 7.168 43.264 11.904 59.392 5.12 17.28 12.736 33.6 27.392 46.592 15.168 13.44 32.64 19.136 51.328 21.696 17.664 2.432 39.424 2.496 64.832 2.496 25.344 0 47.168-0.064 64.768-2.56 18.752-2.56 36.224-8.192 51.392-21.632 14.72-12.992 22.272-29.312 27.392-46.592 4.672-16.128 8.064-36.224 11.904-59.392l0.32-1.792 0.384-2.56a10.688 10.688 0 0 1 11.968-9.088c44.16 5.952 80.64 18.56 109.44 47.36 28.8 28.8 41.408 65.28 47.36 109.44 5.76 42.816 5.76 97.408 5.76 165.76v260.736c0 68.416 0 122.944-5.76 165.76-5.952 44.224-18.56 80.64-47.36 109.44-28.8 28.8-65.28 41.408-109.44 47.36-42.816 5.76-97.344 5.76-165.76 5.76h-4.736c-68.416 0-122.944 0-165.76-5.76-44.16-5.952-80.64-18.56-109.44-47.36-28.8-28.8-41.408-65.216-47.36-109.44-5.76-42.816-5.76-97.344-5.76-165.76V381.632c0-68.352 0-122.944 5.76-165.76 5.952-44.16 18.56-80.64 47.36-109.44 28.8-28.8 65.28-41.408 109.44-47.36z" +
      "m93.44 794.24a32 32 0 0 0 32 32h85.376a32 32 0 0 0 0-64H469.312a32 32 0 0 0-32 32z");

    private bool ApplyVoice(VoiceOptions previous, VoiceOptions next) {
      if (Busy || !ready || !Installed()) return false;
      if (qaFolder != null) return true;
      try {
        if (next.Enabled && (!previous.Enabled || !previous.SameShortcut(next)) && !next.IsAvailable()) {
          ShowNotice(next.Shortcut + " 已被占用，请选择其他快捷键。");
          return false;
        }
        next.Save(rimeDir);
        try {
          if (next.Enabled) {
            if (!VoiceOptions.IsRunning(rimeDir)) VoiceOptions.Start(appDir);
          } else VoiceOptions.Stop(rimeDir);
        } catch {
          previous.Save(rimeDir);
          throw;
        }
        return true;
      } catch (Exception error) {
        ShowNotice("语音输入设置未能保存。 " + error.Message);
        return false;
      }
    }

    private async Task<VoiceOptions> ChooseVoiceShortcut(VoiceOptions current) {
      var chosen = current;
      bool capturing = false;
      var content = new StackPanel();
      var input = new TextBox {
        Text = current.Shortcut, IsReadOnly = true, Cursor = Cursors.Hand, FontSize = 16,
        Padding = new Thickness(15, 0, 15, 0), VerticalContentAlignment = VerticalAlignment.Center,
        Background = Brushes.Transparent, Foreground = BrushOf("text"), BorderThickness = new Thickness(0)
      };
      AutomationProperties.SetName(input, "语音快捷键");
      InputMethod.SetIsInputMethodEnabled(input, false);
      var surface = new SmoothSurface {
        Radius = new CornerRadius(SettingsButton.SharedCornerRadius), Fill = BrushOf("surface"),
        Stroke = BrushOf("line"), StrokeWidth = new Thickness(1.25), IsHitTestVisible = false
      };
      var field = new Grid { Height = 44 };
      field.Children.Add(surface);
      field.Children.Add(input);
      content.Children.Add(field);
      const string editHint = "点击输入框后，直接按下快捷键。";
      var hint = Text(editHint, 13, "muted");
      hint.Margin = new Thickness(0, 9, 0, 0);
      content.Children.Add(hint);
      Action startCapture = delegate {
        capturing = true;
        input.Text = "请按快捷键…";
        surface.Stroke = BrushOf("outline");
        hint.Text = "可以直接按 Ctrl+F9 这类组合键。";
      };
      Action finishCapture = delegate {
        capturing = false;
        input.Text = chosen.Shortcut;
        surface.Stroke = BrushOf("line");
        hint.Text = editHint;
      };
      input.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs args) {
        input.Focus();
        startCapture();
        args.Handled = true;
      };
      input.LostKeyboardFocus += delegate { if (capturing) finishCapture(); };
      input.PreviewKeyDown += delegate(object sender, KeyEventArgs args) {
        var key = args.Key == Key.System ? args.SystemKey : args.Key;
        if (key == Key.Tab || key == Key.Escape) return;
        args.Handled = true;
        if (args.IsRepeat) return;
        if (!capturing) startCapture();
        if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt ||
            key == Key.LeftShift || key == Key.RightShift) return;
        if (key == Key.Enter || key == Key.Space) return;
        var next = MapVoiceShortcut(current, key, Keyboard.Modifiers);
        if (next == null) {
          hint.Text = "可用 F 键，字母或数字需搭配 Ctrl 或 Alt。";
          return;
        }
        chosen = next;
        finishCapture();
      };
      using (var edit = String.IsNullOrEmpty(rimeDir) || qaFolder != null ? null : VoiceOptions.OpenShortcutEditor(rimeDir)) {
        bool accepted = await ShowModal("选择语音快捷键", content, true, null, "保存", "primary", 78, 360, input);
        return accepted ? chosen : null;
      }
    }

    private static VoiceOptions MapVoiceShortcut(VoiceOptions current, Key key, ModifierKeys pressed) {
      if ((pressed & ModifierKeys.Windows) != 0) return null;
      int virtualKey = KeyInterop.VirtualKeyFromKey(key);
      uint modifiers = 0;
      if ((pressed & ModifierKeys.Control) != 0) modifiers |= VoiceOptions.Control;
      if ((pressed & ModifierKeys.Alt) != 0) modifiers |= VoiceOptions.Alt;
      if ((pressed & ModifierKeys.Shift) != 0) modifiers |= VoiceOptions.Shift;
      return VoiceOptions.IsShortcut(virtualKey, modifiers)
        ? new VoiceOptions(current.Enabled, current.Trigger, virtualKey, modifiers) : null;
    }
  }
}
