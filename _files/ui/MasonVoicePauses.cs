using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Mason.Common;

namespace Mason.Voice {
  // Word times come from the same offline decode that produced the correction.
  // They are optional: an unavailable result must never delay or discard the transcript.
  internal sealed class VoiceWordTimes {
    private sealed class Alignment {
      public string[] tokens { get; set; }
      public double[] timestamps { get; set; }
    }
    private readonly StringBuilder letters = new StringBuilder();
    private readonly List<int> at = new List<int>();
    private readonly int offset;
    internal VoiceWordTimes(string model) {
      // SenseVoice emits near the beginning of each syllable. The transducer emits later.
      offset = model == VoiceOptions.Xasr ? -240 : 80;
    }

    internal void Append(string json, int startMs) {
      var data = new JavaScriptSerializer().Deserialize<Alignment>(json);
      if (data == null || data.tokens == null || data.timestamps == null || data.tokens.Length != data.timestamps.Length) return;
      for (int i = 0; i < data.tokens.Length; ++i) {
        string token = data.tokens[i];
        if (String.IsNullOrEmpty(token) || token.StartsWith("<|", StringComparison.Ordinal)) continue;
        int ms = startMs + (int)Math.Round(data.timestamps[i] * 1000) + offset;
        foreach (char ch in token) if (Char.IsLetterOrDigit(ch)) {
          letters.Append(VoicePauses.Fold(ch));
          at.Add(ms);
        }
      }
    }

    internal int Boundary(string target, int middle) {
      int best = -1, score = 0;
      for (int i = 1; i < at.Count; i++) {
        int gap = at[i] - at[i - 1];
        if (gap < 300 || at[i - 1] > middle + 80 || at[i] < middle - 80) continue;
        int distance = Math.Abs((at[i - 1] + at[i]) / 2 - middle);
        if (distance > 320 || gap - distance <= score) continue;
        best = i; score = gap - distance;
      }
      return best < 0 ? -1 : VoicePauses.Align(letters.ToString(), best, target);
    }
  }

  internal sealed class VoicePauses {
    private const int FastGapMs = 250;
    internal int ThresholdMs { get; private set; }
    internal int GapCount { get; private set; }
    internal int Retained { get; private set; }
    internal int Contextual { get; private set; }
    private static readonly Regex ChineseComma = new Regex(@"(?<=[\u3400-\u9fff])[ \u3000]*，[ \u3000]+(?=[\u3400-\u9fff])");
    private static readonly string[] Connectors = {
      "然后","最后","所以","因此","另外","接着","但是","而且","不过","因为","如果","同时","还有","否则","其次","接下来",
      "首先","然而","除此之外","与此同时","总之","比如说","也就是说","换句话说","特别是","接下去"
    };
    private struct Gap { public int Start, End; }
    private struct Draft { public int Time; public string Text; }
    private sealed class Hint {
      internal int StartMs, Index;
      internal string Left, Right, Model;
      internal char Mark;
    }
    private sealed class Vote {
      internal readonly HashSet<string> Models = new HashSet<string>();
      internal int Match;
      internal char Mark;
    }
    private readonly List<Hint> hints = new List<Hint>();
    private readonly List<Draft> drafts = new List<Draft>();
    private readonly List<Gap> voiceGaps = new List<Gap>();
    private int previousVoice;

    internal void Observe(int sample, string text, int lastVoice) {
      if (!String.IsNullOrEmpty(text) && (drafts.Count == 0 || drafts[drafts.Count - 1].Text != text))
        drafts.Add(new Draft { Time = sample / 16, Text = text });
      // Account for the detector's 160 ms end and 96 ms onset confirmation windows.
      if (previousVoice > 0 && lastVoice > previousVoice) {
        int start = previousVoice / 16 - 160, end = lastVoice / 16 - 96;
        if (end - start >= FastGapMs - 10) voiceGaps.Add(new Gap { Start = start, End = end });
      }
      previousVoice = lastVoice;
    }

