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
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Mason.Common;

namespace Mason {
  public sealed partial class SettingsWindow {
    private readonly List<Control> voiceControls = new List<Control>();
    // Controls the title-bar shortcut only. Paired devices still use the mobile receiver.
    private static readonly bool ShowMobilePairingButton = false;
    private static readonly Color VoiceConnectedColor = Color.FromRgb(0x27, 0xA4, 0x61);
    private VoiceDownloadJob voiceDownloadJob;
    private SettingsButton voicePackDownloadButton, voicePackProgressButton;
    private SettingsButton senseVoiceDownloadButton, xasrDownloadButton, senseVoiceProgressButton, xasrProgressButton;
    private Action refreshVoiceFinalizer;

    private sealed class VoiceDownloadJob {
      public string Model, Name;
      public bool VoicePack, Background, CancelRequested, HoldsBusy;
      public readonly CancellationTokenSource Cancellation = new CancellationTokenSource();
      public UpdateProgressView View;
      public Task<bool> Dialog;
      public SettingsButton CancelButton;
      public Dictionary<string, object> Progress;
    }

    private void BuildVoice() {
      RefreshVoice(SectionCard(10));
    }

    private void RefreshVoice(StackPanel content) {
      voiceControls.Clear();
      voicePackDownloadButton = null;
      voicePackProgressButton = null;
      senseVoiceDownloadButton = null;
      xasrDownloadButton = null;
      senseVoiceProgressButton = null;
      xasrProgressButton = null;
      refreshVoiceFinalizer = null;
      content.Children.Clear();
      if (VoiceOptions.FindModelDirectory(rimeDir) == null) {
        CardHeading(content, "语音输入");
        content.Children.Add(Text("通过麦克风语音转文字", 14, "muted"));
        voicePackDownloadButton = SectionAction("下载", async delegate { await DownloadVoicePack(content); });
        voicePackProgressButton = SectionAction("下载中", delegate { OpenVoiceDownloadProgress(voiceDownloadJob); });
        voicePackProgressButton.ToolTip = "点击查看语音包下载进度";
        voicePackDownloadButton.Margin = new Thickness(0, 12, 0, 0);
        voicePackProgressButton.Margin = new Thickness(0, 12, 0, 0);
        voicePackDownloadButton.IsEnabled = !Busy && Installed();
        bool downloading = VoiceDownloadMatches(null, true);
        voicePackDownloadButton.Visibility = downloading ? Visibility.Collapsed : Visibility.Visible;
        voicePackProgressButton.Visibility = downloading && voiceDownloadJob.Background ? Visibility.Visible : Visibility.Collapsed;
        voicePackProgressButton.IsEnabled = downloading && voiceDownloadJob.Background;
        voiceControls.Add(voicePackDownloadButton);
        content.Children.Add(voicePackDownloadButton);
        content.Children.Add(voicePackProgressButton);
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
      heading.Children.Add(title);
      heading.Children.Add(microphone);
      if (ShowMobilePairingButton) {
        var phone = MobilePairingStatus();
        heading.Children.Add(phone);
        voiceControls.Add(phone);
      }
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
          var next = options.WithTrigger(choice);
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
      if (VoiceDownloadMatches(null, true)) {
        voicePackProgressButton = SectionAction("语音包下载中", delegate { OpenVoiceDownloadProgress(voiceDownloadJob); });
        voicePackProgressButton.ToolTip = "点击查看语音包下载进度";
        voicePackProgressButton.Margin = new Thickness(0, 10, 0, 0);
        voicePackProgressButton.Visibility = voiceDownloadJob.Background ? Visibility.Visible : Visibility.Collapsed;
        voicePackProgressButton.IsEnabled = voiceDownloadJob.Background;
        content.Children.Add(voicePackProgressButton);
      }

      content.Children.Add(new Border { Height = 1, Background = BrushOf("line"), Margin = new Thickness(0, 18, 0, 16) });
      CardHeading(content, "识别模式");
      content.Children.Add(Text("可多选组合：Paraformer 实时转写，离线模型在结束后识别整段语音，并按结果一致度确定文本。", 14, "muted"));
      var finalizerChoices = new WrapPanel { Margin = new Thickness(0, 10, 0, 4) };
      var finalizerButtons = new Dictionary<string, SettingsButton>();
      Action refreshFinalizer = null;
      var finalizerStatus = Text("", 13, "muted");
      finalizerStatus.Margin = new Thickness(0, 0, 0, 8);
      Action<string> toggleRecognizer = delegate(string model) {
        if (Busy || voiceDownloadJob != null) return;
        var next = options.WithRecognizer(model, !options.UsesRecognizer(model));
        if (!next.HasAnyRecognizer) {
          finalizerStatus.Text = "至少保留一种识别模式。";
          finalizerStatus.Visibility = Visibility.Visible;
          return;
        }
        if (ApplyVoice(options, next)) { options = next; refresh(); refreshFinalizer(); }
      };
      foreach (var choice in new[] {
        new { Key = VoiceOptions.Paraformer, Label = "流式 Paraformer", Width = 126.0 },
        new { Key = VoiceOptions.SenseVoice, Label = "SenseVoice 校正", Width = 132.0 },
        new { Key = VoiceOptions.Xasr, Label = "X-ASR 定稿", Width = 108.0 }
      }) {
        var model = choice.Key;
        var button = Btn(choice.Label, delegate { toggleRecognizer(model); }, choice.Width,
          "secondary", null, options.UsesRecognizer(model), 40);
        button.Margin = new Thickness(0, 0, 8, 0);
        finalizerButtons.Add(model, button);
        finalizerChoices.Children.Add(button);
        voiceControls.Add(button);
      }
      content.Children.Add(finalizerChoices);
      content.Children.Add(finalizerStatus);
      senseVoiceDownloadButton = SectionAction("下载 SenseVoice", async delegate { await DownloadVoiceFinalizer(content, VoiceOptions.SenseVoice); });
      xasrDownloadButton = SectionAction("下载 X-ASR", async delegate { await DownloadVoiceFinalizer(content, VoiceOptions.Xasr); });
      senseVoiceProgressButton = SectionAction("下载中", delegate { OpenVoiceDownloadProgress(voiceDownloadJob); });
      xasrProgressButton = SectionAction("下载中", delegate { OpenVoiceDownloadProgress(voiceDownloadJob); });
      senseVoiceProgressButton.ToolTip = "点击查看 SenseVoice 下载进度";
      xasrProgressButton.ToolTip = "点击查看 X-ASR 下载进度";
      senseVoiceDownloadButton.Margin = new Thickness(0, 0, 0, 8);
      xasrDownloadButton.Margin = new Thickness(0, 0, 0, 8);
      senseVoiceProgressButton.Margin = new Thickness(0, 0, 0, 8);
      xasrProgressButton.Margin = new Thickness(0, 0, 0, 8);
      content.Children.Add(senseVoiceDownloadButton);
      content.Children.Add(senseVoiceProgressButton);
      content.Children.Add(xasrDownloadButton);
      content.Children.Add(xasrProgressButton);
      voiceControls.Add(senseVoiceDownloadButton);
      voiceControls.Add(xasrDownloadButton);
      refreshFinalizer = delegate {
        foreach (var choice in finalizerButtons) {
          choice.Value.SetSelected(options.UsesRecognizer(choice.Key));
          choice.Value.IsEnabled = !Busy && voiceDownloadJob == null && Installed();
        }
        bool senseVoiceReady = VoiceOptions.FindFinalizerDirectory(rimeDir, VoiceOptions.SenseVoice) != null;
        bool xasrReady = VoiceOptions.FindFinalizerDirectory(rimeDir, VoiceOptions.Xasr) != null;
        bool senseVoiceDownloading = VoiceDownloadMatches(VoiceOptions.SenseVoice, false);
        bool xasrDownloading = VoiceDownloadMatches(VoiceOptions.Xasr, false);
        senseVoiceDownloadButton.Visibility = options.UsesSenseVoice && !senseVoiceReady && !senseVoiceDownloading
          ? Visibility.Visible : Visibility.Collapsed;
        xasrDownloadButton.Visibility = options.UsesXasr && !xasrReady && !xasrDownloading
          ? Visibility.Visible : Visibility.Collapsed;
        senseVoiceProgressButton.Visibility = options.UsesSenseVoice && !senseVoiceReady &&
          senseVoiceDownloading && voiceDownloadJob.Background ? Visibility.Visible : Visibility.Collapsed;
        xasrProgressButton.Visibility = options.UsesXasr && !xasrReady &&
          xasrDownloading && voiceDownloadJob.Background ? Visibility.Visible : Visibility.Collapsed;
        senseVoiceProgressButton.IsEnabled = senseVoiceDownloading && voiceDownloadJob.Background;
        xasrProgressButton.IsEnabled = xasrDownloading && voiceDownloadJob.Background;
        var status = new List<string>();
        if (options.UsesSenseVoice && !senseVoiceReady) status.Add(senseVoiceDownloading
          ? "SenseVoice 正在下载；可点「下载中」查看进度。"
          : "SenseVoice 尚未下载（约 163 MB）；下载后可参与定稿。");
        if (options.UsesXasr && !xasrReady) status.Add(xasrDownloading
          ? "X-ASR 正在下载；可点「下载中」查看进度。"
          : "X-ASR 尚未下载（约 136 MB）；下载后可参与定稿。");
        if (!options.HasAnyRecognizer) status.Add("至少保留一种识别模式。");
        finalizerStatus.Text = String.Join(Environment.NewLine, status.ToArray());
        finalizerStatus.Visibility = status.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        senseVoiceDownloadButton.IsEnabled = !Busy && Installed();
        xasrDownloadButton.IsEnabled = !Busy && Installed();
      };
      refreshVoiceFinalizer = refreshFinalizer;

      voiceControls.Add(change);
      voiceControls.Add(toggle);
      voiceControls.Add(microphone);
      foreach (var control in voiceControls) control.IsEnabled = !Busy && Installed();
      refresh();
      refreshFinalizer();

      bool restoring = false;
      RoutedEventHandler changed = delegate {
        if (restoring) return;
        var next = options.WithEnabled(toggle.IsChecked == true);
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
      if (voiceDownloadJob != null) { OpenVoiceDownloadProgress(voiceDownloadJob); return; }
      await DownloadVoiceAsset(content, null, true);
    }

    private async Task DownloadVoiceFinalizer(StackPanel content, string model) {
      if (voiceDownloadJob != null) { OpenVoiceDownloadProgress(voiceDownloadJob); return; }
      await DownloadVoiceAsset(content, model, false);
    }

    private async Task DownloadVoiceAsset(StackPanel content, string model, bool voicePack) {
      if (Busy || !ready || !Installed() || modalResult != null) return;
      if (!Environment.Is64BitOperatingSystem) {
        await Info(voicePack ? "语音包暂不可用" : "模型暂不可用",
          voicePack ? "普通话离线语音包需要 64 位 Windows。" : "离线校正模型需要 64 位 Windows。");
        return;
      }
      await FlushQueuedSettings();
      if (Busy || !Installed() || modalResult != null) return;
      if (voicePack ? VoiceOptions.FindModelDirectory(rimeDir) != null
                    : VoiceOptions.FindFinalizerDirectory(rimeDir, model) != null) {
        RefreshVoice(content);
        return;
      }

      var job = new VoiceDownloadJob {
        Model = model,
        Name = voicePack ? "语音包" : (model == VoiceOptions.SenseVoice ? "SenseVoice 模型" : "X-ASR 模型"),
        VoicePack = voicePack,
        HoldsBusy = true
      };
      voiceDownloadJob = job;
      Busy = true;
      EnableDictionaryControls(false);
      SetVoiceControlsEnabled(false);
      HideNotice();
      OpenVoiceDownloadProgress(job);

      string failure = null;
      bool canceled = false;
      try {
        string action = voicePack ? "download_voice_pack" : "download_voice_model";
        object payload = voicePack ? null : (object)new Dictionary<string, object> { { "model", model } };
        var result = await backend.RunEvents(action, payload, item => Dispatcher.BeginInvoke(new Action(delegate {
          if (voiceDownloadJob != job || (job.CancelRequested && Convert.ToString(item["phase"]) != "cancel")) return;
          job.Progress = item;
          if (!job.Background && job.View != null) job.View.Report(item);
        })), job.Cancellation.Token);
        if (!Convert.ToBoolean(result["ok"])) failure = Convert.ToString(result["message"]);
      } catch (OperationCanceledException) { canceled = true; }
        catch (Exception error) { failure = error.Message; }

      bool readyNow = voicePack
        ? VoiceOptions.FindModelDirectory(rimeDir) != null
        : VoiceOptions.FindFinalizerDirectory(rimeDir, model) != null;
      if (!readyNow && !canceled && String.IsNullOrWhiteSpace(failure))
        failure = "下载结束，但模型文件未通过完整性检查。";
      bool foreground = !job.Background && modalResult != null && job.Dialog == modalResult.Task;
      if (job.CancelButton != null) job.CancelButton.IsEnabled = false;
      if (modalResult != null && job.Dialog == modalResult.Task) {
        await Dismiss(readyNow);
        await job.Dialog;
      }

      voiceDownloadJob = null;
      job.Cancellation.Dispose();
      if (job.HoldsBusy) {
        Busy = false;
        EnableDictionaryControls(true);
        SetVoiceControlsEnabled(true);
      }
      RefreshVoice(content);
      PruneButtons();

      if (readyNow) {
        ShowNotice(voicePack ? "语音包下载完成" : (model == VoiceOptions.SenseVoice ? "SenseVoice 模型已就绪" : "X-ASR 模型已就绪"));
        if (voicePack && VoiceOptions.Read(rimeDir).Enabled && !VoiceOptions.IsRunning(rimeDir)) {
          try { VoiceOptions.Start(appDir); }
          catch (Exception error) { ShowNotice("语音包已就绪，听写启动未完成。 " + error.Message); }
        }
        return;
      }
      if (canceled) { ShowNotice(voicePack ? "已取消语音包下载" : "已取消" + (model == VoiceOptions.SenseVoice ? " SenseVoice" : " X-ASR") + " 下载"); return; }

      if (String.IsNullOrWhiteSpace(failure)) failure = voicePack ? "语音包尚未就绪，请重试。" : "模型尚未就绪，请重试。";
      if (foreground) {
        bool retry = await ShowModal(voicePack ? "语音包下载未完成" : "模型下载未完成", Text(failure, 14, "text"),
          true, null, "重试", "primary", 88);
        if (retry) await DownloadVoiceAsset(content, model, voicePack);
      } else {
        string name = voicePack ? "语音包" : (model == VoiceOptions.SenseVoice ? "SenseVoice 模型" : "X-ASR 模型");
        ShowNotice(name + "下载未完成 · " + failure.Split('\n')[0]);
      }
    }

    private void OpenVoiceDownloadProgress(VoiceDownloadJob job) {
      if (job == null || job != voiceDownloadJob || modalResult != null) return;
      if (!job.HoldsBusy && Busy) {
        ShowNotice("有其他操作正在进行，完成后可查看下载进度");
        return;
      }
      if (!job.HoldsBusy) {
        job.HoldsBusy = true;
        Busy = true;
        EnableDictionaryControls(false);
        SetVoiceControlsEnabled(false);
      }
      job.Background = false;
      RefreshVoiceDownloadButtons();
      job.View = new UpdateProgressView(this, "正在准备 " + job.Name + "…");
      if (job.Progress != null) job.View.Report(job.Progress);
      job.Dialog = ShowModal("正在下载 " + job.Name, job.View.Body, false, null, confirmText: null, configureActions: actions => {
        job.CancelButton = Btn(job.CancelRequested ? "正在取消" : "取消", delegate { CancelVoiceDownload(job); }, 64, "text", null, false, 40);
        job.CancelButton.IsEnabled = !job.CancelRequested;
        actions.Children.Add(job.CancelButton);
        var background = Btn("后台下载", async delegate {
          if (job.CancelRequested || voiceDownloadJob != job) return;
          job.Background = true;
          if (job.HoldsBusy) {
            job.HoldsBusy = false;
            Busy = false;
            EnableDictionaryControls(true);
            SetVoiceControlsEnabled(true);
          }
          RefreshVoiceDownloadButtons();
          await Dismiss(true);
        }, 108, "secondary", null, false, 40);
        background.Margin = new Thickness(8, 0, 0, 0);
        background.IsEnabled = !job.CancelRequested;
        actions.Children.Add(background);
      });
    }

    private void CancelVoiceDownload(VoiceDownloadJob job) {
      if (job == null || job != voiceDownloadJob || job.CancelRequested) return;
      job.CancelRequested = true;
      if (job.CancelButton != null) job.CancelButton.IsEnabled = false;
      if (job.View != null) job.View.Report(new Dictionary<string, object> { { "phase", "cancel" }, { "message", "正在取消下载…" } });
      job.Cancellation.Cancel();
    }

    private bool VoiceDownloadMatches(string model, bool voicePack) {
      return voiceDownloadJob != null && voiceDownloadJob.VoicePack == voicePack &&
        (voicePack || String.Equals(voiceDownloadJob.Model, model, StringComparison.Ordinal));
    }

    private void RefreshVoiceDownloadButtons() {
      bool packDownloading = VoiceDownloadMatches(null, true);
      bool background = voiceDownloadJob != null && voiceDownloadJob.Background;
      if (voicePackDownloadButton != null) {
        voicePackDownloadButton.Visibility = packDownloading ? Visibility.Collapsed : Visibility.Visible;
        voicePackDownloadButton.IsEnabled = !Busy && Installed();
      }
      if (voicePackProgressButton != null) {
        voicePackProgressButton.Visibility = packDownloading && background ? Visibility.Visible : Visibility.Collapsed;
        voicePackProgressButton.IsEnabled = packDownloading && background;
      }
      if (refreshVoiceFinalizer != null) refreshVoiceFinalizer();
    }

    private void SetVoiceControlsEnabled(bool enabled) {
      foreach (var control in voiceControls)
        if (control != null) control.IsEnabled = enabled && Installed();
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
      if (ShowMobilePairingButton) button.Margin = new Thickness(0, 0, 5, 0);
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
      VoiceSmtcMediaSession smtcCapture = null;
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
      const string editHint = "支持F1-0、Ctrl/Alt组合键、单独左右Ctrl/Alt及耳机媒体键";
      var hint = Text(editHint, 13, "muted");
      hint.Margin = new Thickness(0, 9, 0, 0);
      content.Children.Add(hint);
      Action finishCapture = null;
      Action startCapture = delegate {
        if (smtcCapture != null) { smtcCapture.Dispose(); smtcCapture = null; }
        capturing = true;
        input.Text = "请按快捷键…";
        surface.Stroke = BrushOf("outline");
        try {
          smtcCapture = new VoiceSmtcMediaSession(delegate(int key) {
            Dispatcher.BeginInvoke(new Action(delegate {
              if (!capturing || !VoiceOptions.IsMediaKey(key)) return;
              chosen = current.WithShortcut(key, 0);
              finishCapture();
            }));
          });
          smtcCapture.Start();
        } catch {
          if (smtcCapture != null) { smtcCapture.Dispose(); smtcCapture = null; }
          hint.Text = "未能捕获耳机媒体键，请再试一次。";
        }
      };
      finishCapture = delegate {
        capturing = false;
        if (smtcCapture != null) { smtcCapture.Dispose(); smtcCapture = null; }
        input.Text = chosen.Shortcut;
        surface.Stroke = BrushOf("line");
        hint.Text = editHint;
      };
      input.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs args) {
        input.Focus();
        startCapture();
        args.Handled = true;
      };
      input.PreviewKeyDown += delegate(object sender, KeyEventArgs args) {
        var key = args.Key == Key.System ? args.SystemKey : args.Key;
        if (key == Key.Tab || key == Key.Escape) return;
        if (!capturing) startCapture();
        if (args.IsRepeat) { args.Handled = true; return; }
        if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt) {
          args.Handled = true;
          return;
        }
        if (key == Key.LeftShift || key == Key.RightShift) {
          args.Handled = true;
          hint.Text = "Shift 可和其他键组合；单独 Shift 不支持。";
          return;
        }
        if (key == Key.Enter || key == Key.Space) return;
        args.Handled = true;
        var next = MapVoiceShortcut(current, key, Keyboard.Modifiers);
        if (next == null) {
          int virtualKey = KeyInterop.VirtualKeyFromKey(key);
          hint.Text = VoiceOptions.IsTypingKey(virtualKey) && Keyboard.Modifiers == ModifierKeys.None
            ? "单个字母和数字不能单独设为快捷键，请加 Ctrl 或 Alt。"
            : "支持 F 键、Ctrl/Alt 组合键，以及单独左右 Ctrl/Alt。";
          return;
        }
        chosen = next;
        finishCapture();
      };
      bool accepted;
      var ownerSource = PresentationSource.FromVisual(this) as HwndSource;
      HwndSourceHook appCommandHook = delegate(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled) {
        if (!capturing || message != 0x0319) return IntPtr.Zero;
        long packed = lParam.ToInt64();
        int command = (int)((packed >> 16) & 0x07ff);
        if (command == 0) command = (int)(packed & 0x07ff);
        int key = VoiceKeyboardHook.MediaKeyFromAppCommand(command);
        if (key == 0) return IntPtr.Zero;
        chosen = current.WithShortcut(key, 0);
        finishCapture();
        handled = true;
        return IntPtr.Zero;
      };
      if (ownerSource != null) ownerSource.AddHook(appCommandHook);
      Action<int> captureBareModifier = delegate(int key) {
        Dispatcher.BeginInvoke(new Action(delegate {
          if (!capturing || !VoiceOptions.IsBareModifierKey(key)) return;
          chosen = current.WithShortcut(key, 0);
          finishCapture();
        }));
      };
      try {
        using (var edit = String.IsNullOrEmpty(rimeDir) || qaFolder != null ? null : VoiceOptions.OpenShortcutEditor(rimeDir)) {
          using (var keyboard = new VoiceKeyboardHook(null, delegate(int key) {
            if (!capturing || !VoiceOptions.IsMediaKey(key)) return;
            chosen = current.WithShortcut(key, 0);
            finishCapture();
          }, 0, false, null, true, 0, captureBareModifier, true)) {
            accepted = await ShowModal("选择语音快捷键", content, true, null, "保存", "primary", 78, 360, input);
          }
        }
      } finally {
        if (smtcCapture != null) { smtcCapture.Dispose(); smtcCapture = null; }
        if (ownerSource != null) ownerSource.RemoveHook(appCommandHook);
      }
      if (!accepted) return null;
      return chosen;
    }

    private static VoiceOptions MapVoiceShortcut(VoiceOptions current, Key key, ModifierKeys pressed) {
      if ((pressed & ModifierKeys.Windows) != 0) return null;
      int virtualKey = KeyInterop.VirtualKeyFromKey(key);
      if (VoiceOptions.IsBareModifierKey(virtualKey))
        return current.WithShortcut(virtualKey, 0);
      uint modifiers = 0;
      if ((pressed & ModifierKeys.Control) != 0) modifiers |= VoiceOptions.Control;
      if ((pressed & ModifierKeys.Alt) != 0) modifiers |= VoiceOptions.Alt;
      if ((pressed & ModifierKeys.Shift) != 0) modifiers |= VoiceOptions.Shift;
      return VoiceOptions.IsShortcut(virtualKey, modifiers)
        ? current.WithShortcut(virtualKey, modifiers) : null;
    }
  }
}
