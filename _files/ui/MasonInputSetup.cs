using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Mason.Common;

[assembly: AssemblyTitle("麻绳输入法 · 输入配置")]
[assembly: AssemblyProduct("Mason")]
[assembly: AssemblyVersion("2.4.11.0")]
[assembly: AssemblyFileVersion("2.4.11.0")]

namespace Mason.InputSetup {
  public static class InputConfiguration {
    private const string Begin="# mason-input-controls-begin",End="# mason-input-controls-end";
    public static string Patch(string source,string savedState=""){
      string text=source.Replace("\r\n","\n");
      text=Regex.Replace(text,@"(?m)^# mason-input-controls-begin\r?\n[\s\S]*?^# mason-input-controls-end\r?\n?","");
      var lines=text.TrimEnd('\n','\r').Split('\n').ToList();int start=lines.FindIndex(line=>Regex.IsMatch(line,@"^patch:\s*(?:#.*)?$"));
      if(start<0){if(lines.Any(line=>line.StartsWith("patch:")))throw new InvalidDataException("输入配置使用了内联 patch，原文件已保留。");lines.Add("patch:");start=lines.Count-1;}
      int end=lines.Count;for(int i=start+1;i<lines.Count;i++)if(lines[i].Length>0 && !Char.IsWhiteSpace(lines[i][0]) && !lines[i].StartsWith("#")){end=i;break;}
      var block=new[]{Begin,"  engine/processors/@before 0: lua_processor@*mason_modes","  engine/processors/@before 1: lua_processor@*mason_preedit","  engine/processors/@before 2: lua_processor@*mason_correction_guard","  engine/processors/@before 3: lua_processor@cloud_pinyin_processor","  engine/filters/@next: lua_filter@*mason_candidates",
        "  engine/translators/@before 0: lua_translator@*mason_correction",
        "  engine/translators/@before 1: lua_translator@cloud_pinyin_translator",
        "  mason_correction_lookup/dictionary: rime_frost","  mason_correction_lookup/prism: rime_frost",
        "  mason_correction_lookup/enable_user_dict: false","  mason_correction_lookup/enable_sentence: false",
        "  mason_correction_lookup/enable_completion: false","  mason_correction_lookup/initial_quality: 1.2",
        "  key_binder/bindings/+:",
        "    - { when: has_menu, accept: plus, send: Page_Down }",
        "    - { when: has_menu, accept: Shift+plus, send: Page_Down }",
        "    - { when: has_menu, accept: Shift+equal, send: Page_Down }",
        "    - { when: has_menu, accept: KP_Add, send: Page_Down }",
        "    - { when: has_menu, accept: KP_Subtract, send: Page_Up }",End};
      if(!lines.Any(line=>Regex.IsMatch(line,@"^  ['"+"\""+@"]?mason_correction/enabled['"+"\""+@"]?\s*:"))){
        var defaults=new[]{"# mason-correction-settings-begin","  mason_correction/enabled: true","# mason-correction-settings-end"};
        lines.InsertRange(end,defaults);end+=defaults.Length;
      }
      if(!lines.Any(line=>Regex.IsMatch(line,@"^  ['"+"\""+@"]?mason_learning/flexible['"+"\""+@"]?\s*:"))){
        lines.Insert(end,"  mason_learning/flexible: false");end++;
      }
      if(!lines.Any(line=>Regex.IsMatch(line,@"^  ['"+"\""+@"]?mason_learning/autonomous['"+"\""+@"]?\s*:"))){
        lines.Insert(end,"  mason_learning/autonomous: false");end++;
      }
      if(!lines.Any(line=>Regex.IsMatch(line,@"^  ['"+"\""+@"]?mason_cloud/enabled['"+"\""+@"]?\s*:"))){
        lines.Insert(end,"  mason_cloud/enabled: false");end++;
      }
      if(!lines.Any(line=>Regex.IsMatch(line,@"^  ['"+"\""+@"]?mason_input/emoji['"+"\""+@"]?\s*:"))){
        var emoji=Regex.Match(savedState,@"(?m)^    emoji:[ \t]*(true|false)[ \t]*\r?$");
        lines.Insert(end,"  mason_input/emoji: "+(emoji.Success?emoji.Groups[1].Value:"true"));end++;
      }
      lines.InsertRange(end,block);
      return String.Join("\n",lines).TrimEnd()+"\n";
    }
    public static string CloudSchema(string source){
      return Regex.Replace(source,@"(?m)^    - lua_(?:processor|translator)@\*?cloud_pinyin_(?:processor|translator)[^\r\n]*\r?\n?","");
    }
    public static string CloudLoader(string source,string loader){
      string text=source.Replace("\r\n","\n");
      text=Regex.Replace(text,@"(?ms)^-- mason-cloud-loader-begin\n.*?^-- mason-cloud-loader-end[ \t]*\n?","");
      text=Regex.Replace(text,@"(?ms)^-- =+\n-- 云拼音[^\n]*\n.*?^if not ok then\n[ \t]*log\.error\([^\n]*\)\nend[ \t]*\n?","");
      return text.TrimEnd()+(String.IsNullOrWhiteSpace(text)?"":"\n\n")+loader.TrimEnd()+"\n";
    }
    public static string Appearance(string source){
      string text=source.Replace("\r\n","\n");string pattern=@"(?m)^  ['"+"\""+@"]?style/display_tray_icon['"+"\""+@"]?:[^\r\n]*";
      if(Regex.IsMatch(text,pattern))return Regex.Replace(text,pattern,"  style/display_tray_icon: false");
      var match=Regex.Match(text,@"(?m)^patch:\s*(?:#.*)?$");if(!match.Success)throw new InvalidDataException("外观配置使用了内联 patch，原文件已保留。");
      return text.Insert(match.Index+match.Length,"\n  style/display_tray_icon: false");
    }
    public static string Apply(string app,string user){
      app=Path.GetFullPath(app);user=Path.GetFullPath(user);
      if(!String.Equals(user.TrimEnd('\\'),MasonPaths.UserData(app).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("输入配置目录不匹配。");
      string resources=MasonPaths.RuntimeResources(app),backup=Path.Combine(MasonPaths.Backups(app),"输入配置-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,8));
      var changed=new List<string>();
      Action<string,byte[]> write=delegate(string relative,byte[] bytes){
        string target=Path.Combine(user,relative);if(File.Exists(target) && File.ReadAllBytes(target).SequenceEqual(bytes))return;
        if(File.Exists(target)){string saved=Path.Combine(backup,relative);Directory.CreateDirectory(Path.GetDirectoryName(saved));File.Copy(target,saved);}
        Directory.CreateDirectory(Path.GetDirectoryName(target));File.WriteAllBytes(target,bytes);if(!File.ReadAllBytes(target).SequenceEqual(bytes))throw new IOException("输入配置写入校验失败。");changed.Add(relative);
      };
      bool nativeColour=false;string server=Path.Combine(MasonPaths.Program(app),"WeaselServer.exe");
      if(File.Exists(server)){Mason.NativeUi.TextAdapter.Install(MasonPaths.Program(app),resources,Path.Combine(backup,"原生绘制"));nativeColour=Mason.NativeUi.TextAdapter.HasRoutes(server);}
      foreach(string name in new[]{"mason_modes.lua","mason_preedit.lua","mason_candidates.lua","mason_correction.lua","mason_correction_guard.lua","mason_learning.lua","mason_autonomous.lua","mason_cloud.lua","mason_shuangpin.lua","json.lua"})write(Path.Combine("lua",name),File.ReadAllBytes(Path.Combine(resources,"rime","lua",name)));
      string loader=Path.Combine(user,"rime.lua");write("rime.lua",new UTF8Encoding(false).GetBytes(CloudLoader(File.Exists(loader)?File.ReadAllText(loader,Encoding.UTF8):"",File.ReadAllText(Path.Combine(resources,"rime","rime.lua"),Encoding.UTF8))));
      string baseSchema=Path.Combine(user,"rime_frost.schema.yaml");if(File.Exists(baseSchema))write("rime_frost.schema.yaml",new UTF8Encoding(false).GetBytes(CloudSchema(File.ReadAllText(baseSchema,Encoding.UTF8))));
      string state=Path.Combine(user,"user.yaml");
      string schema=Path.Combine(user,"rime_frost.custom.yaml");write("rime_frost.custom.yaml",new UTF8Encoding(false).GetBytes(Patch(File.Exists(schema)?File.ReadAllText(schema,Encoding.UTF8):"patch:\n",File.Exists(state)?File.ReadAllText(state,Encoding.UTF8):"")));
      string appearance=Path.Combine(user,"weasel.custom.yaml");write("weasel.custom.yaml",new UTF8Encoding(false).GetBytes(Appearance(File.Exists(appearance)?File.ReadAllText(appearance,Encoding.UTF8):"patch:\n")));
      return new JavaScriptSerializer().Serialize(new{ok=true,changed=changed,backup=Directory.Exists(backup)?backup:"",controls=4,candidate_marks=false,correction=true,native_colour=nativeColour});
    }
  }
  public static class Program {
    [STAThread]public static int Main(string[] args){if(args.Length!=3)return 1;try{string report=InputConfiguration.Apply(args[0],args[1]);File.WriteAllText(args[2],report,new UTF8Encoding(false));return 0;}catch(Exception error){try{File.WriteAllText(args[2],new JavaScriptSerializer().Serialize(new{ok=false,message=error.Message}),new UTF8Encoding(false));}catch{}return 1;}}
  }
}