    internal static char Fold(char ch) {
      int digit = "零一二三四五六七八九".IndexOf(ch);
      if (ch == '两') digit = 2;
      if (ch == '〇') digit = 0;
      if (Char.IsDigit(ch)) digit = (int)Char.GetNumericValue(ch);
      return digit < 0 ? Char.ToLowerInvariant(ch) : (char)('0' + digit);
    }
    private static string Letters(string text, List<int> positions) {
      var result = new StringBuilder(text.Length);
      for (int i = 0; i < text.Length; i++) if (Char.IsLetterOrDigit(text[i])) {
        if (positions != null) positions.Add(i);
        result.Append(Fold(text[i]));
      }
      return result.ToString();
    }

    // Corrections can change the length of a number or remove a repeated word.
    // Place a boundary only if the neighbouring letters still identify it.
    internal static int Align(string source, int split, string target) {
      if (split < 2 || split > source.Length) return -1;
      if (split <= target.Length && String.CompareOrdinal(source, 0, target, 0, split) == 0) return split;
      int best = -1, matches = 0;
      for (int p = Math.Max(2, split - 12); p <= Math.Min(target.Length - 2, split + 12); ++p) {
        int left = 0, right = 0;
        while (left < 6 && left < Math.Min(p,split) && source[split-left-1] == target[p-left-1]) ++left;
        while (right < 5 && split+right < source.Length && p+right < target.Length && source[split+right] == target[p+right]) ++right;
        if (left < 2 || left + right < 3) continue;
        if (left+right > matches) { best = p; matches = left + right; }
        else if (left+right == matches) best = -1;
      }
      return best;
    }

    // The 20 ms energy floor catches pauses even with no streaming/VAD model.
    private List<Gap> QuietGaps(byte[] pcm, int chars) {
      const int frame = VoiceCapture.SampleRate / 50;
      int count = pcm.Length / (frame * 2);
      var gaps = new List<Gap>();
      ThresholdMs = 400;
      if (count < 40) return gaps;
      var rms = new double[count];
      for (int i = 0, pos = 0; i < count; ++i) {
        double sum = 0;
        for (int j = 0; j < frame; ++j, pos += 2) {
          int value = VoiceCapture.ReadSample(pcm, pos);
          sum += value * value;
        }
        rms[i] = Math.Sqrt(sum / frame);
      }
      var sorted = (double[])rms.Clone(); Array.Sort(sorted);
      double low = sorted[count / 10], high = sorted[count * 9 / 10];
      double threshold = Math.Max(8, Math.Min(high * .26, Math.Max(high * .045, low * 1.8)));
      int first = -1, last = -1;
      for (int i = 0; i < count; ++i) {
        if (rms[i] < threshold) continue;
        if (first < 0) first = i;
        if (last >= 0 && (i - last - 1) * 20 >= FastGapMs - 10)
          gaps.Add(new Gap { Start = (last + 1) * 20, End = i * 20 });
        last = i;
      }
      // Exclude leading/trailing silence. Use 20 ms bins, allowing half a bin of rounding.
      int duration = (last - first + 1) * 20;
      if (chars >= 12 && duration >= 1600) {
        double speed = chars * 1000.0 / duration;
        ThresholdMs = speed >= 4.6 ? FastGapMs : speed >= 3.9 ? 310 : 400;
      }
      return gaps;
    }

    private static bool Chinese(char ch) { return ch >= '\u3400' && ch <= '\u9fff'; }
    private static bool Number(char ch) {
      return Char.IsDigit(ch) || "一二三四五六七八九十百千万亿零〇两幺".IndexOf(ch) >= 0;
    }
    private static bool ResultComplement(char verb, char result) {
      return (result=='好' || result=='完') &&
        "关写做说看听讲读买卖发拿放收备理整排办改修弄装打填签画算吃喝用拍印存拷传抄录记交查搬洗切走跑寄选定订调配开".IndexOf(verb)>=0;
    }
    // A streaming chunk may be one character short or already include the next syllable.
    // Only adjust a draft boundary, never the recognizer's text or a timed boundary.
    private static int DraftBoundary(string target, int cut) {
      if (cut < 2 || cut >= target.Length) return cut;
      if (ResultComplement(target[cut-1],target[cut])) {
        ++cut;
        if (cut<target.Length && target[cut]=='了') ++cut;
        return cut;
      }
      for (int delta = 0; delta <= 2; ++delta) {
        int pos = cut + (delta == 2 ? -1 : delta);
        if (ConnectorAt(target,pos)) return pos;
      }
      return cut;
    }
    private static bool CanSplit(string text, List<int> pos, int cut) {
      if (cut < 2 || cut > pos.Count - 2) return false;
      int left = pos[cut - 1], right = pos[cut];
      char a = text[left], b = text[right];
      if (!Chinese(a) && !Chinese(b)) return false;
      if (ResultComplement(a,b)) return false;
      if (Number(a) && (Number(b) || "点刻分秒时年月日号楼层个元块角次岁米公斤万亿".IndexOf(b) >= 0)) return false;
      if ("点时分年月日第负".IndexOf(a) >= 0 && (Number(b) || b == '半' || b == '刻')) return false;
      if ("的地得和与在把被从给向对到让为及或".IndexOf(a) >= 0 || "的了着过吗呢吧".IndexOf(b) >= 0) return false;
      for (int i = left + 1; i < right; ++i) if (text[i] != ' ' && text[i] != '\u3000') return false;
      // A slightly different finalizer boundary must not produce a one-character clause.
      if (left > 0 && Char.IsPunctuation(text[left-1])) return false;
      if (right+1 < text.Length && Char.IsPunctuation(text[right+1])) return false;
      return true;
    }

