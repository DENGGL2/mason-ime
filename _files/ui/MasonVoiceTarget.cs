using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace Mason.Voice {
  [StructLayout(LayoutKind.Sequential)]
  internal struct VoiceScreenRect {
    internal int Left, Top, Right, Bottom;

    internal Rect Bounds {
      get { return Right > Left && Bottom > Top ? new Rect(Left, Top, Right - Left, Bottom - Top) : Rect.Empty; }
    }
  }

  internal sealed class VoiceTarget {
    private readonly IntPtr window, control;
    private readonly int[] elementId;
    private readonly bool virtualElement;
    private readonly AutomationElement edit;
    private Rect measuredAnchor = Rect.Empty, measuredWindow = Rect.Empty;
    private long nextAnchorMeasurement;
    private readonly object anchorGate = new object();
    private bool anchorMeasurementPending;

    private VoiceTarget(IntPtr window, IntPtr control, int[] elementId, bool virtualElement, AutomationElement edit) {
      this.window = window;
      this.control = control;
      this.elementId = elementId;
      this.virtualElement = virtualElement;
      this.edit = edit;
    }

    internal static VoiceTarget Capture() {
      string failure;
      return Capture(out failure);
    }

    internal static VoiceTarget Capture(out string failure) {
      failure = null;
      IntPtr window, control;
      if (!TryGetFocus(out window, out control)) { failure = "no_native_focus"; return null; }
      try {
        var element = AutomationElement.FocusedElement;
        if (element == null) return CaptureNativeEdit(window, control, "no_uia_element", out failure);
        var current = element.Current;
        if (current.IsPassword) { failure = "password"; return null; }
        if (!current.IsEnabled) { failure = "disabled"; return null; }
        if (!IsEditable(element)) return CaptureNativeEdit(window, control, "not_editable", out failure);
        var id = element.GetRuntimeId();
        bool virtualElement = current.NativeWindowHandle == 0;
        if (id == null) return CaptureNativeEdit(window, control, "no_runtime_id", out failure);
        if (!HasFocus(window, control)) { failure = "focus_changed"; return null; }
        return new VoiceTarget(window, control, id, virtualElement, element);
      } catch (ElementNotAvailableException) { return CaptureNativeEdit(window, control, "element_unavailable", out failure); }
        catch (COMException) { return CaptureNativeEdit(window, control, "uia_com_error", out failure); }
        catch (InvalidOperationException) { return CaptureNativeEdit(window, control, "uia_invalid_operation", out failure); }
    }

    private static VoiceTarget CaptureNativeEdit(IntPtr window, IntPtr control, string reason, out string failure) {
      failure = reason;
      if (!HasFocus(window, control)) { failure = "focus_changed"; return null; }
      var name = new StringBuilder(128);
      if (GetClassName(control, name, name.Capacity) == 0) return null;
      string className = name.ToString();
      if (!IsNativeEditClass(className)) return null;
      // ES_PASSWORD is shared by the standard Edit and RichEdit control classes.
      const int windowStyle = -16, passwordStyle = 0x20;
      if ((GetWindowLong(control, windowStyle) & passwordStyle) != 0) {
        failure = "password";
        return null;
      }
      failure = null;
      return new VoiceTarget(window, control, null, false, null);
    }

    private static bool IsNativeEditClass(string name) {
      return String.Equals(name, "Edit", StringComparison.OrdinalIgnoreCase) ||
        String.Equals(name, "RichEdit20W", StringComparison.OrdinalIgnoreCase) ||
        String.Equals(name, "RichEdit50W", StringComparison.OrdinalIgnoreCase) ||
        String.Equals(name, "RichEditD2DPT", StringComparison.OrdinalIgnoreCase) ||
        String.Equals(name, "RICHEDIT50WPT", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool HasFocusedControl() {
      IntPtr window, control;
      return TryGetFocus(out window, out control);
    }

    private static bool IsEditable(AutomationElement element) {
      object pattern;
      if (element.TryGetCurrentPattern(ValuePattern.Pattern, out pattern))
        return !((ValuePattern)pattern).Current.IsReadOnly;
      if (!element.TryGetCurrentPattern(TextPattern.Pattern, out pattern)) return false;
      var readOnly = ((TextPattern)pattern).DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute);
      // Some Chromium contenteditable fields are exposed as Group with a writable TextPattern.
      if (readOnly is bool) return !(bool)readOnly;
      var type = element.Current.ControlType;
      return type == ControlType.Edit || type == ControlType.Document;
    }

    internal bool IsFocused() { return HasFocus(window, control); }

    private static bool HasFocus(IntPtr window, IntPtr control) {
      IntPtr currentWindow, focusedControl;
      return TryGetFocus(out currentWindow, out focusedControl) && currentWindow == window && focusedControl == control;
    }

    private static bool TryGetFocus(out IntPtr window, out IntPtr control) {
      GuiThreadInfo info;
      return TryGetFocus(out window, out control, out info);
    }

    private static bool TryGetFocus(out IntPtr window, out IntPtr control, out GuiThreadInfo info) {
      window = GetForegroundWindow();
      control = IntPtr.Zero;
      info = new GuiThreadInfo { size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
      if (window == IntPtr.Zero) return false;
      uint process;
      uint thread = GetWindowThreadProcessId(window, out process);
      // A registered Alt chord can set the menu flag while the text field still has focus.
      // The editable UI Automation element is checked separately before both capture and write.
      if (thread == 0 || !GetGUIThreadInfo(thread, ref info)) return false;
      control = info.focus;
      return control != IntPtr.Zero;
    }

    internal bool TryGetAnchor(out Rect anchor) {
      anchor = Rect.Empty;
      IntPtr foreground, focus;
      GuiThreadInfo info;
      if (!TryGetFocus(out foreground, out focus, out info) || foreground != window || focus != control) return false;
      if (TryGetNativeCaret(info, out anchor)) return true;
      if (edit == null) {
        anchor = WindowBounds(control);
        if (anchor.IsEmpty) anchor = WindowBounds(window);
        return !anchor.IsEmpty;
      }

      Rect currentWindow = WindowBounds(window);
      long now = Stopwatch.GetTimestamp();
      Rect cachedAnchor, cachedWindow;
      bool measure = false;
      lock (anchorGate) {
        if (now >= nextAnchorMeasurement && !anchorMeasurementPending) {
          // Browsers often draw their caret themselves. Keep UI Automation off the hot UI thread.
          nextAnchorMeasurement = now + Stopwatch.Frequency / 4;
          anchorMeasurementPending = true;
          measure = true;
        }
        cachedAnchor = measuredAnchor;
        cachedWindow = measuredWindow;
      }

      if (measure) {
        bool queued = ThreadPool.QueueUserWorkItem(delegate {
          Rect result = Rect.Empty;
          Rect resultWindow = Rect.Empty;
          bool stillFocused = false;
          try {
            if (HasFocus(window, control)) result = AutomationAnchor();
            resultWindow = WindowBounds(window);
            stillFocused = HasFocus(window, control);
          } catch (Exception) { }
          finally {
            lock (anchorGate) {
              if (stillFocused && !result.IsEmpty) {
                measuredAnchor = result;
                measuredWindow = resultWindow;
              }
              anchorMeasurementPending = false;
            }
          }
        });
        if (!queued) {
          lock (anchorGate) { anchorMeasurementPending = false; }
        }
      }

      if (!cachedAnchor.IsEmpty) {
        anchor = cachedAnchor;
        if (!currentWindow.IsEmpty && !cachedWindow.IsEmpty)
          anchor.Offset(currentWindow.Left - cachedWindow.Left, currentWindow.Top - cachedWindow.Top);
        return true;
      }
      anchor = WindowBounds(control);
      if (anchor.IsEmpty) anchor = currentWindow;
      return !anchor.IsEmpty;
    }

    internal static Rect ForegroundBounds() { return WindowBounds(GetForegroundWindow()); }

    private Rect AutomationAnchor() {
      try {
        try {
          object pattern;
          if (edit.TryGetCurrentPattern(TextPattern.Pattern, out pattern)) {
            var selection = ((TextPattern)pattern).GetSelection();
            if (selection != null && selection.Length == 1) {
              var caret = selection[0].Clone();
              caret.MoveEndpointByRange(TextPatternRangeEndpoint.Start, caret, TextPatternRangeEndpoint.End);
              bool atEnd = caret.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, 1) == 0;
              if (atEnd) caret.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -1);
              foreach (Rect segment in caret.GetBoundingRectangles())
                if (!segment.IsEmpty && segment.Height > 0)
                  return new Rect(atEnd ? segment.Right : segment.Left, segment.Top, 1, segment.Height);
            }
          }
        } catch (InvalidOperationException) { }
          catch (COMException) { }
        return edit.Current.BoundingRectangle;
      } catch (ElementNotAvailableException) { return Rect.Empty; }
        catch (COMException) { return Rect.Empty; }
        catch (InvalidOperationException) { return Rect.Empty; }
    }

    private static bool TryGetNativeCaret(GuiThreadInfo info, out Rect caret) {
      caret = Rect.Empty;
      if (info.caret == IntPtr.Zero || info.bottom <= info.top) return false;
      var start = new ClientPoint { X = info.left, Y = info.top };
      var end = new ClientPoint { X = Math.Max(info.left + 1, info.right), Y = info.bottom };
      if (!ClientToScreen(info.caret, ref start) || !ClientToScreen(info.caret, ref end)) return false;
      caret = new Rect(start.X, start.Y, Math.Max(1, end.X - start.X), Math.Max(1, end.Y - start.Y));
      return true;
    }

    private static Rect WindowBounds(IntPtr window) {
      VoiceScreenRect rect;
      return window != IntPtr.Zero && GetWindowRect(window, out rect) ? rect.Bounds : Rect.Empty;
    }

    // Overlap the existing UIA settling interval with recognition. The last
    // identity / editability check still runs immediately before SendInput.
    internal Task<bool> PrepareWrite(CancellationToken cancellation) {
      if (!virtualElement) return null;
      return Task.Run(async delegate {
        try {
          if (cancellation.IsCancellationRequested || !Matches(Capture())) return false;
          await Task.Delay(75, cancellation).ConfigureAwait(false);
          return !cancellation.IsCancellationRequested;
        } catch (Exception) { return false; }
      });
    }

    internal bool Write(string text, CancellationToken cancellation = default(CancellationToken), bool checkedEarlier = false) {
      if (cancellation.IsCancellationRequested || !Matches(Capture())) return false;
      text = new string(text.Where(ch => !Char.IsControl(ch)).ToArray());
      if (text.Length == 0) return false;
      var inputs = new Input[text.Length * 2];
      for (int i = 0; i < text.Length; ++i) {
        inputs[i * 2] = Key(text[i], 0x0004);
        inputs[i * 2 + 1] = Key(text[i], 0x0004 | 0x0002);
      }
      if (virtualElement && !checkedEarlier) {
        // Controls sharing a native window can report an earlier focus until their accessibility update arrives.
        Thread.Sleep(75);
        if (cancellation.IsCancellationRequested || !Matches(Capture())) return false;
      }
      return IsFocused() && !cancellation.IsCancellationRequested &&
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Input))) == inputs.Length;
    }

    private bool Matches(VoiceTarget current) {
      if (current == null || current.window != window || current.control != control) return false;
      if (elementId == null || current.elementId == null) return elementId == null && current.elementId == null;
      return current.elementId.SequenceEqual(elementId);
    }

    private static Input Key(char value, uint flags) {
      return new Input { type = 1, data = new InputData { keyboard = new KeyboardInput { scan = value, flags = flags } } };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo {
      internal int size, flags;
      internal IntPtr active, focus, capture, menuOwner, moveSize, caret;
      internal int left, top, right, bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientPoint { internal int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { internal uint type; internal InputData data; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputData {
      [FieldOffset(0)] internal KeyboardInput keyboard;
      [FieldOffset(0)] internal MouseInput mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput {
      internal ushort virtualKey, scan;
      internal uint flags, time;
      internal UIntPtr extraInfo;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput {
      internal int x, y;
      internal uint data, flags, time;
      internal UIntPtr extraInfo;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr window, StringBuilder className, int maxCount);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref ClientPoint point);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out VoiceScreenRect rect);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, [In] Input[] inputs, int size);
  }
}
