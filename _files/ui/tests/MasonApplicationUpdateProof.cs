using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Mason.Install;

public static class MasonApplicationUpdateProof {
  sealed class Platform : IInstallPlatform,IInstallLayoutPlatform {
    public string Engine;
    public bool Running=true;
    public string Scenario;
    public int Stops,Migrations,Starts;
    public bool IsAdministrator {get{return true;}}
    public string CurrentUserSid {get{return "Mason.ApplicationUpdate.Proof";}}
    public string FindEngine(){return Engine;}
    public bool EngineUsable(string path){return path==Engine;}
    public void InstallEngine(string path,InstallPlan plan,Action tick){throw new Exception("Existing engine must be reused.");}
    public void RegisterEngine(InstallPlan plan,Action tick){throw new Exception("Existing input profiles must not be registered again.");}
    public void StopEngine(string path,Action tick){
      ++Stops;
      Running=Scenario=="still-running" && Stops==1;
    }
    public void ConfigureInterface(InstallPlan plan,Action tick){}
    public void Deploy(InstallPlan plan,Action tick){}
    public void Publish(InstallPlan plan,string backup,string[] skipped){}
    public void StartEngine(string path,Action tick){++Starts;Running=true;}
    public bool EngineRunning(string path){return Running;}
    public void MigrateLayout(InstallPlan plan,Action<ProgressEvent> progress,Action tick){
      Require(!Running,"Layout attempted with active engine.");
      ++Migrations;
      if((Scenario=="restart" && Migrations==1) || (Scenario=="retry" && Migrations<=2) || Scenario=="cancel"){
        Running=true;throw new EngineBusyException();
      }
      if(Scenario=="manual" && Migrations==1){Running=true;throw new IOException("Unexpected layout error");}
      if(Scenario=="after-layout")Running=true;
      plan.LayoutMigrated=true;
    }
    public bool LayoutReady(InstallPlan plan){return plan.LayoutMigrated;}
  }
  static void Text(string path,string text){Directory.CreateDirectory(Path.GetDirectoryName(path));File.WriteAllText(path,text,new UTF8Encoding(false));}
  static void Require(bool value,string message){if(!value)throw new InvalidOperationException(message);}
  public static int Main(string[] args){
    if(args.Length!=1)return 2;string root=Path.GetFullPath(args[0]);Directory.CreateDirectory(root);
    try{
      string[] cases={"normal","restart","still-running","retry","manual","after-layout","before-write","cancel","ordinary","outside"};
      foreach(string scenario in cases)Check(Path.Combine(root,scenario),scenario);
      Text(Path.Combine(root,"result.json"),InstallFiles.Json.Serialize(new{status="passed",scenarios=cases,existing_engine_reused=true,registration_unchanged=true,personal_files_preserved=9,traditional_mode_preserved=true,existing_installation_path=true,backup_created=true}));return 0;
    }catch(Exception error){Text(Path.Combine(root,"error.txt"),error.ToString());return 1;}
  }
  private static void Check(string root,string scenario){
      string target=Path.Combine(root,"Mason"),user=Path.Combine(target,"用户数据");
      string source=Path.Combine(user,"更新缓存",InstallFiles.ProductVersion+"-0123456789ab","Mason");
      if(scenario=="outside")source=Path.Combine(target,"other","Mason");
      var payload=new Dictionary<string,string>{{"_files/ui/Mason.Settings.exe","new application"},{"_files/scripts/fixture.py","new backend"},{"_files/rime/rime_frost.schema.yaml","switches:\n  - name: traditionalization\n    reset: 0\n"},{"_files/rime/rime_frost.dict.yaml","new bundled dictionary"},{"_files/rime/default.custom.yaml","patch:\n  schema_list:\n    - schema: rime_frost\n"},{"_files/rime/rime_frost.custom.yaml","patch:\n  switches/@1/reset: 0\n"},{"_files/rime/rime.lua","new lua loader"},{"_files/rime/lua/fixture.lua","new lua extension"}};
      foreach(var entry in payload)Text(Path.Combine(source,entry.Key.Replace('/',Path.DirectorySeparatorChar)),entry.Value);
      var entries=payload.Keys.Select(name=>{string path=Path.Combine(source,name.Replace('/',Path.DirectorySeparatorChar));return new ManifestEntry {Path=name,Bytes=new FileInfo(path).Length,Sha256=InstallFiles.Hash(path)};}).ToArray();
      Text(Path.Combine(source,"_files/install-manifest.json"),InstallFiles.Json.Serialize(new InstallManifest {Product="Mason",Version=InstallFiles.ProductVersion,Files=entries}));
      var personal=new Dictionary<string,string>{{"default.custom.yaml","# mason-shuangpin: {\"shuangpin_enabled\":true,\"shuangpin_scheme\":\"flypy\"}\npatch:\n  schema_list:\n    - schema: rime_frost\n  \"schema_list/@before 0\": {schema: mason_sp_flypy} # mason-shuangpin-active\n  menu/page_size: 8\n"},{"rime_frost.custom.yaml","patch:\n  switches/@1/reset: 1\n  mason_learning/flexible: true\n"},{"weasel.custom.yaml","patch:\n  style/font_point: 18\n  style/color_scheme: mini_graphite_dark\n"},{"user.yaml","var:\n  previously_selected_schema: mason_sp_flypy\n  personal_value: preserve\n"},{"custom_phrase.txt","我的习惯\twode\t100\n"},{"mason-learning.tsv","v3\tmason_sp_flypy:1001\tnihc\t你好\tn\tni hao\tselection\n"},{"mason_sp_flypy.schema.yaml","active generated double-pinyin scheme"},{"rime_frost.dict.yaml","# current online dictionary\n---\nname: rime_frost\nversion: 1.0.5\n...\n"},{"rime.lua","personal lua loader"}};
      foreach(var entry in personal)Text(Path.Combine(user,entry.Key),entry.Value);
      Text(Path.Combine(user,"build/rime_frost.prism.bin"),"prism");Text(Path.Combine(user,"build/rime_frost.table.bin"),"table");
      Text(Path.Combine(user,"build/rime_frost.schema.yaml"),"schema_id: rime_frost\nname: 麻绳输入法\nswitches:\n  - name: traditionalization\n    reset: 1\n");Text(Path.Combine(user,"build/default.yaml"),"schema_list:\n  - schema: rime_frost\n");
      string engine=Path.Combine(target,"程序");Directory.CreateDirectory(engine);var platform=new Platform {Engine=engine,Scenario=scenario};
      var plan=new InstallPlan {SourceDir=source,AppDir=target,EngineDir=engine,PreviousEngineDir=engine,UserDir=user,PreviousUserDir=user,UserSid=platform.CurrentUserSid,RunDir=Path.Combine(root,"运行记录"),Mode="Hant",ExistingVersion="2.4.8",ExistingComplete=true,ApplicationUpdate=scenario!="ordinary",UpdateDictionary=false,InstallCloud=false,EngineRegistered=true};
      ControlMessage pending=null;
      int failures=0;string error=null;
      var result=new CoreInstaller(plan,platform,delegate(ProgressEvent p){
        if(scenario=="before-write" && p.Phase=="files" && !p.Percent.HasValue)platform.Running=true;
        if(!p.NeedsAttention)return;
        ++failures;error=p.Error;
        bool retry=failures==1 && p.Phase=="layout" && (scenario=="manual" || scenario=="retry");
        pending=new ControlMessage {OperationId=p.OperationId,Action=retry?"retry":"cancel",Nonce=Guid.NewGuid().ToString("N")};
      },delegate{var command=pending;pending=null;return command;}).Run();
      Console.WriteLine("{0}: stops={1}, layout={2}, prompts={3}, success={4}",scenario,platform.Stops,platform.Migrations,failures,result.Ok);
      foreach(var entry in personal)Require(File.ReadAllText(Path.Combine(user,entry.Key),Encoding.UTF8)==entry.Value,"User content changed: "+entry.Key);
      if(scenario=="ordinary" || scenario=="outside"){
        Require(result.Canceled && error.Contains("互相包含") && platform.Stops==0 && platform.Migrations==0,"Nested folder guard failed.");return;
      }
      Require(platform.Running && platform.Starts==1,"Service not restored: "+scenario);
      if(scenario=="cancel"){
        Require(result.Canceled && failures==1 && platform.Stops==2 && platform.Migrations==2,"Unbounded retry or cancellation failed.");
        Require(!File.Exists(Path.Combine(target,"程序/资源/ui/Mason.Settings.exe")),"Files written while service busy.");return;
      }
      Require(result.Ok,scenario+": "+result.Message+" "+error);
      int migrations=scenario=="retry"?3:(scenario=="restart" || scenario=="manual")?2:1;
      int stops=scenario=="retry"?3:scenario=="normal"?1:2;
      int prompts=scenario=="retry" || scenario=="manual"?1:0;
      Require(platform.Stops==stops && platform.Migrations==migrations && failures==prompts,"Unexpected retry behavior: "+scenario);
      Require(File.ReadAllText(Path.Combine(user,"rime_frost.schema.yaml")).Contains("reset: 1"),"Traditional mode was lost.");
      Require(File.ReadAllText(Path.Combine(user,"lua/fixture.lua"))=="new lua extension","Updated runtime extension was not applied.");
      Require(File.ReadAllText(Path.Combine(target,"程序/资源/ui/Mason.Settings.exe"))=="new application","New application was not copied to the existing path.");
      Require(Directory.Exists(result.BackupDir),"Recovery backup missing.");
  }
}
