using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// Build as a console EXE referencing System.Web.Extensions. Pass a new test directory and Mason.Server.exe.
// Only the fixture EXEs observe the temporary profile; the live input method is never stopped.
public static class MasonVoiceRecoveryProof {
  static string Here { get { return AppDomain.CurrentDomain.BaseDirectory; } }
  static void Require(bool ok, string message) { if (!ok) throw new Exception(message); }
  static void Text(string path,string value) { File.WriteAllText(path,value,new UTF8Encoding(false)); }
  static Process Launch(string exe, string args) {
    return Process.Start(new ProcessStartInfo(exe,args){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe),WindowStyle=ProcessWindowStyle.Hidden,CreateNoWindow=true});
  }
  static void Wait(Func<bool> ready, int seconds, string message) {
    var timer=Stopwatch.StartNew();
    while(!ready()){if(timer.Elapsed.TotalSeconds>=seconds)throw new Exception(message);Thread.Sleep(50);}
  }
  static string Instance(string user) {
    using(var hash=SHA256.Create())return @"Local\MasonVoice-"+BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(user.ToUpperInvariant())),0,16).Replace("-","");
  }
  static int Main(string[] args) {
    string file=System.Reflection.Assembly.GetExecutingAssembly().Location;
    string name=Path.GetFileName(file);
    if(name=="WeaselServer.exe"){
      string stop=Path.Combine(Here,"exit");
      if(args.Length==1 && args[0]=="/quit"){Text(stop,"stop");return 0;}
      Wait(()=>File.Exists(stop),60,"test engine timeout");return 0;
    }
    if(name=="Mason.Voice.exe"){
      string user=args[0];
      using(var stop=new EventWaitHandle(false,EventResetMode.AutoReset,Instance(user)+"-Stop")){
        File.AppendAllText(Path.Combine(user,"starts"),Process.GetCurrentProcess().Id+"\n");
        for(int i=0;i<1200 && !stop.WaitOne(50);i++){
          if(File.Exists(Path.Combine(user,"interrupt"))){File.Delete(Path.Combine(user,"interrupt"));return 7;}
        }
      }
      return 0;
    }
    try {
      Require(args.Length==2,"Pass new directory and Mason.Server.exe");
      string app=Path.GetFullPath(args[0]);
      Require(!Directory.Exists(app),"Use a new test directory.");
      string engine=Path.Combine(app,"程序"),userdir=Path.Combine(app,"用户数据"),ui=Path.Combine(engine,"资源","ui"),logs=Path.Combine(app,"日志");
      string model=Path.Combine(userdir,"voice-model-paraformer");
      foreach(var d in new[]{ui,model,logs})Directory.CreateDirectory(d);
      foreach(var f in new[]{"encoder.int8.onnx","decoder.int8.onnx","tokens.txt","sherpa-onnx-c-api.dll","onnxruntime.dll","onnxruntime_providers_shared.dll"})Text(Path.Combine(model,f),"test");
      string launcher=Path.Combine(engine,"Mason.Server.exe"),cfg=Path.Combine(userdir,"mason-voice.json"),starts=Path.Combine(userdir,"starts"),flag=Path.Combine(userdir,"interrupt");
      string on="{\"enabled\":true,\"trigger\":\"tap\",\"key\":179,\"modifiers\":0}",off=on.Replace("true","false");
      File.Copy(args[1],launcher);File.Copy(file,Path.Combine(engine,"WeaselServer.exe"));File.Copy(file,Path.Combine(ui,"Mason.Voice.exe"));
      Text(Path.Combine(engine,"mason-runtime.json"),new JavaScriptSerializer().Serialize(new{product="Mason",app_dir=app,user_dir=userdir,log_dir=logs}));
      Text(cfg,on);
      Func<int> count=()=>File.Exists(starts)?File.ReadAllLines(starts).Length:0;
      using(var launch=Launch(launcher,""))Require(launch.WaitForExit(5000)&&launch.ExitCode==0,"start failed");
      Wait(()=>count()==1,6,"no initial voice");
      Thread.Sleep(1400);
      using(var second=Launch(launcher,"--watch-voice"))Require(second.WaitForExit(1800),"duplicate watcher");
      var watch=Stopwatch.StartNew();Text(flag,"exit");
      Wait(()=>count()==2,5,"no recovery");
      Console.WriteLine("Recovery after simulated exit: "+watch.ElapsedMilliseconds+" ms");
      Text(flag,"exit");watch.Restart();Wait(()=>count()==3,7,"no retry");
      Require(watch.ElapsedMilliseconds>=1300,"restart loop too fast");
      Console.WriteLine("Repeated failure backoff: "+watch.ElapsedMilliseconds+" ms");
      Text(cfg,off);Text(flag,"exit");
      Thread.Sleep(5300);Require(count()==3,"off setting ignored");
      Text(cfg,on);Wait(()=>count()==4,5,"no recovery after enable");
      using(var quit=Launch(launcher,"/quit"))Require(quit.WaitForExit(6000)&&quit.ExitCode==0,"quit failed");
      Thread.Sleep(1500);
      string log=File.ReadAllText(Path.Combine(logs,"语音自动恢复.log"));
      Require(count()==4 && log.Contains("watch.stopped"),"restart after quit");
      using(var free=new FileStream(launcher,FileMode.Open,FileAccess.Read,FileShare.None)){}
      Console.WriteLine("PASS: singleton, enabled, disabled, automatic recovery, backoff, /quit, file unlocked");return 0;
    }catch(Exception e){Console.Error.WriteLine(e);return 1;}
  }
}
