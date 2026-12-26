using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Mason.Common {
  internal sealed class VoiceKeyboardHook : IDisposable {
    private const int LowLevelKeyboard = 13;
    private const int KeyDown = 0x0100, KeyUp = 0x0101, SystemKeyDown = 0x0104, SystemKeyUp = 0x0105;
    private const int RawInputMessage = 0x00ff, AppCommandMessage = 0x0319, HotkeyMessage = 0x0312, ShellAppCommand = 12;
    private const uint RawInput = 0x10000003, RawPreparsedData = 0x20000005, RawDeviceName = 0x20000007;
    private const uint RawInputSink = 0x00000100, RawInputRemove = 0x00000001;
    private const uint HidInput = 0, MaxRawInputBytes = 1024 * 1024;
    private const ushort HidConsumerPage = 0x0c;
    private const int FirstMediaHotkeyId = 0x6d00;
    private static readonly int[] MediaKeys = new int[] {
      0xa6, 0xa7, 0xa8, 0xa9, 0xaa, 0xab, 0xac, 0xad, 0xae,
      0xaf, 0xb0, 0xb1, 0xb2, 0xb3, 0xb4, 0xb5, 0xb6, 0xb7
    };

    private readonly Func<int, bool, bool> handler;
    private readonly Action<int> appCommandHandler;
    private readonly Action<string> diagnostic;
    private readonly Action<int> bareModifierHandler;
    private readonly HookProcedure procedure;
    private readonly HashSet<int> lowLevelDown = new HashSet<int>();
    private readonly HashSet<int> lowLevelSwallowed = new HashSet<int>();
    private readonly Dictionary<int, HashSet<string>> activeSources = new Dictionary<int, HashSet<string>>();
    private readonly HashSet<int> consumed = new HashSet<int>();
    private readonly Dictionary<IntPtr, HashSet<int>> rawDown = new Dictionary<IntPtr, HashSet<int>>();
    private readonly Dictionary<IntPtr, HashSet<ushort>> rawUsageDown = new Dictionary<IntPtr, HashSet<ushort>>();
    private readonly Dictionary<int, int> lastKeyboardEvent = new Dictionary<int, int>();
    private readonly Dictionary<int, int> lastTap = new Dictionary<int, int>();
    private readonly Dictionary<int, string> lastTapSource = new Dictionary<int, string>();
    private readonly Dictionary<int, int> mediaHotkeys = new Dictionary<int, int>();
    private readonly HashSet<int> captureModifiersDown = new HashSet<int>();
    private readonly HashSet<int> captureModifierUsed = new HashSet<int>();
    private readonly int bareModifierKey;
    private readonly bool holdBareModifier;
    private readonly bool captureMediaKeys;
    private readonly bool captureAllMediaKeys;
    private readonly int selectedMediaHotkey;
    private readonly bool captureAllBareModifiers;
    private readonly int requestedMediaHotkeys;
    private readonly DispatcherTimer modifierHoldTimer;
    private IntPtr hook;
    private HwndSource mediaWindow;
    private uint shellMessage;
    private bool shellHookRegistered, rawInputRegistered;
    private bool modifierPending, modifierUsedInChord, modifierHoldTriggered;

    internal VoiceKeyboardHook(Func<int, bool, bool> handler, Action<int> appCommandHandler = null,
      int bareModifierKey = 0, bool holdBareModifier = false, Action<string> diagnostic = null,
      bool captureAllMediaHotkeys = false, int selectedMediaHotkey = 0,
      Action<int> bareModifierHandler = null, bool captureAllBareModifiers = false,
      bool captureSelectedMediaHotkey = false) {
      this.handler = handler;
      this.appCommandHandler = appCommandHandler;
      this.bareModifierKey = VoiceOptions.IsBareModifierKey(bareModifierKey) ? bareModifierKey : 0;
      this.holdBareModifier = holdBareModifier && this.bareModifierKey != 0;
      this.diagnostic = diagnostic;
      this.bareModifierHandler = bareModifierHandler;
      captureAllMediaKeys = captureAllMediaHotkeys;
      captureMediaKeys = captureAllMediaHotkeys || captureSelectedMediaHotkey;
      this.selectedMediaHotkey = selectedMediaHotkey;
      this.captureAllBareModifiers = captureAllBareModifiers;
      requestedMediaHotkeys = captureAllMediaHotkeys ? MediaKeys.Length : IsStandardMediaKey(selectedMediaHotkey) ? 1 : 0;
      procedure = OnKeyboard;
      if (this.holdBareModifier) {
        modifierHoldTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        modifierHoldTimer.Tick += OnModifierHoldTimer;
      }
      try { hook = SetWindowsHookEx(LowLevelKeyboard, procedure, GetModuleHandle(null), 0); }
      catch { hook = IntPtr.Zero; }
      InstallMediaWindow(captureAllMediaHotkeys, selectedMediaHotkey);
      Report("监听通道：" + MediaListeningSummary);
    }

    internal bool KeyboardHookInstalled { get { return hook != IntPtr.Zero; } }
    internal bool ShellHookAvailable { get { return shellHookRegistered; } }
    internal bool RawInputAvailable { get { return rawInputRegistered; } }
    internal bool MediaInputAvailable { get { return KeyboardHookInstalled || shellHookRegistered || rawInputRegistered || mediaHotkeys.Count != 0; } }
    internal bool IsInstalled { get { return MediaInputAvailable; } }
    internal string MediaListeningSummary {
      get {
        var channels = new List<string>();
        if (KeyboardHookInstalled) channels.Add("键盘钩子");
        if (shellHookRegistered) channels.Add("Shell 媒体命令");
        if (rawInputRegistered) channels.Add("HID Consumer Control");
        if (requestedMediaHotkeys > 0)
          channels.Add("全局媒体热键 " + mediaHotkeys.Count.ToString() + "/" + requestedMediaHotkeys.ToString());
        if (channels.Count == 0) return "无可用通道";
        return String.Join("、", channels.ToArray());
      }
    }

    private void InstallMediaWindow(bool registerAllMediaKeys, int selectedMediaHotkey) {
      try {
        mediaWindow = new HwndSource(new HwndSourceParameters("Mason Voice Media Input") {
          WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x80, Width = 0, Height = 0
        });
        mediaWindow.AddHook(WindowMessage);
        shellMessage = RegisterWindowMessage("SHELLHOOK");
        shellHookRegistered = shellMessage != 0 && RegisterShellHookWindow(mediaWindow.Handle);
        var device = new RawInputDevice { UsagePage = 0x0c, Usage = 0x01, Flags = RawInputSink, Target = mediaWindow.Handle };
        rawInputRegistered = RegisterRawInputDevices(ref device, 1, (uint)Marshal.SizeOf(typeof(RawInputDevice)));

        if (registerAllMediaKeys) {
          for (int index = 0; index < MediaKeys.Length; index++) RegisterMediaHotkey(MediaKeys[index], FirstMediaHotkeyId + index);
        } else if (IsStandardMediaKey(selectedMediaHotkey)) {
          RegisterMediaHotkey(selectedMediaHotkey, FirstMediaHotkeyId);
        }
      } catch {
        if (mediaWindow != null) {
          try { mediaWindow.RemoveHook(WindowMessage); } catch { }
          try { mediaWindow.Dispose(); } catch { }
          mediaWindow = null;
        }
        shellHookRegistered = rawInputRegistered = false;
      }
    }

    private void RegisterMediaHotkey(int key, int id) {
      if (mediaWindow == null) return;
      try {
        if (VoiceOptions.RegisterHotKey(mediaWindow.Handle, id, VoiceOptions.NoRepeat, (uint)key))
          mediaHotkeys[id] = key;
      } catch { }
    }

    private static bool IsStandardMediaKey(int key) { return key >= 0xa6 && key <= 0xb7; }

    private IntPtr WindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled) {
      if (message == HotkeyMessage) {
        int key;
        if (mediaHotkeys.TryGetValue(wParam.ToInt32(), out key)) {
          Report("RegisterHotKey 收到 " + VoiceOptions.KeyName(key) + " (VK 0x" + key.ToString("X2") + ")");
          DispatchTap(key, "RegisterHotKey");
          handled = true;
          return IntPtr.Zero;
        }
      }
      if (shellHookRegistered && message == shellMessage && wParam.ToInt32() == ShellAppCommand) {
        int command = DecodeAppCommand(lParam);
        int key = ResolveAppCommand(command, selectedMediaHotkey);
        Report("Shell Hook 收到命令 " + command.ToString() + (key == 0 ? " (未映射)" : " → " + VoiceOptions.KeyName(key)));
        if (key != 0) DispatchTap(key, "Shell Hook");
        handled = true;
        return IntPtr.Zero;
      }
      if (message == AppCommandMessage) {
        int command = DecodeAppCommand(lParam);
        int key = ResolveAppCommand(command, selectedMediaHotkey);
        Report("WM_APPCOMMAND 收到命令 " + command.ToString() + (key == 0 ? " (未映射)" : " → " + VoiceOptions.KeyName(key)));
        if (key != 0) {
          DispatchTap(key, "WM_APPCOMMAND");
          handled = true;
          return IntPtr.Zero;
        }
      }
      if (message == RawInputMessage) {
        try { ProcessRawInput(lParam); } catch (Exception error) { Report("HID 读取失败：" + error.GetType().Name); }
        handled = true;
        return DefWindowProc(window, message, wParam, lParam);
      }
      return IntPtr.Zero;
    }

    private void DispatchTap(int key, string source) {
      int now = Environment.TickCount;
      int previous;
      if (lastKeyboardEvent.TryGetValue(key, out previous) && unchecked((uint)(now - previous)) < 90) return;
      string previousSource;
      if (lastTap.TryGetValue(key, out previous) && lastTapSource.TryGetValue(key, out previousSource)) {
        uint elapsed = unchecked((uint)(now - previous));
        uint window = String.Equals(previousSource, source, StringComparison.Ordinal) ? 90u : 140u;
        if (elapsed < window) {
          Report("合并重复媒体事件 source=" + source + " previous=" + previousSource + " elapsed_ms=" + elapsed.ToString());
          return;
        }
      }
      lastTap[key] = now;
      lastTapSource[key] = source;
      try {
        if (appCommandHandler != null) appCommandHandler(key);
        else if (handler != null) handler(key, true);
      } catch { }
    }

    private static int DecodeAppCommand(IntPtr value) {
      long packed = value.ToInt64();
      int command = (int)((packed >> 16) & 0x07ff);
      if (command == 0) command = (int)(packed & 0x07ff);
      return command;
    }

    internal static int ResolveAppCommand(int command, int selected) {
      // A Bluetooth remote can deliver MEDIA_PLAY or MEDIA_PAUSE separately.
      if (selected == 0xb3 && (command == 46 || command == 47)) return selected;
      return MediaKeyFromAppCommand(command);
    }

    internal static int MediaKeyFromAppCommand(int command) {
      switch (command) {
        case 1: return 0xa6;
        case 2: return 0xa7;
        case 3: return 0xa8;
        case 4: return 0xa9;
        case 5: return 0xaa;
        case 6: return 0xab;
        case 7: return 0xac;
        case 8: return 0xad;
        case 9: return 0xae;
        case 10: return 0xaf;
        case 11: return 0xb0;
        case 12: return 0xb1;
        case 13: return 0xb2;
        case 14: return 0xb3;
        case 15: return 0xb4;
        case 16: return 0xb5;
        case 17: return 0xb6;
        case 18: return 0xb7;
        default: return command > 0 && command <= 0x07ff ? VoiceOptions.AppCommandKey(command) : 0;
      }
    }

    private IntPtr OnKeyboard(int code, IntPtr message, IntPtr data) {
      if (code < 0 || data == IntPtr.Zero) return CallNextHookEx(hook, code, message, data);
      int kind = message.ToInt32();
      bool pressed = kind == KeyDown || kind == SystemKeyDown;
      bool released = kind == KeyUp || kind == SystemKeyUp;
      if (!pressed && !released) return CallNextHookEx(hook, code, message, data);

      var input = (KeyboardInput)Marshal.PtrToStructure(data, typeof(KeyboardInput));
      int key = (int)input.VirtualKey;
      if (bareModifierKey != 0 && key == bareModifierKey) {
        ProcessBareModifier(pressed);
        return CallNextHookEx(hook, code, message, data);
      }
      if (captureAllBareModifiers && VoiceOptions.IsBareModifierKey(key)) {
        ProcessCapturedBareModifier(key, pressed);
        return CallNextHookEx(hook, code, message, data);
      }
      if (captureAllBareModifiers && pressed && captureModifiersDown.Count > 0) {
        foreach (int activeModifier in captureModifiersDown) captureModifierUsed.Add(activeModifier);
      }
      if (bareModifierKey != 0 && pressed && modifierPending) {
        modifierUsedInChord = true;
        if (modifierHoldTimer != null) modifierHoldTimer.Stop();
      }
      if (!VoiceOptions.IsMediaKey(key)) return CallNextHookEx(hook, code, message, data);

      const string source = "keyboard";
      if (pressed) {
        if (!lowLevelDown.Add(key)) return lowLevelSwallowed.Contains(key) ? new IntPtr(1) : CallNextHookEx(hook, code, message, data);
        Report("低级键盘钩子收到 " + VoiceOptions.KeyName(key) + " (VK 0x" + key.ToString("X2") + ") 按下");
        bool consume = BeginSource(key, source);
        if (consume) {
          lowLevelSwallowed.Add(key);
          lastKeyboardEvent[key] = Environment.TickCount;
        }
        return consume ? new IntPtr(1) : CallNextHookEx(hook, code, message, data);
      }

      bool wasDown = lowLevelDown.Remove(key);
      bool wasSwallowed = lowLevelSwallowed.Remove(key);
      if (!wasDown) return wasSwallowed ? new IntPtr(1) : CallNextHookEx(hook, code, message, data);
      Report("低级键盘钩子收到 " + VoiceOptions.KeyName(key) + " (VK 0x" + key.ToString("X2") + ") 松开");
      bool consumeRelease = EndSource(key, source);
      return wasSwallowed || consumeRelease ? new IntPtr(1) : CallNextHookEx(hook, code, message, data);
    }

    private void ProcessBareModifier(bool pressed) {
      if (pressed) {
        if (!lowLevelDown.Add(bareModifierKey)) return;
        modifierPending = true;
        modifierUsedInChord = false;
        modifierHoldTriggered = false;
        if (modifierHoldTimer != null) modifierHoldTimer.Start();
        return;
      }

      lowLevelDown.Remove(bareModifierKey);
      if (!modifierPending) return;
      if (modifierHoldTimer != null) modifierHoldTimer.Stop();
      if (!modifierUsedInChord) {
        if (holdBareModifier) {
          if (modifierHoldTriggered) Invoke(bareModifierKey, false, "keyboard");
        } else Invoke(bareModifierKey, true, "keyboard");
      }
      modifierPending = false;
      modifierUsedInChord = false;
      modifierHoldTriggered = false;
    }

    private void OnModifierHoldTimer(object sender, EventArgs args) {
      if (modifierHoldTimer != null) modifierHoldTimer.Stop();
      if (!modifierPending || modifierUsedInChord || !holdBareModifier || !IsKeyDown(bareModifierKey)) return;
      modifierHoldTriggered = true;
      Invoke(bareModifierKey, true, "keyboard");
    }

    private void ProcessCapturedBareModifier(int key, bool pressed) {
      if (pressed) {
        if (!captureModifiersDown.Contains(key) && captureModifiersDown.Count > 0) {
          foreach (int activeModifier in captureModifiersDown) captureModifierUsed.Add(activeModifier);
          captureModifierUsed.Add(key);
        }
        captureModifiersDown.Add(key);
        return;
      }

      if (!captureModifiersDown.Remove(key)) return;
      bool usedWithAnotherKey = captureModifierUsed.Remove(key);
      if (usedWithAnotherKey || bareModifierHandler == null) return;
      Report("键盘钩子收到单独的" + VoiceOptions.KeyName(key));
      try { bareModifierHandler(key); } catch { }
    }

    private static bool IsKeyDown(int key) { return (GetAsyncKeyState(key) & 0x8000) != 0; }

    private bool BeginSource(int key, string source) {
      HashSet<string> sources;
      if (!activeSources.TryGetValue(key, out sources)) {
        sources = new HashSet<string>(StringComparer.Ordinal);
        activeSources.Add(key, sources);
      }
      if (!sources.Add(source) || sources.Count > 1) return consumed.Contains(key);
      bool consume = Invoke(key, true, source);
      if (consume) consumed.Add(key);
      return consume;
    }

    private bool EndSource(int key, string source) {
      HashSet<string> sources;
      if (!activeSources.TryGetValue(key, out sources) || !sources.Remove(source)) return consumed.Contains(key);
      bool consume = consumed.Contains(key);
      if (sources.Count == 0) {
        activeSources.Remove(key);
        consumed.Remove(key);
        if (consume) Invoke(key, false, source);
      }
      return consume;
    }

    private void ProcessRawInput(IntPtr rawInput) {
      uint headerSize = (uint)Marshal.SizeOf(typeof(RawInputHeader));
      uint size = 0;
      uint query = GetRawInputData(rawInput, RawInput, IntPtr.Zero, ref size, headerSize);
      if (query == UInt32.MaxValue || size < headerSize + 8 || size > MaxRawInputBytes) return;
      IntPtr buffer = Marshal.AllocHGlobal((int)size);
      try {
        uint read = GetRawInputData(rawInput, RawInput, buffer, ref size, headerSize);
        if (read == UInt32.MaxValue) return;
        var header = (RawInputHeader)Marshal.PtrToStructure(buffer, typeof(RawInputHeader));
        if (header.Type != 2 || header.Device == IntPtr.Zero) return;
        uint reportSize = unchecked((uint)Marshal.ReadInt32(buffer, (int)headerSize));
        uint reportCount = unchecked((uint)Marshal.ReadInt32(buffer, (int)headerSize + 4));
        if (reportSize == 0 || reportSize > 65536 || reportCount == 0 || reportCount > 64) return;

        uint preparsedSize = 0;
        uint preparsedQuery = GetRawInputDeviceInfo(header.Device, RawPreparsedData, IntPtr.Zero, ref preparsedSize);
        if (preparsedQuery == UInt32.MaxValue || preparsedSize == 0 || preparsedSize > 65536) return;
        IntPtr preparsed = Marshal.AllocHGlobal((int)preparsedSize);
        try {
          if (GetRawInputDeviceInfo(header.Device, RawPreparsedData, preparsed, ref preparsedSize) == UInt32.MaxValue) return;
          IntPtr usageBuffer = Marshal.AllocHGlobal(512 * sizeof(ushort));
          try {
            var current = new HashSet<int>();
            var currentUsages = new HashSet<ushort>();
            IntPtr reports = IntPtr.Add(buffer, (int)headerSize + 8);
            for (uint index = 0; index < reportCount; index++) {
              IntPtr report = IntPtr.Add(reports, checked((int)(index * reportSize)));
              uint usageCount = 512;
              int status = HidPGetUsages(HidInput, HidConsumerPage, 0, usageBuffer, ref usageCount, preparsed, report, reportSize);
              if (status < 0 || usageCount > 512) continue;
              for (uint i = 0; i < usageCount; i++) {
                ushort usage = unchecked((ushort)Marshal.ReadInt16(usageBuffer, checked((int)(i * sizeof(ushort)))));
                if (usage == 0) continue;
                currentUsages.Add(usage);
                int key = MediaKeyFromConsumerUsage(usage);
                if (key != 0) current.Add(key);
              }
            }

            HashSet<ushort> previousUsages;
            if (!rawUsageDown.TryGetValue(header.Device, out previousUsages)) previousUsages = new HashSet<ushort>();
            string deviceName = GetRawDeviceName(header.Device);
            foreach (ushort usage in previousUsages) {
              if (!currentUsages.Contains(usage)) Report("HID Consumer Usage 0x" + usage.ToString("X4") + " 松开，设备 " + deviceName);
            }
            foreach (ushort usage in currentUsages) {
              if (!previousUsages.Contains(usage)) {
                int mapped = MediaKeyFromConsumerUsage(usage);
                Report("HID Consumer Usage 0x" + usage.ToString("X4") + " 按下" +
                  " → " + VoiceOptions.KeyName(mapped == 0 ? VoiceOptions.RawHidKey(usage) : mapped) + "，设备 " + deviceName);
              }
            }
            if (currentUsages.Count == 0) rawUsageDown.Remove(header.Device);
            else rawUsageDown[header.Device] = currentUsages;

            HashSet<int> previous;
            if (!rawDown.TryGetValue(header.Device, out previous)) previous = new HashSet<int>();
            string source = "hid:" + header.Device.ToInt64().ToString("X");
            foreach (int key in previous) if (!current.Contains(key)) EndSource(key, source + ":" + key.ToString("X"));
            foreach (int key in current) if (!previous.Contains(key)) BeginSource(key, source + ":" + key.ToString("X"));
            if (current.Count == 0) rawDown.Remove(header.Device);
            else rawDown[header.Device] = current;
          } finally { Marshal.FreeHGlobal(usageBuffer); }
        } finally { Marshal.FreeHGlobal(preparsed); }
      } finally { Marshal.FreeHGlobal(buffer); }
    }

    private static string GetRawDeviceName(IntPtr device) {
      try {
        uint size = 0;
        GetRawInputDeviceName(device, RawDeviceName, null, ref size);
        if (size == 0 || size > 4096) return "设备 0x" + device.ToInt64().ToString("X");
        var name = new StringBuilder((int)size + 1);
        if (GetRawInputDeviceName(device, RawDeviceName, name, ref size) == UInt32.MaxValue)
          return "设备 0x" + device.ToInt64().ToString("X");
        return name.ToString();
      } catch { return "设备 0x" + device.ToInt64().ToString("X"); }
    }

    private static int MediaKeyFromConsumerUsage(ushort usage) {
      switch (usage) {
        case 0x00b0:
        case 0x00b1:
        case 0x00cd: return 0xb3;
        case 0x00b5: return 0xb0;
        case 0x00b6: return 0xb1;
        case 0x00b7: return 0xb2;
        case 0x00e2: return 0xad;
        case 0x00e9: return 0xaf;
        case 0x00ea: return 0xae;
        default: return usage == 0 ? 0 : VoiceOptions.RawHidKey(usage);
      }
    }

    private bool Invoke(int key, bool pressed, string source) {
      try {
        if (handler != null) return handler(key, pressed);
        if (pressed && VoiceOptions.IsMediaKey(key)) {
          DispatchTap(key, source);
          return captureMediaKeys && (captureAllMediaKeys || key == selectedMediaHotkey);
        }
        return false;
      } catch { return false; }
    }

    private void Report(string message) {
      try { if (diagnostic != null) diagnostic(message); } catch { }
    }

    public void Dispose() {
      if (modifierHoldTimer != null) {
        modifierHoldTimer.Stop();
        modifierHoldTimer.Tick -= OnModifierHoldTimer;
      }
      IntPtr current = hook;
      hook = IntPtr.Zero;
      if (current != IntPtr.Zero) UnhookWindowsHookEx(current);
      if (mediaWindow != null) {
        foreach (KeyValuePair<int, int> registration in mediaHotkeys)
          VoiceOptions.UnregisterHotKey(mediaWindow.Handle, registration.Key);
        mediaHotkeys.Clear();
        if (rawInputRegistered) {
          var device = new RawInputDevice { UsagePage = 0x0c, Usage = 0x01, Flags = RawInputRemove, Target = IntPtr.Zero };
          RegisterRawInputDevices(ref device, 1, (uint)Marshal.SizeOf(typeof(RawInputDevice)));
          rawInputRegistered = false;
        }
        if (shellHookRegistered) { DeregisterShellHookWindow(mediaWindow.Handle); shellHookRegistered = false; }
        mediaWindow.RemoveHook(WindowMessage);
        mediaWindow.Dispose();
        mediaWindow = null;
      }
      GC.KeepAlive(procedure);
    }

    private delegate IntPtr HookProcedure(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput {
      internal uint VirtualKey;
      internal uint ScanCode;
      internal uint Flags;
      internal uint Time;
      internal UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader { internal uint Type, Size; internal IntPtr Device, WParam; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice { internal ushort UsagePage, Usage; internal uint Flags; internal IntPtr Target; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int hookType, HookProcedure callback, IntPtr module, uint threadId);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(IntPtr rawInput, uint command, IntPtr data, ref uint size, uint headerSize);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);
    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceName(IntPtr device, uint command, StringBuilder name, ref uint size);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(ref RawInputDevice devices, uint count, uint size);
    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string message);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterShellHookWindow(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeregisterShellHookWindow(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string moduleName);
    [DllImport("hid.dll", EntryPoint = "HidP_GetUsages", ExactSpelling = true)]
    private static extern int HidPGetUsages(uint reportType, ushort usagePage, ushort linkCollection, IntPtr usages, ref uint usageCount, IntPtr preparsedData, IntPtr report, uint reportLength);
  }
}
