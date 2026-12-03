using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Interop;
using Mason;

public static class MasonInputContentProof {
  static readonly BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
  static object Read(SettingsWindow window,string name){return typeof(SettingsWindow).GetField(name,Hidden).GetValue(window);}
  static object Call(SettingsWindow window,string name,params object[] args){return typeof(SettingsWindow).GetMethod(name,Hidden).Invoke(window,args);}
  static void Check(bool value,string message){if(!value)throw new InvalidOperationException(message);}
  static TextBlock Find(DependencyObject node,string text){
    var block=node as TextBlock;if(block!=null && block.Text==text)return block;
    for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){var found=Find(VisualTreeHelper.GetChild(node,i),text);if(found!=null)return found;}
    return null;
  }
  static bool Button(DependencyObject node,string label){
    var button=node as SettingsButton;if(button!=null && button.Content!=null && Convert.ToString(button.Content)==label)return true;
    for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)if(Button(VisualTreeHelper.GetChild(node,i),label))return true;
    return false;
  }
  static void Pump(int milliseconds){var frame=new DispatcherFrame();var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(milliseconds)};timer.Tick+=delegate{timer.Stop();frame.Continue=false;};timer.Start();Dispatcher.PushFrame(frame);}
  static void Wait(Task task){for(int i=0;!task.IsCompleted && i<300;i++)Pump(20);Check(task.IsCompleted,"Private save timed out.");task.GetAwaiter().GetResult();}
  static void Layout(SettingsWindow window){var root=(Grid)Read(window,"root");root.Measure(new Size(908,740));root.Arrange(new Rect(0,0,908,740));root.UpdateLayout();}
  static void Scroll(SettingsWindow window,string heading){Layout(window);var list=(StackPanel)Read(window,"list");var block=Find(list,heading);Check(block!=null,"Missing heading: "+heading);double y=block.TransformToAncestor(list).Transform(new Point()).Y;((ScrollViewer)Read(window,"scroll")).ScrollToVerticalOffset(Math.Max(0,y-32));Pump(150);Layout(window);}
  static void Capture(SettingsWindow window,string file){Layout(window);var image=new RenderTargetBitmap(908,740,96,96,PixelFormats.Pbgra32);image.Render((Grid)Read(window,"root"));var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));using(var stream=File.Create(file))png.Save(stream);}
  [STAThread] public static int Main(string[] args){
    var json=new JavaScriptSerializer();var result=new Dictionary<string,object>();var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};SettingsWindow window=null;HwndSource surface=null;
    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
    try{
      var state=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(args[0],Encoding.UTF8));
      window=new SettingsWindow(new[]{"--backend",args[1]});Call(window,"LoadData",state,true);typeof(SettingsWindow).GetField("ready",Hidden).SetValue(window,true);
      var root=(Grid)Read(window,"root");window.Content=null;
      surface=new HwndSource(new HwndSourceParameters("Mason.OffscreenSettings") {Width=908,Height=740,PositionX=-32000,PositionY=-32000,WindowStyle=unchecked((int)0x80000000)});
      surface.RootVisual=root;Layout(window);Pump(180);
      Call(window,"Navigate","maintenance");Pump(360);Layout(window);
      var list=(StackPanel)Read(window,"list");Check(Find(list,"输入内容")==null && Find(list,"云候选")!=null,"The compact input switches were missing or a duplicate heading remained.");
      var cfg=(Dictionary<string,object>)Read(window,"cfg");
      var cloud=(SettingsSwitch)Read(window,"cloudSwitch");var emoji=(SettingsSwitch)Read(window,"emojiSwitch");
      Check(cloud!=null && cloud.IsChecked==false,"Cloud was not disabled initially.");
      Check(emoji!=null && emoji.IsChecked==false,"Legacy emoji preference was not loaded.");
      cloud.IsChecked=true;emoji.IsChecked=true;
      Check(Convert.ToBoolean(cfg["cloud_enabled"]) && Convert.ToBoolean(cfg["emoji_enabled"]),"Switches did not change configuration.");
      Wait((Task)Call(window,"Save"));
      var saved=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(args[2],Encoding.UTF8));
      var savedCfg=(Dictionary<string,object>)saved["cfg"];
      Check(Convert.ToBoolean(savedCfg["cloud_enabled"]) && Convert.ToBoolean(savedCfg["emoji_enabled"]),"Input content flags were not saved.");
      Check(((Grid)Read(window,"overlay")).Visibility==Visibility.Collapsed,"Save displayed a popup.");
      Call(window,"Reset");Check(!Convert.ToBoolean(cfg["cloud_enabled"]) && Convert.ToBoolean(cfg["emoji_enabled"]),"Reset defaults changed.");
      Call(window,"Theme","light");Pump(250);Scroll(window,"云候选");Capture(window,Path.Combine(args[3],"input-content-light.png"));
      Call(window,"Theme","dark");Pump(250);Scroll(window,"云候选");Capture(window,Path.Combine(args[3],"input-content-dark.png"));
      Call(window,"Theme","light");Pump(250);Call(window,"Navigate","guide");Pump(360);Layout(window);
      list=(StackPanel)Read(window,"list");
      Check(Find(list,"常用快捷键")==null,"Removed shortcut section remained.");
      foreach(var code in new[]{"uufh","uubq","uujt","uusx","uuszq","uupk","Win + .","uriyue"})Check(Find(list,code)!=null,"Missing guide code: "+code);
      Check(((Grid)Read(window,"footerRegion")).Visibility==Visibility.Visible,"About hid its footer.");
      ((SettingsSwitch)Read(window,"cloudSwitch")).IsChecked=true;
      Wait((Task)Call(window,"Save"));
      saved=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(args[2],Encoding.UTF8));
      Check(Convert.ToBoolean(((Dictionary<string,object>)saved["cfg"])["cloud_enabled"]),"Saving from About did not save the edited input settings.");
      cfg["fontsize"]=19;
      Call(window,"Reset");
      Check(!Convert.ToBoolean(cfg["cloud_enabled"]) && Convert.ToInt32(cfg["fontsize"])==19,"Reset from About did not preserve its last editable section scope.");
      Capture(window,Path.Combine(args[3],"guide-symbols.png"));
      Call(window,"LocateUpdateButton",false);Pump(380);Capture(window,Path.Combine(args[3],"guide-about.png"));
      result["status"]="passed";result["window_shown"]=false;result["cloud_default_disabled"]=true;result["emoji_choice_preserved"]=true;
      result["save_and_reset"]=true;result["about_footer_persistent"]=true;
    }catch(Exception error){result["status"]="failed";result["error"]=error.ToString();}
    finally{if(surface!=null){surface.RootVisual=null;surface.Dispose();}if(window!=null)window.Close();app.Shutdown();File.WriteAllText(Path.Combine(args[3],"result.json"),json.Serialize(result),new UTF8Encoding(false));}
    return Convert.ToString(result["status"])=="passed"?0:1;
  }
}
