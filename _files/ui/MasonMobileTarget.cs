using Mason.Common;
using Mason.Voice;

namespace Mason.Mobile {
  internal sealed class MasonMobileTarget : IDictationTarget {
    private const string FocusError = "请先在电脑上选中文本输入框，再从手机开始听写";
    private VoiceTarget focus;
    private string activeTicket;

    public string Open(string ticket) {
      focus = VoiceTarget.Capture();
      if (focus == null) return FocusError;
      activeTicket = ticket;
      return null;
    }

    public string Write(string ticket, string text) {
      if (ticket != activeTicket || focus == null || !focus.IsFocused()) return FocusError;
      if (VoiceOptions.ModifierDown) return "请松开电脑上的组合键，再重新发送";
      return focus.Write(text) ? null : "电脑上的输入位置已变更，或当前应用无法接收听写";
    }

    public void Close(string ticket) {
      if (ticket != activeTicket) return;
      focus = null;
      activeTicket = null;
    }
  }
}
