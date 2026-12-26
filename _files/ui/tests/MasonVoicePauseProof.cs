using System;
using System.Text;
using Mason.Common;

namespace Mason.Voice {
  // Compile with the voice sources, selecting this class as the entry point.
  public static class MasonVoicePauseProof {
    private static void Rate(string name, string left, string right, int totalMs, int gapMs, int threshold, bool comma) {
      // Signal-level test only. No microphone, synthesis, file or output device.
      var pcm = new byte[totalMs*32];
      for(int i=0;i<pcm.Length;i+=2)
        if(i < 1400*32 || i >= (1400+gapMs)*32) pcm[i+1]=5;
      var pauses=new VoicePauses();
      pauses.Observe(1540*16,left,0);
      int n;
      var result=pauses.Format(left+right,pcm,new VoiceWordTimes[0],out n);
      if (pauses.ThresholdMs!=threshold || result!=left+(comma?"，":"")+right)
        throw new Exception(name+" => "+result+" "+pauses.ThresholdMs);
      Console.WriteLine("PASS "+name);
    }
    private static void Overlap() {
      var pauses=new VoicePauses();
      string a="任务清单需要重新整理", b="部门负责人已经签字", c="新订单会在下周完成";
      pauses.Observe(2400*16,a,0);
      pauses.SaveBreaks(a+"，"+b+"。", VoiceOptions.SenseVoice, 0);
      pauses.SaveBreaks(a+"，"+b+"，"+c+"。", VoiceOptions.Xasr, 0);
      pauses.SaveBreaks(b+"，"+c+"。", VoiceOptions.SenseVoice, 2400);
      pauses.SaveBreaks("同事的照片在桌上，注意关好窗户。", VoiceOptions.Xasr, 0);
      int n;
      string text=a+b+c;
      string result=pauses.Format(text,new byte[8000*32],new VoiceWordTimes[0],out n);
      if (result!=a+"，"+b+"，"+c || n!=2 || pauses.Retained!=2)throw new Exception("overlap "+result);
      Console.WriteLine("PASS overlapping windows, unrelated segment, no artificial end mark");
    }
    private static void Check(string name, string text, string draft, string expected, int gap, params VoiceWordTimes[] words) {
      var pauses = new VoicePauses();
      pauses.Observe(960 * 16, draft, 960 * 16);
      pauses.Observe((896 + gap) * 16, draft, (896 + gap) * 16);
      int added;
      var result = pauses.Format(text, new byte[2800 * 32], words, out added);
      if (result != expected) throw new Exception(name + " => " + result);
      Console.WriteLine("PASS " + name);
    }
    public static int Main() {
      Console.OutputEncoding = Encoding.UTF8;
      try {
        Rate("fast", "本次任务已经完成","后续计划请发给我",3200,260,250,true);
        Rate("medium", "本次任务已经完成","后续计划请发给我",3800,320,310,true);
        Rate("slow", "本次任务已经完成","后续计划请发给我",5000,260,400,false);
        Rate("within a number", "今天下午大约三点","半到达我们公司",2800,260,250,false);
        Rate("short hesitation", "本次任务已经完成","后续计划请发给我",3200,120,250,false);
        Overlap();
        Check("discourse marker","请把桌面上的文件全部整理好然后把最新版本发给大家","","请把桌面上的文件全部整理好，然后把最新版本发给大家",0);
        Check("embedded marker","这个问题之所以一直没有得到解决主要是缺少人手","","这个问题之所以一直没有得到解决主要是缺少人手",0);
        Check("embedded verb","请大家认真检查一下目前还有哪些工作没有按时完成","","请大家认真检查一下目前还有哪些工作没有按时完成",0);
        Check("conditional clause","如果大家对计划还有其他意见可以直接在群里告诉我","","如果大家对计划还有其他意见可以直接在群里告诉我",0);
        Check("audible addition","需要准备打印纸还有两支铅笔","需要准备打印纸","需要准备打印纸，还有两支铅笔",600);
        Check("delayed complement","下班前把窗户关好明天记得带伞","下班前把窗户关","下班前把窗户关好，明天记得带伞",480);
        Check("delayed verb ending","材料已经写完了明天发给大家","材料已经写","材料已经写完了，明天发给大家",560);
        Check("not a complement","我们改天再见好多人还没到","我们改天再见","我们改天再见，好多人还没到",530);
        Check("draft", "请大家坐好我们准备出发", "请大家坐好", "请大家坐好，我们准备出发", 600);
        Check("brief pause", "请大家坐好我们准备出发", "请大家坐好", "请大家坐好我们准备出发", 260);
        Check("tail", "上午九点开会", "上午九点开会", "上午九点开会", 800);
        Check("leading silence", "上午九点开会", "", "上午九点开会", 600);
        Check("existing comma", "门关上， 灯打开", "门关上", "门关上，灯打开", 600);
        Check("existing stop", "门关上。灯打开", "门关上", "门关上。灯打开", 600);
        Check("Chinese time", "下午三点半开会", "下午三点", "下午三点半开会", 600);
        Check("Chinese digits", "一共二十五个人", "一共二十", "一共二十五个人", 600);
        Check("number", "订单12345已经发出", "订单123", "订单12345已经发出", 600);
        Check("clock", "明天12:35出发", "明天12", "明天12:35出发", 600);
        Check("mixed", "打开Windows设置", "打开Win", "打开Windows设置", 600);
        Check("delayed syllable", "材料都齐了然后就能交", "材料都齐", "材料都齐了，然后就能交", 600);
        Check("connector", "先把门关上然后开灯", "先把门关上然", "先把门关上，然后开灯", 600);
        var times = new VoiceWordTimes(VoiceOptions.SenseVoice);
        times.Append("{\"tokens\":[\"上\",\"午\",\"九\",\"点\",\"，\",\"我\",\"们\",\"见\"],\"timestamps\":[0.02,0.25,0.44,0.62,0.83,1.44,1.67,1.95]}", 0);
        Check("offline timing", "上午9点我们见", "", "上午9点，我们见", 600, times);
        Check("alignment protection", "好好休息早点睡觉", "", "好好休息早点睡觉", 600, times);
        return 0;
      } catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
  }
}
