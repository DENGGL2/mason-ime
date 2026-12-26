using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Mason.Common {
  internal enum VoiceTrigger { Tap, Hold }
  internal enum VoiceShortcutAction { None, Start, Stop }

  internal sealed class VoiceOptions {
    internal const uint Alt = 1, Control = 2, Shift = 4, NoRepeat = 0x4000;
    internal const int RawHidKeyBase = 0x10000, AppCommandKeyBase = 0x20000;
    internal const int DefaultKey = 0x54; // T
    internal const string Paraformer = "paraformer", NoFinalizer = "none", SenseVoice = "sensevoice", Xasr = "xasr";
    internal readonly bool Enabled;
    internal readonly VoiceTrigger Trigger;
    internal readonly int Key;
    internal readonly uint Modifiers;
    internal readonly bool UsesParaformer, UsesSenseVoice, UsesXasr;
    internal string Finalizer {
      get {
        if (UsesXasr) return Xasr;
        if (UsesSenseVoice) return SenseVoice;
        return NoFinalizer;
      }
    }

    internal VoiceOptions(bool enabled, VoiceTrigger trigger, int key, uint modifiers, string finalizer = SenseVoice)
      : this(enabled, trigger, key, modifiers, true,
        NormalizeFinalizer(finalizer) == SenseVoice,
        NormalizeFinalizer(finalizer) == Xasr) { }

    private VoiceOptions(bool enabled, VoiceTrigger trigger, int key, uint modifiers,
      bool usesParaformer, bool usesSenseVoice, bool usesXasr) {
      if (!IsShortcut(key, modifiers)) throw new ArgumentException("请选择 F 键、Ctrl/Alt 组合键、单独左右 Ctrl/Alt，或耳麦媒体键。");
      Enabled = enabled;
      Trigger = trigger;
      Key = key;
      Modifiers = modifiers;
      UsesParaformer = usesParaformer;
      UsesSenseVoice = usesSenseVoice;
      UsesXasr = usesXasr;
    }

    internal static VoiceOptions Default { get { return new VoiceOptions(false, VoiceTrigger.Tap, DefaultKey, Control); } }
    internal static string PathIn(string directory) { return Path.Combine(directory, "mason-voice.json"); }
    internal bool HasAnyRecognizer { get { return UsesParaformer || UsesSenseVoice || UsesXasr; } }
    internal bool HasOfflineFinalizer { get { return UsesSenseVoice || UsesXasr; } }
    internal string[] RecognitionModes {
      get {
        var modes = new System.Collections.Generic.List<string>();
        if (UsesParaformer) modes.Add(Paraformer);
        if (UsesSenseVoice) modes.Add(SenseVoice);
        if (UsesXasr) modes.Add(Xasr);
        return modes.ToArray();
      }
    }

    internal bool UsesRecognizer(string model) {
      if (model == Paraformer) return UsesParaformer;
      if (model == SenseVoice) return UsesSenseVoice;
      if (model == Xasr) return UsesXasr;
      return false;
    }

    internal VoiceOptions WithRecognizer(string model, bool selected) {
      bool paraformer = UsesParaformer, senseVoice = UsesSenseVoice, xasr = UsesXasr;
      if (model == Paraformer) paraformer = selected;
      else if (model == SenseVoice) senseVoice = selected;
      else if (model == Xasr) xasr = selected;
      else throw new ArgumentException("不支持的语音识别模式。", "model");
      return new VoiceOptions(Enabled, Trigger, Key, Modifiers, paraformer, senseVoice, xasr);
    }

    internal bool SameRecognitionModes(VoiceOptions other) {
      return other != null && UsesParaformer == other.UsesParaformer &&
        UsesSenseVoice == other.UsesSenseVoice && UsesXasr == other.UsesXasr;
    }

    internal VoiceOptions WithEnabled(bool enabled) {
      return new VoiceOptions(enabled, Trigger, Key, Modifiers, UsesParaformer, UsesSenseVoice, UsesXasr);
    }

    internal VoiceOptions WithTrigger(VoiceTrigger trigger) {
      return new VoiceOptions(Enabled, trigger, Key, Modifiers, UsesParaformer, UsesSenseVoice, UsesXasr);
    }

    internal VoiceOptions WithShortcut(int key, uint modifiers) {
      return new VoiceOptions(Enabled, Trigger, key, modifiers, UsesParaformer, UsesSenseVoice, UsesXasr);
    }

    private const string PreferredModelFolder = "voice-model-paraformer";
    private const string LegacyModelFolder = "voice-model";
    private const string SenseVoiceModelFolder = "voice-model-sensevoice";
    private const string XasrModelFolder = "voice-model-xasr";
    private static readonly string[] ParaformerModelFiles = {
      "encoder.int8.onnx", "decoder.int8.onnx", "tokens.txt",
      "sherpa-onnx-c-api.dll", "onnxruntime.dll", "onnxruntime_providers_shared.dll"
    };
    private static readonly string[] LegacyModelFiles = {
      "encoder.int8.onnx", "decoder.onnx", "joiner.int8.onnx", "tokens.txt",
      "sherpa-onnx-c-api.dll", "onnxruntime.dll", "onnxruntime_providers_shared.dll"
    };
    private static readonly string[] SenseVoiceModelFiles = { "model.int8.onnx", "tokens.txt" };
    private static readonly string[] XasrModelFiles = {
      "encoder-epoch-99-avg-1.int8.onnx", "decoder-epoch-99-avg-1.onnx",
      "joiner-epoch-99-avg-1.int8.onnx", "tokens.txt", "bpe.model"
    };

    internal static string NormalizeFinalizer(string value) {
      return value == NoFinalizer || value == Xasr ? value : SenseVoice;
    }

    internal static string FindModelDirectory(string profile) {
      if (!Environment.Is64BitOperatingSystem) return null;
      if (!String.IsNullOrEmpty(profile)) {
        var preferred = Path.Combine(profile, PreferredModelFolder);
        if (ModelExists(preferred, ParaformerModelFiles)) return preferred;
        var legacy = Path.Combine(profile, LegacyModelFolder);
        if (ModelExists(legacy, LegacyModelFiles)) return legacy;
      }
      string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
      var bundledPreferred = Path.Combine(baseDirectory, PreferredModelFolder);
      if (ModelExists(bundledPreferred, ParaformerModelFiles)) return bundledPreferred;
      var bundledLegacy = Path.Combine(baseDirectory, LegacyModelFolder);
      return ModelExists(bundledLegacy, LegacyModelFiles) ? bundledLegacy : null;
    }

    internal static string FindFinalizerDirectory(string profile, string finalizer) {
      if (!Environment.Is64BitOperatingSystem) return null;
      string folder;
      string[] names;
      if (NormalizeFinalizer(finalizer) == SenseVoice) { folder = SenseVoiceModelFolder; names = SenseVoiceModelFiles; }
      else if (NormalizeFinalizer(finalizer) == Xasr) { folder = XasrModelFolder; names = XasrModelFiles; }
      else return null;
      if (!String.IsNullOrEmpty(profile)) {
        var path = Path.Combine(profile, folder);
        if (ModelExists(path, names)) return path;
      }
      var bundled = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, folder);
      return ModelExists(bundled, names) ? bundled : null;
    }

    private static bool ModelExists(string root, string[] names) {
      try {
        foreach (string name in names) {
          var file = new FileInfo(Path.Combine(root, name));
          if (!file.Exists || file.Length == 0) return false;
        }
        return true;
      } catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static bool IsShortcut(int key, uint modifiers) {
      if ((modifiers & ~(Alt | Control | Shift)) != 0) return false;
      if (IsMediaKey(key)) return modifiers == 0;
      if (IsBareModifierKey(key)) return modifiers == 0;
      // F12 is reserved by Windows. Mason uses F24 internally.
      if ((key >= 0x70 && key <= 0x7a) || (key >= 0x7c && key <= 0x86)) return true;
      bool character = (key >= 'A' && key <= 'Z') || (key >= '0' && key <= '9');
      return character && (modifiers & (Control | Alt)) != 0;
    }

    internal static bool IsMediaKey(int key) {
      return (key >= 0xa6 && key <= 0xb7) || IsRawHidMediaKey(key) || IsAppCommandKey(key);
    }
    internal static bool IsRawHidMediaKey(int key) { return key > RawHidKeyBase && key <= RawHidKeyBase + 0xffff; }
    internal static bool IsAppCommandKey(int key) { return key > AppCommandKeyBase && key <= AppCommandKeyBase + 0x07ff; }
    internal static int RawHidKey(ushort usage) { return RawHidKeyBase + usage; }
    internal static int AppCommandKey(int command) { return AppCommandKeyBase + command; }
    internal static bool IsBareModifierKey(int key) { return key >= 0xa2 && key <= 0xa5; }
    internal static bool IsTypingKey(int key) { return (key >= 'A' && key <= 'Z') || (key >= '0' && key <= '9'); }
    internal bool UsesKeyboardHook { get { return Modifiers == 0 && (IsMediaKey(Key) || IsBareModifierKey(Key)); } }
    internal bool UsesSmtcMediaSession { get { return IsSmtcShortcutKey(Key); } }
    internal static bool IsSmtcShortcutKey(int key) { return key == 0xb0 || key == 0xb1 || key == 0xb2 || key == 0xb3; }

    internal static string KeyName(int key) {
      if (IsRawHidMediaKey(key)) return "耳机按键 (HID 0x" + (key - RawHidKeyBase).ToString("X4") + ")";
      if (IsAppCommandKey(key)) return "系统媒体命令 " + (key - AppCommandKeyBase).ToString(CultureInfo.InvariantCulture);
      switch (key) {
        case 0xa2: return "左 Ctrl";
        case 0xa3: return "右 Ctrl";
        case 0xa4: return "左 Alt";
        case 0xa5: return "右 Alt";
        case 0xa6: return "浏览器后退";
        case 0xa7: return "浏览器前进";
        case 0xa8: return "浏览器刷新";
        case 0xa9: return "浏览器停止";
        case 0xaa: return "浏览器搜索";
        case 0xab: return "浏览器收藏";
        case 0xac: return "浏览器主页";
        case 0xad: return "音量静音";
        case 0xae: return "音量减";
        case 0xaf: return "音量加";
        case 0xb0: return "特殊键：下一曲";
        case 0xb1: return "特殊键：上一曲";
        case 0xb2: return "特殊键：停止播放";
        case 0xb3: return "特殊键：暂停/播放";
        case 0xb4: return "邮件";
        case 0xb5: return "媒体播放器";
        case 0xb6: return "应用键 1";
        case 0xb7: return "应用键 2";
      }
      if ((key >= 0x70 && key <= 0x7a) || (key >= 0x7c && key <= 0x86))
        return "F" + (key - 0x6f).ToString(CultureInfo.InvariantCulture);
      return ((char)key).ToString();
    }

    internal string Shortcut {
      get {
        return ((Modifiers & Control) != 0 ? "Ctrl+" : "") + ((Modifiers & Alt) != 0 ? "Alt+" : "") +
          ((Modifiers & Shift) != 0 ? "Shift+" : "") + KeyName(Key);
      }
    }

    internal bool SameShortcut(VoiceOptions other) {
      return other != null && Key == other.Key && Modifiers == other.Modifiers;
    }

    internal static VoiceOptions Read(string directory) {
      if (String.IsNullOrEmpty(directory)) return Default;
      try {
        string path = PathIn(directory);
        if (!File.Exists(path)) return Default;
        var json = new JavaScriptSerializer { MaxJsonLength = 2048 };
        var saved = json.Deserialize<Stored>(File.ReadAllText(path, Encoding.UTF8));
        if (saved == null || (saved.trigger != "tap" && saved.trigger != "hold")) return Default;
        var trigger = saved.trigger == "hold" ? VoiceTrigger.Hold : VoiceTrigger.Tap;
        if (saved.recognizers != null) {
          return new VoiceOptions(saved.enabled, trigger, saved.key, saved.modifiers,
            Contains(saved.recognizers, Paraformer), Contains(saved.recognizers, SenseVoice), Contains(saved.recognizers, Xasr));
        }
        // Older Mason versions stored only one finalizer. Keep their selection while
        // enabling the streaming Paraformer that has always supplied live text.
        return new VoiceOptions(saved.enabled, trigger, saved.key, saved.modifiers, saved.finalizer);
      } catch (IOException) { return Default; }
        catch (UnauthorizedAccessException) { return Default; }
        catch (InvalidOperationException) { return Default; }
        catch (ArgumentException) { return Default; }
    }

    internal void Save(string directory) {
      string path = PathIn(directory);
      string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
      var saved = new Stored { enabled = Enabled, trigger = Trigger == VoiceTrigger.Hold ? "hold" : "tap",
        key = Key, modifiers = Modifiers, finalizer = Finalizer, recognizers = RecognitionModes };
      try {
        File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(saved), new UTF8Encoding(false));
        if (File.Exists(path)) File.Replace(temporary, path, null);
        else File.Move(temporary, path);
      } finally {
        if (File.Exists(temporary)) File.Delete(temporary);
      }
    }

    private sealed class Stored {
      public bool enabled { get; set; }
      public string trigger { get; set; }
      public int key { get; set; }
      public uint modifiers { get; set; }
      public string finalizer { get; set; }
      public string[] recognizers { get; set; }
    }

    private static bool Contains(string[] values, string expected) {
      if (values == null) return false;
      foreach (string value in values)
        if (String.Equals(value, expected, StringComparison.Ordinal)) return true;
      return false;
    }

    internal static string InstanceName(string directory) {
      using (var hash = SHA256.Create()) {
        var value = Path.GetFullPath(directory).TrimEnd('\\', '/').ToUpperInvariant();
        return @"Local\MasonVoice-" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value)), 0, 16).Replace("-", "");
      }
    }

    internal static void Stop(string directory) {
      EventWaitHandle signal;
      if (!String.IsNullOrEmpty(directory) && EventWaitHandle.TryOpenExisting(InstanceName(directory) + "-Stop", out signal))
        using (signal) signal.Set();
    }

    internal static bool IsRunning(string directory) {
      EventWaitHandle signal;
      if (!EventWaitHandle.TryOpenExisting(InstanceName(directory) + "-Stop", out signal)) return false;
      using (signal) return true;
    }

    internal static Mutex OpenShortcutEditor(string directory) {
      return new Mutex(false, InstanceName(directory) + "-ShortcutEditor");
    }

    internal static bool ShortcutBeingEdited(string directory) {
      Mutex editor;
      if (!Mutex.TryOpenExisting(InstanceName(directory) + "-ShortcutEditor", out editor)) return false;
      using (editor) return true;
    }

    internal static void Start(string app) {
      string executable = MasonPaths.RuntimeFile(app, "ui", "Mason.Voice.exe");
      if (!File.Exists(executable)) throw new FileNotFoundException("语音输入组件尚未安装。", executable);
      string directory = Path.GetFullPath(MasonPaths.UserData(app)).TrimEnd('\\', '/');
      using (Process.Start(new ProcessStartInfo(executable, "\"" + directory + "\"") {
        UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable)
      })) { }
    }

    internal bool IsAvailable() {
      if (UsesSmtcMediaSession) return true;
      if (UsesKeyboardHook) {
        using (var hookProbe = new VoiceKeyboardHook(null, null, IsBareModifierKey(Key) ? Key : 0,
          Trigger == VoiceTrigger.Hold && IsBareModifierKey(Key), null, false, IsMediaKey(Key) ? Key : 0))
          if (IsBareModifierKey(Key)) return hookProbe.KeyboardHookInstalled;
          else if (IsRawHidMediaKey(Key)) return hookProbe.RawInputAvailable;
          else if (IsAppCommandKey(Key)) return hookProbe.ShellHookAvailable;
          else return hookProbe.MediaInputAvailable;
      }
      const int probe = 0x4d01;
      if (!RegisterHotKey(IntPtr.Zero, probe, Modifiers | NoRepeat, (uint)Key)) return false;
      UnregisterHotKey(IntPtr.Zero, probe);
      return true;
    }

    internal bool IsDown() {
      return Down(Key) && ((Modifiers & Control) == 0 || Down(0x11)) &&
        ((Modifiers & Alt) == 0 || Down(0x12)) && ((Modifiers & Shift) == 0 || Down(0x10));
    }

    internal VoiceShortcutAction ActionFor(bool recording, bool pressed, bool shortcutDown) {
      if (pressed) {
        if (recording) return Trigger == VoiceTrigger.Tap ? VoiceShortcutAction.Stop : VoiceShortcutAction.None;
        return Trigger == VoiceTrigger.Tap || shortcutDown ? VoiceShortcutAction.Start : VoiceShortcutAction.None;
      }
      return recording && Trigger == VoiceTrigger.Hold && !shortcutDown ? VoiceShortcutAction.Stop : VoiceShortcutAction.None;
    }

    internal static bool ModifierDown {
      get { return Down(0x10) || Down(0x11) || Down(0x12) || Down(0x5b) || Down(0x5c); }
    }

    private static bool Down(int key) { return (GetAsyncKeyState(key) & 0x8000) != 0; }
    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
  }
}
