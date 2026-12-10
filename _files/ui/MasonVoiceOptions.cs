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
    internal const int DefaultKey = 0x78; // F9
    internal readonly bool Enabled;
    internal readonly VoiceTrigger Trigger;
    internal readonly int Key;
    internal readonly uint Modifiers;

    internal VoiceOptions(bool enabled, VoiceTrigger trigger, int key, uint modifiers) {
      if (!IsShortcut(key, modifiers)) throw new ArgumentException("请选择 F 键，或为字母、数字加上 Ctrl 或 Alt。");
      Enabled = enabled;
      Trigger = trigger;
      Key = key;
      Modifiers = modifiers;
    }

    internal static VoiceOptions Default { get { return new VoiceOptions(false, VoiceTrigger.Tap, DefaultKey, 0); } }
    internal static string PathIn(string directory) { return Path.Combine(directory, "mason-voice.json"); }

    private const string ModelFolder = "voice-model";
    private static readonly string[] ModelFiles = {
      "encoder.int8.onnx", "decoder.onnx", "joiner.int8.onnx", "tokens.txt",
      "sherpa-onnx-c-api.dll", "onnxruntime.dll", "onnxruntime_providers_shared.dll"
    };

    internal static string FindModelDirectory(string profile) {
      if (!Environment.Is64BitOperatingSystem) return null;
      if (!String.IsNullOrEmpty(profile)) {
        var downloaded = Path.Combine(profile, ModelFolder);
        if (ModelExists(downloaded)) return downloaded;
      }
      var bundled = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ModelFolder);
      return ModelExists(bundled) ? bundled : null;
    }

    private static bool ModelExists(string root) {
      try {
        foreach (string name in ModelFiles) {
          var file = new FileInfo(Path.Combine(root, name));
          if (!file.Exists || file.Length == 0) return false;
        }
        return true;
      } catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static bool IsShortcut(int key, uint modifiers) {
      if ((modifiers & ~(Alt | Control | Shift)) != 0) return false;
      // F12 is reserved by Windows. Mason uses F24 internally.
      if ((key >= 0x70 && key <= 0x7a) || (key >= 0x7c && key <= 0x86)) return true;
      bool typed = (key >= 'A' && key <= 'Z') || (key >= '0' && key <= '9');
      return typed && (modifiers & (Control | Alt)) != 0;
    }

    internal static string KeyName(int key) {
      return key >= 0x70 ? "F" + (key - 0x6f).ToString(CultureInfo.InvariantCulture) : ((char)key).ToString();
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
        return new VoiceOptions(saved.enabled, saved.trigger == "hold" ? VoiceTrigger.Hold : VoiceTrigger.Tap,
          saved.key, saved.modifiers);
      } catch (IOException) { return Default; }
        catch (UnauthorizedAccessException) { return Default; }
        catch (InvalidOperationException) { return Default; }
        catch (ArgumentException) { return Default; }
    }

    internal void Save(string directory) {
      string path = PathIn(directory);
      string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
      var saved = new Stored { enabled = Enabled, trigger = Trigger == VoiceTrigger.Hold ? "hold" : "tap",
        key = Key, modifiers = Modifiers };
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