    // Called on the dispatcher. Save short anchors, not the decoded chunk or its audio.
    // Never copy an end-of-window period: it can be an artefact of splitting mid-sentence.
    internal int SaveBreaks(string text, string model, int startMs) {
      if (String.IsNullOrEmpty(text)) return 0;
      var positions = new List<int>();
      string words = Letters(text, positions);
      int count = 0;
      for (int i = 3; i <= words.Length - 3; i++) {
        for (int j = positions[i-1] + 1; j < positions[i]; j++) {
          char mark = text[j];
          if ("，。！？；、".IndexOf(mark) < 0) continue;
          if (mark == '、') break;
          int n = Math.Min(7, i);
          hints.Add(new Hint { Model=model, StartMs=startMs, Index=i, Mark=mark,
            Left=words.Substring(i-n,n), Right=words.Substring(i, Math.Min(7,words.Length-i)) });
          count++;
          break;
        }
      }
      return count;
    }

    private int EstimateStart(int ms) {
      if (ms == 0) return 0;
      for (int i=drafts.Count-1; i>=0; --i)
        if (drafts[i].Time <= ms+230) return Letters(drafts[i].Text,null).Length;
      return 0;
    }

    private Dictionary<int,Vote> Votes(string target) {
      var votes = new Dictionary<int,Vote>();
      foreach (var hint in hints) {
        int near = EstimateStart(hint.StartMs) + hint.Index;
        int best = -1, score = 0;
        for (int k=Math.Max(2,near-14); k<=Math.Min(near+14,target.Length-2); ++k) {
          int left = 0, right = 0;
          while (left < hint.Left.Length && left < k && hint.Left[hint.Left.Length-1-left] == target[k-1-left]) left++;
          while (right < hint.Right.Length && k+right < target.Length && hint.Right[right] == target[k+right]) right++;
          if (left < 2 || right < 2 || left+right < 6) continue;
          if (left+right > score) { best=k; score=left+right; }
          else if (left+right == score) best=-1;
        }
        if (best < 0) continue;
        Vote vote;
        if (!votes.TryGetValue(best,out vote)) votes[best] = vote = new Vote { Mark=hint.Mark };
        if (vote.Mark != hint.Mark) vote.Mark='，';
        vote.Models.Add(hint.Model);
        vote.Match=Math.Max(vote.Match,score);
      }
      return votes;
    }

    private static bool Clear(string text, List<int> positions, Dictionary<int,char> cuts, int cut, int radius) {
      if (!CanSplit(text,positions,cut)) return false;
      for (int i=Math.Max(1,cut-radius); i<=Math.Min(positions.Count-1,cut+radius); ++i) {
        if (cuts.ContainsKey(i)) return false;
        for (int j=positions[i-1]+1; j<positions[i]; j++) {
          if ("，,。！？!?；;\r\n".IndexOf(text[j]) >= 0) return false;
        }
      }
      return true;
    }

