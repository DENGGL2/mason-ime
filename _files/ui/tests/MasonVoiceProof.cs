using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Windows.Threading;
using Mason.Common;

namespace Mason.Voice {
  internal static class VoiceProof {
    private const string Sentence = "今天的天气很好";

    [STAThread]
    private static int Main(string[] args) {
      try {
        switch (args[0]) {
          case "offline": CheckOffline(args[1]); break;
          case "settings": CheckSettings(args[1]); break;
          case "live-pairing": CheckInstalledPairing(args[1], args[2], args[3]); break;
          case "capture": CheckCapture(); break;
          case "target": TargetWindow(args[1]); break;
          case "group-target": TargetWindow(args[1], new GroupEditor()); break;
          case "insert": CheckInsert(args[1]); break;
          case "registered": CheckRegistration(args[1]); break;
          case "shortcut-editor": CheckShortcutEditor(args[1]); break;
          case "stop": VoiceOptions.Stop(args[1]); break;
          default: return 2;
        }
        return 0;
      } catch (Exception error) {
        Console.Error.WriteLine(error);
        return 1;
      }
    }

    private static void Require(bool condition, string message) {
      if (!condition) throw new InvalidOperationException(message);
    }

    private static byte[] FixtureAudio() {
      using (var audio = new MemoryStream())
      using (var synth = new SpeechSynthesizer()) {
        synth.SelectVoice("Microsoft Huihui Desktop");
        synth.SetOutputToAudioStream(audio, new SpeechAudioFormatInfo(VoiceCapture.SampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        synth.Speak(Sentence);
        synth.SetOutputToNull();
        return audio.ToArray();
      }
    }

    private static void CheckOffline(string folder) {
      Directory.CreateDirectory(folder);
      Require(!VoiceOptions.Read(folder).Enabled, "The blank setup enabled the microphone shortcut.");
      var hold = new VoiceOptions(true, VoiceTrigger.Hold, 'H', VoiceOptions.Control | VoiceOptions.Alt);
      hold.Save(folder);
      var loaded = VoiceOptions.Read(folder);
      Require(loaded.Enabled && loaded.Trigger == VoiceTrigger.Hold && loaded.Shortcut == "Ctrl+Alt+H", "Unable to save the hold chord.");
      Require(loaded.ActionFor(false, true, true) == VoiceShortcutAction.Start, "Holding the chord did not start listening.");
      Require(loaded.ActionFor(true, false, true) == VoiceShortcutAction.None, "The held chord stopped before release.");
      Require(loaded.ActionFor(true, false, false) == VoiceShortcutAction.Stop, "Releasing the chord did not end listening.");
      Require(loaded.ActionFor(false, true, false) == VoiceShortcutAction.None, "A released chord opened the microphone.");
      new VoiceOptions(true, VoiceTrigger.Tap, 0x78, 0).Save(folder);
      loaded = VoiceOptions.Read(folder);
      Require(loaded.Enabled && loaded.Trigger == VoiceTrigger.Tap && loaded.Shortcut == "F9", "Unable to save the tap key.");
      Require(loaded.ActionFor(false, true, false) == VoiceShortcutAction.Start, "The first tap did not start listening.");
      Require(loaded.ActionFor(true, false, false) == VoiceShortcutAction.None, "Releasing the tap stopped listening.");
      Require(loaded.ActionFor(true, true, false) == VoiceShortcutAction.Stop, "The second tap did not end listening.");
      Require(VoiceOptions.IsShortcut('A', 0) && !VoiceOptions.IsShortcut(0x7b, 0) && VoiceOptions.IsMediaKey(0xb3), "A single key or headset media button was rejected.");
      VoiceOptions.Default.Save(folder);
      Require(!VoiceOptions.Read(folder).Enabled, "The reset did not turn voice input off.");
      Require(MandarinSpeech.IsInstalled(), "The system recognizer is unavailable.");
      var recognized = MandarinSpeech.Recognize(FixtureAudio(), CancellationToken.None).GetAwaiter().GetResult();
      Require(recognized.TrimEnd('。', '.') == Sentence, "Mandarin fixture result: " + recognized);
      Console.WriteLine("Checked both shortcut state transitions and settings, and recognized the synthesized Mandarin sentence locally.");
    }

    private static void CheckSettings(string executable) {
      var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
      var assembly = Assembly.LoadFrom(executable);
      var type = assembly.GetType("Mason.SettingsWindow", true);
      var window = (Window)Activator.CreateInstance(type, new object[] { new string[0] });
      try {
        var controls = Elements(window).ToList();
        var labels = controls.OfType<TextBlock>().Select(label => label.Text).ToList();
        int fuzzy = labels.IndexOf("模糊音"), voice = labels.IndexOf("语音输入"), punctuation = labels.IndexOf("中英标点自适应");
        Require(fuzzy >= 0 && fuzzy < voice && voice < punctuation, "The voice card is not directly after fuzzy input.");
        Require(labels.Contains("短按切换") && labels.Contains("按住说话") && labels.Contains("选择快捷键") && labels.Contains("F9"),
          "Missing voice card buttons.");
        Require(controls.OfType<System.Windows.Controls.Primitives.ToggleButton>().Any(button =>
          AutomationProperties.GetName(button) == "语音输入" && button.IsChecked == false), "The voice switch should start off.");
        var mic = controls.OfType<Button>().Single(button => AutomationProperties.GetName(button).StartsWith("麦克风"));
        var dot = Elements(mic).OfType<Ellipse>().Single();
        var indication = ((SolidColorBrush)dot.Fill).Color;
        Require(indication == Color.FromRgb(0x27, 0xA4, 0x61) || indication == Color.FromRgb(0xDC, 0x43, 0x50),
          "The microphone status is not green or red.");
        var phone = controls.OfType<Button>().Single(button => AutomationProperties.GetName(button) == "连接 Mason 手机版");
        Require(Elements(mic).OfType<System.Windows.Shapes.Path>().Any() &&
          Elements(phone).OfType<System.Windows.Shapes.Path>().Any(), "The supplied vector icons are missing.");
        CheckShortcutChooser(window, type);
        CheckVoicePanels(window, type);
      } finally { window.Close(); }
      Console.WriteLine("PASS: vector status icons, microphone notice, rounded shortcut entry, Ctrl+F9 mapping, and in-settings pairing.");
    }

    private static void CheckShortcutChooser(Window window, Type type) {
      SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
      var binding = BindingFlags.Instance | BindingFlags.NonPublic;
      string folder = Path.GetDirectoryName(typeof(VoiceProof).Assembly.Location);
      type.GetField("rimeDir", binding).SetValue(window, folder);
      type.GetField("weaselDir", binding).SetValue(window, folder);
      type.GetField("qaFolder", binding).SetValue(window, folder);
      type.GetField("ready", binding).SetValue(window, true);
      type.GetMethod("BuildContent", binding).Invoke(window, null);
      Func<string, Button> button = label => Elements(window).OfType<Button>().First(item => AutomationProperties.GetName(item) == label);
      Action<string> click = label => button(label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      click("选择快捷键");
      var overlay = (Grid)type.GetField("overlay", binding).GetValue(window);
      var input = Elements(overlay).OfType<TextBox>().Single();
      Require(input.Text == "F9" && !Elements(overlay).OfType<ComboBox>().Any(), "The rounded field did not replace the shortcut selector.");
      Require(Elements(overlay).OfType<Button>().Count() == 2, "Extra modifier buttons are present.");
      using (var source = new HwndSource(new HwndSourceParameters("Mason shortcut proof") { WindowStyle = unchecked((int)0x80000000) })) {
        input.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.F8) {
          RoutedEvent = Keyboard.PreviewKeyDownEvent
        });
      }
      Require(input.Text == "F8", "The rounded field did not capture the pressed key.");
      var model = type.Assembly.GetType("Mason.Common.VoiceOptions");
      var original = model.GetProperty("Default", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null, null);
      var map = type.GetMethod("MapVoiceShortcut", BindingFlags.NonPublic | BindingFlags.Static);
      var chord = map.Invoke(null, new[] { original, (object)Key.F9, ModifierKeys.Control });
      Require((string)model.GetProperty("Shortcut", binding).GetValue(chord, null) == "Ctrl+F9", "Ctrl+F9 did not map to the displayed chord.");
      var plain = map.Invoke(null, new[] { original, (object)Key.H, ModifierKeys.None });
      Require(plain != null && (string)model.GetProperty("Shortcut", binding).GetValue(plain, null) == "H", "A single letter could not be selected.");
      var media = map.Invoke(null, new[] { original, (object)Key.MediaPlayPause, ModifierKeys.None });
      Require(media != null && (string)model.GetProperty("Shortcut", binding).GetValue(media, null) == "播放/暂停", "A headset media button could not be selected.");
      click("保存");
      Pump(520);
      Require(Elements(window).OfType<TextBlock>().Any(item => item.Text == "F8"), "The card did not show the captured shortcut.");
    }

    private static void CheckShortcutEditor(string profile) {
      var options = VoiceOptions.Read(profile);
      Require(options.Enabled, "The proof profile must enable its shortcut.");
      for (int attempt = 0; attempt < 28 && options.IsAvailable(); attempt++) Thread.Sleep(125);
      Require(VoiceOptions.IsRunning(profile) && !options.IsAvailable(), "The proof hotkey must be registered before editing.");
      using (VoiceOptions.OpenShortcutEditor(profile)) {
        for (int attempt = 0; attempt < 20 && !options.IsAvailable(); attempt++) Thread.Sleep(65);
        Require(options.IsAvailable(), "The voice helper continued to reserve the shortcut during capture.");
      }
      for (int attempt = 0; attempt < 20 && options.IsAvailable(); attempt++) Thread.Sleep(65);
      Require(!options.IsAvailable(), "The voice helper did not resume the shortcut after editing.");
      Console.WriteLine("PASS: the current global shortcut is released in the editor and restored when it closes.");
    }

    private static void CheckVoicePanels(Window window, Type type) {
      var binding = BindingFlags.Instance | BindingFlags.NonPublic;
      var notice = (TextBlock)type.GetField("noticeLabel", binding).GetValue(window);
      Elements(window).OfType<Button>().Single(button => AutomationProperties.GetName(button).StartsWith("麦克风"))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      Require(notice.Text == "正在检测麦克风…", "Detection did not show the settings notice.");
      Pump(540);
      Require(notice.Text == "检测到麦克风" || notice.Text == "未检测到麦克风", "No microphone detection result was shown.");
      Elements(window).OfType<Button>().Single(button => AutomationProperties.GetName(button) == "连接 Mason 手机版")
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      var overlay = (Grid)type.GetField("overlay", binding).GetValue(window);
      Require(overlay.Visibility == Visibility.Visible && Application.Current.Windows.Count == 1,
        "Phone pairing did not use the settings overlay.");
      Require(Elements(overlay).OfType<Image>().Count() == 1 && !Elements(overlay).OfType<CheckBox>().Any(),
        "The QR is missing or an extra reception switch is present.");
      Require(Elements(overlay).OfType<TextBlock>().Any(label => label.Text.StartsWith("局域网")) &&
        Elements(overlay).OfType<TextBlock>().Any(label => label.Text.StartsWith("蓝牙")), "Both connection statuses must be visible.");
      Elements(overlay).OfType<Button>().Single(button => AutomationProperties.GetName(button) == "关闭")
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      Pump(520);
    }

    private static void CheckInstalledPairing(string executable, string appRoot, string profile) {
      var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
      SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
      var type = Assembly.LoadFrom(executable).GetType("Mason.SettingsWindow", true);
      var binding = BindingFlags.Instance | BindingFlags.NonPublic;
      var window = (Window)Activator.CreateInstance(type, new object[] { new string[0] });
      try {
        type.GetField("appDir", binding).SetValue(window, appRoot);
        type.GetField("rimeDir", binding).SetValue(window, profile);
        type.GetField("ready", binding).SetValue(window, true);
        type.GetMethod("ShowMobilePairing", binding).Invoke(window, null);
        var overlay = (Grid)type.GetField("overlay", binding).GetValue(window);
        var image = Elements(overlay).OfType<Image>().Single();
        for (int i = 0; i < 12 && image.Source == null; i++) Pump(300);
        Require(image.Source != null && Application.Current.Windows.Count == 1,
          "The installed pairing overlay did not render the live receiver QR.");
        Require(Elements(overlay).OfType<TextBlock>().Any(label => label.Text.StartsWith("局域网") && !label.Text.Contains("检测")) &&
          Elements(overlay).OfType<TextBlock>().Any(label => label.Text.StartsWith("蓝牙") && !label.Text.Contains("正在检测")),
          "The installed pairing overlay did not display the live status.");
        Elements(overlay).OfType<Button>().Single(button => AutomationProperties.GetName(button) == "关闭")
          .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(520);
      } finally { window.Close(); }
      Console.WriteLine("PASS: the installed settings drew the live receiver QR and status in its own overlay.");
    }

    private static void Pump(int milliseconds) {
      var frame = new DispatcherFrame();
      var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
      timer.Tick += delegate { timer.Stop(); frame.Continue = false; };
      timer.Start();
      Dispatcher.PushFrame(frame);
    }

    private static IEnumerable<DependencyObject> Elements(DependencyObject parent) {
      yield return parent;
      foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        foreach (var element in Elements(child)) yield return element;
    }

    private static void CheckCapture() {
      var input = new VoiceCapture();
      input.Start();
      Thread.Sleep(1800);
      input.Stop();
      Require(input.Audio.Wait(4500), "The default recording device did not finish stopping.");
      Require(input.Ready.GetAwaiter().GetResult(), "The first audio sample did not mark the microphone ready.");
      Require(input.Audio.Result.Length >= VoiceCapture.MinimumBytes, "The default recording device sent only " + input.Audio.Result.Length + " PCM bytes.");
      Console.WriteLine("The default microphone opened and released on stop (" + input.Audio.Result.Length + " PCM bytes).");
    }

    private sealed class GroupEditor : TextBox {
      protected override AutomationPeer OnCreateAutomationPeer() { return new GroupEditorPeer(this); }
    }

    private sealed class GroupEditorPeer : TextBoxAutomationPeer {
      internal GroupEditorPeer(GroupEditor editor) : base(editor) { }
      protected override AutomationControlType GetAutomationControlTypeCore() { return AutomationControlType.Group; }
      public override object GetPattern(PatternInterface pattern) {
        return pattern == PatternInterface.Value ? null : base.GetPattern(pattern);
      }
    }

    private static void TargetWindow(string directory, TextBox input = null) {
      var app = new Application();
      input = input ?? new TextBox();
      var window = new Window {
        Title = "Mason voice proof", Content = input, Width = 260, Height = 70,
        WindowStartupLocation = WindowStartupLocation.Manual, Left = -8000, Top = 0,
        ShowInTaskbar = false, Opacity = 0, Topmost = true
      };
      input.TextChanged += delegate { File.WriteAllText(Path.Combine(directory, "target-text.txt"), input.Text); };
      var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
      DateTime end = DateTime.UtcNow.AddSeconds(25);
      timer.Tick += delegate {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (DateTime.UtcNow >= end || File.Exists(Path.Combine(directory, "target-stop"))) window.Close();
        else if (GetForegroundWindow() == handle && input.IsKeyboardFocused && !File.Exists(Path.Combine(directory, "target-ready")))
          File.WriteAllText(Path.Combine(directory, "target-ready"), handle.ToInt64().ToString());
      };
      window.Loaded += delegate { window.Activate(); input.Focus(); timer.Start(); };
      window.Closed += delegate { timer.Stop(); };
      app.Run(window);
    }

    private static void CheckInsert(string directory) {
      var text = MandarinSpeech.Recognize(FixtureAudio(), CancellationToken.None).GetAwaiter().GetResult();
      var expectedWindow = new IntPtr(Int64.Parse(File.ReadAllText(Path.Combine(directory, "target-ready"))));
      Require(GetForegroundWindow() == expectedWindow, "The disposable editor did not have focus. No input was sent.");
      var target = VoiceTarget.Capture();
      Require(target != null, "The editor was not recognized as an editable field.");
      Require(target.Write(text), "Writing to the proof editor failed.");
      var result = Path.Combine(directory, "target-text.txt");
      for (int i = 0; i < 50 && (!File.Exists(result) || File.ReadAllText(result) != text); i++) Thread.Sleep(30);
      Require(File.Exists(result) && File.ReadAllText(result) == text, "The proof editor did not receive exact Unicode.");
      Console.WriteLine("Recognized Mandarin and wrote the exact Unicode into the disposable text input.");
    }

    private static void CheckRegistration(string directory) {
      var options = VoiceOptions.Read(directory);
      Require(VoiceOptions.IsRunning(directory), "The voice helper did not enter its message loop.");
      Require(!options.IsAvailable(), "The running voice helper did not own " + options.Shortcut + ".");
      Console.WriteLine("The Windows message window registered " + options.Shortcut + ".");
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
  }
}