    private static bool ConnectorAt(string words,int i,bool contextOnly=false) {
      foreach (var word in Connectors) {
        if (i+word.Length > words.Length || String.CompareOrdinal(words,i,word,0,word.Length)!=0) continue;
        // "还有" often acts as a verb inside a clause. Require audio or model support.
        if (contextOnly && word=="还有") continue;
        // These usages commonly start inside a phrase, not a new clause.
        if (i>0 && ((word=="所以" && words[i-1]=='之') || (word=="但是" && words[i-1]=='不') ||
            (word=="最后" && "到在的了".IndexOf(words[i-1])>=0) || (word=="不过" && "只比还争".IndexOf(words[i-1])>=0) ||
            (word=="还有" && "里中上".IndexOf(words[i-1])>=0))) continue;
        return true;
      }
      return false;
    }

    internal string Format(string text, byte[] pcm, IList<VoiceWordTimes> alignments, out int added) {
      added = 0;
      Retained = 0; Contextual = 0; GapCount = 0; ThresholdMs = 400;
      if (String.IsNullOrWhiteSpace(text) || pcm == null) return text;
      text = ChineseComma.Replace(text,"，");
      var positions = new List<int>();
      string target = Letters(text, positions);
      if (target.Length < 4) return text;
      var gaps = QuietGaps(pcm,target.Length);
      gaps.RemoveAll(g => g.End-g.Start+10 < ThresholdMs);
      foreach (var voice in voiceGaps) {
        if (voice.End-voice.Start+10 < ThresholdMs) continue;
        if (!gaps.Exists(g => voice.Start < g.End && voice.End > g.Start)) gaps.Add(voice);
      }
      gaps.Sort((a,b) => a.Start.CompareTo(b.Start));
      var cuts = new Dictionary<int,char>();
      var votes = Votes(target);
      foreach (var item in votes) {
        int at = item.Key;
        var vote=item.Value;
        if (vote.Models.Count < 2 && vote.Match < 10 && !ConnectorAt(target,at)) continue;
        if (!Clear(text,positions,cuts,at,3)) continue;
        cuts[at] = vote.Models.Count >= 2 ? vote.Mark : '，';
        Retained++;
      }
      foreach (var gap in gaps) {
        if (gap.Start < 260 || pcm.Length / 32 - gap.End < 200) continue;
        GapCount++;
        int cut = -1;
        foreach (var times in alignments) {
          cut = times.Boundary(target, (gap.Start + gap.End) / 2);
          if (cut >= 0) break;
        }
        if (cut < 0) {
          // The last stable streaming chunk can arrive just after speech resumes.
          for (int i = drafts.Count - 1; i >= 0; --i) {
            if (drafts[i].Time > gap.End + 175) continue;
            if (drafts[i].Time < gap.Start - 120) break;
            string prefix = Letters(drafts[i].Text, null);
            cut = DraftBoundary(target, Align(prefix, prefix.Length, target));
            break;
          }
        }
        if (cut < 0) continue;
        bool shortGap = gap.End - gap.Start < 390;
        if (shortGap) {
          // A short break in a word is common. Prefer a nearby clause boundary.
          for (int j=1; j<=2 && !votes.ContainsKey(cut) && !ConnectorAt(target,cut); ++j) {
            if (votes.ContainsKey(cut+j) || ConnectorAt(target,cut+j)) { cut+=j; break; }
            if (cut>j && (votes.ContainsKey(cut-j) || ConnectorAt(target,cut-j))) { cut-=j; break; }
          }
        }
        if (Clear(text,positions,cuts,cut,shortGap ? 4 : 2)) cuts[cut]='，';
      }
      // Continuous, fast speech may have no audible silence at all. Only use
      // discourse markers in long, otherwise unpunctuated stretches of Mandarin.
      if (target.Length >= 22) {
        for (int i=6; i<=target.Length-5; i++) {
          if (!ConnectorAt(target,i,true) || !Clear(text,positions,cuts,i,5)) continue;
          if (!Chinese(text[positions[i-1]]) || !Chinese(text[positions[i]])) continue;
          if (!Clear(text,positions,cuts,i,9) && ThresholdMs==400) continue;
          cuts[i]='，'; Contextual++;
        }
      }
      if (cuts.Count == 0) return text;
      var output = new StringBuilder(text);
      for (int i = positions.Count - 1; i > 0; --i) {
        char mark;
        if (!cuts.TryGetValue(i,out mark)) continue;
        int offset = positions[i-1]+1;
        output.Remove(offset, positions[i]-offset).Insert(offset,mark);
      }
      added = cuts.Count;
      return output.ToString();
    }
  }
}
