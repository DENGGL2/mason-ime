using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using IOPath = System.IO.Path;
using Mason.Common;

[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName=".NET Framework 4.8")]

[assembly: AssemblyTitle("麻绳输入法 · 设置")]
[assembly: AssemblyProduct("Mason")]
[assembly: AssemblyDescription("麻绳输入法设置")]
[assembly: AssemblyVersion("2.5.1.0")]
[assembly: AssemblyFileVersion("2.5.1.0")]

namespace Mason {
  // Data checked against FlClash v0.9.3 and its pinned prism_ui dependency.
  public static class Motion {
    public const int ThemeMs = 200, LookMs = 200, InkFadeMs = 200, TintReleaseMs = 250;
    public const int SegmentMs = 250, CheckMs = 200, DialogMs = 404;
    public static readonly CubicEase OutCubic = new CubicEase(.215,.61,.355,1);
    public static readonly CubicEase OutBack = new CubicEase(.175,.885,.32,1.275);
    public static readonly CubicEase FastOutSlowIn = new CubicEase(.4,0,.2,1);
    public static readonly CubicEase InOut = new CubicEase(.42,0,.58,1);
    public static readonly AlertEase Alert = new AlertEase();
    public static bool Enabled { get { return SystemParameters.ClientAreaAnimation; } }
    public static DoubleAnimation Number(double from,double to,int ms,IEasingFunction ease) {
      return new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(Enabled?ms:0)) { EasingFunction=ease, FillBehavior=FillBehavior.HoldEnd };
    }
    public static void Color(SolidColorBrush brush,Color target,int ms,IEasingFunction ease) {
      Color from=brush.Color;
      brush.BeginAnimation(SolidColorBrush.ColorProperty,null);
      brush.Color=target;
      if (Enabled && from!=target) brush.BeginAnimation(SolidColorBrush.ColorProperty,
        new ColorAnimation(from,target,TimeSpan.FromMilliseconds(ms)) {EasingFunction=ease,FillBehavior=FillBehavior.Stop});
    }
    public static void Scale(ScaleTransform scale,double target,int duration) {
      if((double)scale.GetAnimationBaseValue(ScaleTransform.ScaleXProperty)==target)return;
      double current=scale.ScaleX;
      scale.BeginAnimation(ScaleTransform.ScaleXProperty,null);
      scale.BeginAnimation(ScaleTransform.ScaleYProperty,null);
      scale.ScaleX=scale.ScaleY=target;
      if(!Enabled || current==target)return;
      var animation=Number(current,target,duration,FastOutSlowIn);
      animation.FillBehavior=FillBehavior.Stop;
      scale.BeginAnimation(ScaleTransform.ScaleXProperty,animation);
      scale.BeginAnimation(ScaleTransform.ScaleYProperty,animation);
    }
  }
  public sealed class CubicEase : EasingFunctionBase {
    private double x1,y1,x2,y2;
    public CubicEase(double a,double b,double c,double d) {x1=a;y1=b;x2=c;y2=d;EasingMode=EasingMode.EaseIn;}
    public CubicEase() : this(0,0,1,1) {}
    protected override Freezable CreateInstanceCore() {return new CubicEase(x1,y1,x2,y2);}
    private double Bezier(double t,double a,double b) {double s=1-t;return 3*s*s*t*a+3*s*t*t*b+t*t*t;}
    protected override double EaseInCore(double t) {
      if (t<=0 || t>=1) return t;
      double low=0,high=1,mid=.5;
      for(int i=0;i<24;i++){mid=(low+high)/2;if(Bezier(mid,x1,x2)<t)low=mid;else high=mid;}
      return Bezier(mid,y1,y2);
    }
  }
  public sealed class AlertEase : EasingFunctionBase {
    // Flutter withDurationAndBounce(275ms,bounce=0): omega=2*pi/.275.
    // prism_ui's SpringCurve adds residual*t over 404ms to finish at exactly 1.
    private const double Omega=2*Math.PI/.275;
    public AlertEase(){EasingMode=EasingMode.EaseIn;}
    private double Position(double seconds){return 1-(1+Omega*seconds)*Math.Exp(-Omega*seconds);}
    protected override double EaseInCore(double t){return Position(t*.404)+(1-Position(.404))*t;}
    protected override Freezable CreateInstanceCore(){return new AlertEase();}
  }
  public sealed class SmoothSurface : FrameworkElement {
    public static readonly DependencyProperty FillProperty=DependencyProperty.Register("Fill",typeof(Brush),typeof(SmoothSurface),new FrameworkPropertyMetadata(null,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeProperty=DependencyProperty.Register("Stroke",typeof(Brush),typeof(SmoothSurface),new FrameworkPropertyMetadata(null,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeWidthProperty=DependencyProperty.Register("StrokeWidth",typeof(Thickness),typeof(SmoothSurface),new FrameworkPropertyMetadata(new Thickness(),FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RadiusProperty=DependencyProperty.Register("Radius",typeof(CornerRadius),typeof(SmoothSurface),new FrameworkPropertyMetadata(new CornerRadius(),FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush Fill {get{return (Brush)GetValue(FillProperty);}set{SetValue(FillProperty,value);}}
    public Brush Stroke {get{return (Brush)GetValue(StrokeProperty);}set{SetValue(StrokeProperty,value);}}
    public Thickness StrokeWidth {get{return (Thickness)GetValue(StrokeWidthProperty);}set{SetValue(StrokeWidthProperty,value);}}
    public CornerRadius Radius {get{return (CornerRadius)GetValue(RadiusProperty);}set{SetValue(RadiusProperty,value);}}
    public SmoothSurface(){SnapsToDevicePixels=false;RenderOptions.SetEdgeMode(this,EdgeMode.Unspecified);}
    protected override void OnRender(DrawingContext dc){
      double stroke=Stroke==null?0:StrokeWidth.Left,half=stroke/2;
      double w=Math.Max(0,ActualWidth-stroke),h=Math.Max(0,ActualHeight-stroke);
      if(w<=0 || h<=0)return;
      double radius=Math.Max(0,Radius.TopLeft-half);
      dc.DrawRoundedRectangle(Fill,stroke>0?new Pen(Stroke,stroke):null,new Rect(half,half,w,h),radius,radius);
    }
  }
  public sealed class SettingsButton : Button {
    public const double SharedCornerRadius=22;
    public string Kind,Caption,IconKey;
    public bool Selected,Ink;
    private SettingsWindow owner;
    private Border tint,hover;
    private SolidColorBrush back,fore,line;
    private readonly ScaleTransform pressScale;
    private static ControlTemplate template=(ControlTemplate)XamlReader.Parse(@"
      <ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' xmlns:local='clr-namespace:Mason;assembly=Mason.Settings' TargetType='{x:Type Button}'>
        <Grid>
          <local:SmoothSurface Fill='{TemplateBinding Background}' Stroke='{TemplateBinding BorderBrush}' StrokeWidth='{TemplateBinding BorderThickness}' Radius='{Binding Tag,RelativeSource={RelativeSource TemplatedParent}}'/>
          <Border x:Name='PART_Hover' Background='{TemplateBinding Foreground}' Opacity='0' CornerRadius='{Binding Tag,RelativeSource={RelativeSource TemplatedParent}}'/>
          <Border x:Name='PART_Tint' Background='{TemplateBinding Foreground}' Opacity='0' CornerRadius='{Binding Tag,RelativeSource={RelativeSource TemplatedParent}}'/>
          <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' Margin='{TemplateBinding Padding}'/>
        </Grid>
        <ControlTemplate.Triggers>
          <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>");
    private static readonly Dictionary<double,Style> focusStyles=new Dictionary<double,Style>();
    private static Style FocusStyle(double corner){
      double radius=Math.Max(0,corner-3);Style style;
      if(!focusStyles.TryGetValue(radius,out style)){
        style=(Style)XamlReader.Parse(@"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type Control}'><Setter Property='Template'><Setter.Value><ControlTemplate><Border BorderBrush='#808080' BorderThickness='1' CornerRadius='"+radius.ToString(CultureInfo.InvariantCulture)+@"' Margin='3'/></ControlTemplate></Setter.Value></Setter></Style>");
        focusStyles[radius]=style;
      }
      return style;
    }
    public SettingsButton(SettingsWindow window,string text,Action action,double width,string kind,string icon,bool selected,double height) {
      owner=window;Caption=text;Kind=kind;IconKey=icon;Selected=selected;Ink=kind=="palette";
      double corner=kind=="palette"?Math.Min(width,height)/2:kind=="primary"?height/2:SharedCornerRadius;
      Width=width;Height=height;Template=template;Tag=new CornerRadius(corner);
      BorderThickness=new Thickness(kind=="text" || kind=="primary" || kind=="nav"?0:1.25);
      Cursor=Cursors.Hand;Focusable=true;FocusVisualStyle=FocusStyle(corner);Padding=new Thickness(12,0,12,0);
      back=new SolidColorBrush();fore=new SolidColorBrush();line=new SolidColorBrush();
      Background=back;Foreground=fore;BorderBrush=line;
      if(kind=="secondary" || kind=="palette"){
        pressScale=new ScaleTransform(1,1);
        RenderTransformOrigin=new Point(.5,.5);
        RenderTransform=pressScale;
      }
      ApplyColors(false);
      if(text!=null) {
        var stack=new StackPanel {Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        if(icon!=null) stack.Children.Add(owner.Glyph(icon,18,fore,new Thickness(0,0,8,0)));
        stack.Children.Add(new TextBlock {Text=text,FontSize=14,Foreground=fore,VerticalAlignment=VerticalAlignment.Center});
        Content=stack;
      }
      AutomationProperties.SetName(this,text??kind);
      Click+=delegate {if(action!=null)action();};
      PreviewMouseLeftButtonDown+=delegate {
        if(!IsEnabled)return;
        if(tint!=null){tint.BeginAnimation(OpacityProperty,null);tint.Opacity=.1;}
        if(pressScale!=null)Motion.Scale(pressScale,.97,100);
      };
      PreviewMouseLeftButtonUp+=delegate {ReleaseTint();};
      MouseLeave+=delegate {if(hover!=null)hover.Opacity=0;ReleaseTint();};
      MouseEnter+=delegate {if(hover!=null && IsEnabled)hover.Opacity=.04;};
      owner.Buttons.Add(this);
    }
    public override void OnApplyTemplate(){base.OnApplyTemplate();tint=GetTemplateChild("PART_Tint") as Border;hover=GetTemplateChild("PART_Hover") as Border;}
    private void ReleaseTint(){
      if(tint!=null && tint.Opacity>0){
        var fade=Motion.Number(tint.Opacity,0,Ink?Motion.InkFadeMs:Motion.TintReleaseMs,Motion.InOut);
        fade.FillBehavior=FillBehavior.Stop;
        tint.Opacity=0;
        tint.BeginAnimation(OpacityProperty,fade);
      }
      if(pressScale!=null)Motion.Scale(pressScale,1,160);
    }
    public void SetSelected(bool selected){SetSelected(selected,Motion.LookMs,Motion.FastOutSlowIn);}
    public void SetSelected(bool selected,int ms,IEasingFunction ease){Selected=selected;ApplyColors(true,ms,ease);}
    public void ApplyColors(bool animate){ApplyColors(animate,Motion.LookMs,Motion.FastOutSlowIn);}
    public void ApplyColors(bool animate,int ms,IEasingFunction ease) {
      Color b=Kind=="text"?Colors.Transparent:owner.ColorOf(Selected?"selected":"surface");
      if(Kind=="primary")b=owner.ColorOf("primary");
      if(Kind=="nav")b=Colors.Transparent;
      Color f=owner.ColorOf(Kind=="primary"?"onPrimary":"text");
      Color l=owner.ColorOf(Selected?"outline":"line");
      if(animate){Motion.Color(back,b,ms,ease);Motion.Color(fore,f,ms,ease);Motion.Color(line,l,ms,ease);}
      else{back.Color=b;fore.Color=f;line.Color=l;}
    }
  }
  public sealed class SettingsSwitch : System.Windows.Controls.Primitives.ToggleButton {
    public const double TrackWidth=52,TrackHeight=32,InteractionWidth=64,InteractionHeight=48;
    private SettingsWindow owner;
    public static readonly DependencyProperty PositionProperty=DependencyProperty.Register("Position",typeof(double),typeof(SettingsSwitch),new FrameworkPropertyMetadata(0.0,FrameworkPropertyMetadataOptions.AffectsRender));
    public double Position {get{return (double)GetValue(PositionProperty);}set{SetValue(PositionProperty,value);}}
    public SettingsSwitch(SettingsWindow window,bool selected,string label="模糊音"){
      owner=window;Width=InteractionWidth;Height=InteractionHeight;IsThreeState=false;IsChecked=selected;
      Position=selected?1:0;OverridesDefaultStyle=true;Template=null;FocusVisualStyle=null;
      Cursor=Cursors.Hand;Focusable=true;SnapsToDevicePixels=false;RenderOptions.SetEdgeMode(this,EdgeMode.Unspecified);
      AutomationProperties.SetName(this,label);
    }
    protected override void OnChecked(RoutedEventArgs e){base.OnChecked(e);UpdatePosition(true);}
    protected override void OnUnchecked(RoutedEventArgs e){base.OnUnchecked(e);UpdatePosition(false);}
    private void UpdatePosition(bool selected){
      double current=Position;BeginAnimation(PositionProperty,null);Position=selected?1:0;
      if(IsLoaded && Motion.Enabled)BeginAnimation(PositionProperty,Motion.Number(current,selected?1:0,200,Motion.FastOutSlowIn));
      InvalidateVisual();
    }
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e){base.OnPropertyChanged(e);if(e.Property==IsPressedProperty || e.Property==IsMouseOverProperty || e.Property==IsEnabledProperty || e.Property==IsKeyboardFocusedProperty)InvalidateVisual();}
    protected override void OnRender(DrawingContext dc){
      if(owner==null)return;double p=Math.Max(0,Math.Min(1,Position));double x=(ActualWidth-TrackWidth)/2,y=(ActualHeight-TrackHeight)/2;
      dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,ActualWidth,ActualHeight));
      if(!IsEnabled)dc.PushOpacity(.38);
      dc.PushOpacity(1-p);dc.DrawRoundedRectangle(owner.BrushOf("switchTrack"),new Pen(owner.BrushOf("switchOutline"),2),new Rect(x+1,y+1,TrackWidth-2,TrackHeight-2),15,15);dc.Pop();
      dc.PushOpacity(p);dc.DrawRoundedRectangle(owner.BrushOf("primary"),null,new Rect(x,y,TrackWidth,TrackHeight),16,16);dc.Pop();
      double radius=8+4*p;var center=new Point(x+16+20*p,y+16);
      dc.PushOpacity(1-p);dc.DrawEllipse(owner.BrushOf("switchOutline"),null,center,radius,radius);dc.Pop();
      dc.PushOpacity(p);dc.DrawEllipse(owner.BrushOf("onPrimary"),null,center,radius,radius);dc.Pop();
      if(!IsEnabled)dc.Pop();
    }
  }

  public sealed class SettingsSlider : Slider {
    public const double InteractionHeight=72,ThumbInteractionWidth=96;
    private SettingsWindow owner;
    private double dragOffset;
    public SettingsSlider(SettingsWindow window,double min,double max,double value,string name) {
      owner=window;Minimum=min;Maximum=max;Value=value;Height=InteractionHeight;Focusable=true;
      OverridesDefaultStyle=true;Template=null;FocusVisualStyle=null;SmallChange=1;LargeChange=1;
      AutomationProperties.SetName(this,name);
      ValueChanged+=delegate {InvalidateVisual();};
    }
    protected override void OnRender(DrawingContext dc) {
      base.OnRender(dc);double width=Math.Max(12,ActualWidth);double x=6+(width-12)*(Value-Minimum)/(Maximum-Minimum),y=ActualHeight/2,half=Math.Min(16,y-2);
      dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,width,ActualHeight));
      dc.DrawRoundedRectangle(owner.BrushOf("sliderTrack"),null,new Rect(0,y-4,width,8),4,4);
      dc.DrawRoundedRectangle(owner.BrushOf("primary"),null,new Rect(0,y-4,Math.Max(4,x),8),4,4);
      dc.DrawRoundedRectangle(owner.BrushOf("soft"),null,new Rect(x-6,y-half-1,12,half*2+2),6,6);
      dc.DrawRoundedRectangle(owner.BrushOf("primary"),null,new Rect(x-2,y-half,4,half*2),2,2);
      if(IsKeyboardFocused)dc.DrawRoundedRectangle(null,new Pen(owner.BrushOf("muted"),1),new Rect(x-7,y-half-2,14,half*2+4),4,4);
    }
    private void Pick(Point point){Value=Math.Round(Minimum+Math.Max(0,Math.Min(1,(point.X-6)/Math.Max(1,ActualWidth-12)))*(Maximum-Minimum));}
    private void BeginDrag(Point point){
      double center=6+(Math.Max(12,ActualWidth)-12)*(Value-Minimum)/(Maximum-Minimum);
      dragOffset=Math.Abs(point.X-center)<=ThumbInteractionWidth/2?point.X-center:0;
      MoveDrag(point);
    }
    private void MoveDrag(Point point){Pick(new Point(point.X-dragOffset,point.Y));}
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){if(owner.Busy)return;Focus();CaptureMouse();BeginDrag(e.GetPosition(this));e.Handled=true;}
    protected override void OnMouseMove(MouseEventArgs e){if(IsMouseCaptured && !owner.Busy)MoveDrag(e.GetPosition(this));}
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){if(IsMouseCaptured)ReleaseMouseCapture();dragOffset=0;e.Handled=true;}
    protected override void OnLostMouseCapture(MouseEventArgs e){dragOffset=0;base.OnLostMouseCapture(e);}
    protected override void OnKeyDown(KeyEventArgs e){if(owner.Busy)return;if(e.Key==Key.Left || e.Key==Key.Down)Value=Math.Max(Minimum,Value-1);else if(e.Key==Key.Right || e.Key==Key.Up)Value=Math.Min(Maximum,Value+1);else if(e.Key==Key.Home)Value=Minimum;else if(e.Key==Key.End)Value=Maximum;else{base.OnKeyDown(e);return;}e.Handled=true;}
  }
  public sealed class Backend {
    private string script,python;
    public Backend(string path){script=path;python=FindPython();}
    public static string Quote(string text){return "\""+text.Replace("\"","\\\"")+"\"";}
    private static string FindPython() {
      string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
      foreach(string version in new[]{"314","313","312","311","310"}){
        string candidate=IOPath.Combine(local,"Programs","Python","Python"+version,"python.exe");if(File.Exists(candidate))return candidate;
      }
      foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine}){
        using(var key=hive.OpenSubKey(@"SOFTWARE\Python\PythonCore"))if(key!=null)foreach(string version in key.GetSubKeyNames().OrderByDescending(x=>x)){
          using(var install=key.OpenSubKey(version+@"\InstallPath"))if(install!=null){string candidate=install.GetValue("ExecutablePath") as string;
            if(String.IsNullOrEmpty(candidate)){string folder=install.GetValue(null) as string;if(folder!=null)candidate=IOPath.Combine(folder,"python.exe");}
            if(candidate!=null && File.Exists(candidate))return candidate;
          }
        }
      }
      return "python.exe";
    }
    public Task<Dictionary<string,object>> Run(string action,object payload,Action<string> progress) {
      return RunEvents(action,payload,progress==null?null:(Action<Dictionary<string,object>>)(item=>progress(item.ContainsKey("message")?Convert.ToString(item["message"]):"")),CancellationToken.None);
    }
    public Task<Dictionary<string,object>> RunEvents(string action,object payload,Action<Dictionary<string,object>> progress,CancellationToken cancellation) {
      return Task.Run(delegate {
        var json=new JavaScriptSerializer {MaxJsonLength=Int32.MaxValue};
        var info=new ProcessStartInfo(python,Quote(script)+" "+action) {UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        using(var process=Process.Start(info)) {
          using(var registration=cancellation.Register(delegate{try{if(!process.HasExited)process.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}})){
          var errors=process.StandardError.ReadToEndAsync();
          string request=json.Serialize(payload??new object());
          request=System.Text.RegularExpressions.Regex.Replace(request,@"[^\x00-\x7F]",match=>@"\u"+((int)match.Value[0]).ToString("x4"));
          process.StandardInput.Write(request);process.StandardInput.Close();
          Dictionary<string,object> result=null;string line;
          while((line=process.StandardOutput.ReadLine())!=null){
            var item=json.Deserialize<Dictionary<string,object>>(line);
            if(Convert.ToString(item["type"])=="progress"){if(progress!=null)progress(item);}
            else result=item;
          }
          process.WaitForExit();string error=errors.Result;
          cancellation.ThrowIfCancellationRequested();
          if(result==null)throw new InvalidOperationException(String.IsNullOrWhiteSpace(error)?"未能读取设置，请确认 Python 3 已安装。":error);
          return result;
          }
        }
      });
    }
  }
  public sealed class SettingsInstance : IDisposable {
    private readonly string pipeName;
    private readonly Mutex mutex;
    private bool owned;
    private volatile bool closing;
    private NamedPipeServerStream pending;
    public SettingsInstance():this(WindowsIdentity.GetCurrent().User.Value){}
    public SettingsInstance(string scope){pipeName="Mason.Settings."+scope;mutex=new Mutex(false,@"Local\"+pipeName);}
    public bool TryOwn(){try{owned=mutex.WaitOne(0);}catch(AbandonedMutexException){owned=true;}return owned;}
    public bool Send(string command){
      for(int attempt=0;attempt<12;attempt++){
        try{using(var client=new NamedPipeClientStream(".",pipeName,PipeDirection.Out)){client.Connect(150);using(var writer=new StreamWriter(client,new UTF8Encoding(false))){writer.WriteLine(command);writer.Flush();}return true;}}
        catch(IOException){}catch(TimeoutException){}
        Thread.Sleep(80);
      }
      return false;
    }
    public void Listen(Action<string> receive){
      if(!owned)throw new InvalidOperationException("The settings instance is not owned.");
      var listener=new Thread(delegate(){while(!closing){
        try{using(var server=new NamedPipeServerStream(pipeName,PipeDirection.In,1,PipeTransmissionMode.Byte,PipeOptions.None)){
          pending=server;if(closing)return;server.WaitForConnection();string command;using(var reader=new StreamReader(server,Encoding.UTF8))command=reader.ReadLine();pending=null;
          if(!closing && command!=null && command.Length<=80)receive(command);
        }}catch(IOException){}catch(ObjectDisposedException){}
      }});listener.IsBackground=true;listener.Start();
    }
    public void Dispose(){closing=true;var stream=pending;if(stream!=null)try{stream.Dispose();}catch{}if(owned){mutex.ReleaseMutex();owned=false;}mutex.Dispose();}
  }
  // Keep the list laid out at its full extent and move its visual inside the viewport.
  internal sealed class SettingsScrollSurface : Decorator, IScrollInfo {
    public const double LineHeight=16;
    private readonly TranslateTransform position=new TranslateTransform();
    private Size viewport;
    private double extentHeight,offset;

    public SettingsScrollSurface(FrameworkElement content) {
      ClipToBounds=true;
      Child=content;
      content.RenderTransform=position;
    }

    public ScrollViewer ScrollOwner {get;set;}
    public bool CanHorizontallyScroll {get;set;}
    public bool CanVerticallyScroll {get;set;}
    public double ExtentWidth {get{return viewport.Width;}}
    public double ExtentHeight {get{return extentHeight;}}
    public double ViewportWidth {get{return viewport.Width;}}
    public double ViewportHeight {get{return viewport.Height;}}
    public double HorizontalOffset {get{return 0;}}
    public double VerticalOffset {get{return offset;}}
    public double ScrollableHeight {get{return Math.Max(0,ExtentHeight-ViewportHeight);}}

    protected override Size MeasureOverride(Size available) {
      Child.Measure(new Size(available.Width,Double.PositiveInfinity));
      Size desired=Child.DesiredSize;
      var measured=new Size(Math.Min(available.Width,desired.Width),Math.Min(available.Height,desired.Height));
      UpdateViewport(Double.IsInfinity(available.Width)?measured.Width:available.Width,measured.Height,desired.Height);
      return measured;
    }

    protected override Size ArrangeOverride(Size size) {
      double fullHeight=Math.Max(size.Height,Child.DesiredSize.Height);
      Child.Arrange(new Rect(0,0,size.Width,fullHeight));
      UpdateViewport(size.Width,size.Height,fullHeight);
      return size;
    }

    private void UpdateViewport(double width,double height,double contentHeight) {
      var size=new Size(width,height);
      if(viewport==size && extentHeight==contentHeight)return;
      viewport=size;
      extentHeight=contentHeight;
      offset=Math.Min(offset,ScrollableHeight);
      position.Y=-offset;
      if(ScrollOwner!=null)ScrollOwner.InvalidateScrollInfo();
    }

    public void SetVerticalOffset(double value) {
      if(Double.IsNaN(value))return;
      double next=Math.Max(0,Math.Min(value,ScrollableHeight));
      if(next==offset)return;
      offset=next;
      position.Y=-offset;
      if(ScrollOwner!=null)ScrollOwner.InvalidateScrollInfo();
    }

    public void LineUp(){SetVerticalOffset(offset-LineHeight);}
    public void LineDown(){SetVerticalOffset(offset+LineHeight);}
    public void PageUp(){SetVerticalOffset(offset-ViewportHeight);}
    public void PageDown(){SetVerticalOffset(offset+ViewportHeight);}
    public void MouseWheelUp(){MoveWheel(-1);}
    public void MouseWheelDown(){MoveWheel(1);}
    private void MoveWheel(int direction) {
      int lines=SystemParameters.WheelScrollLines;
      SetVerticalOffset(offset+direction*(lines<0?ViewportHeight:LineHeight*lines));
    }
    public void SetHorizontalOffset(double value){}
    public void LineLeft(){}
    public void LineRight(){}
    public void PageLeft(){}
    public void PageRight(){}
    public void MouseWheelLeft(){}
    public void MouseWheelRight(){}

    public Rect MakeVisible(Visual visual,Rect rectangle) {
      if(visual==null || rectangle.IsEmpty || !IsAncestorOf(visual))return Rect.Empty;
      var bounds=visual.TransformToAncestor(this).TransformBounds(rectangle);
      double before=offset;
      if(bounds.Top<0 || bounds.Height>ViewportHeight)SetVerticalOffset(offset+bounds.Top);
      else if(bounds.Bottom>ViewportHeight)SetVerticalOffset(offset+bounds.Bottom-ViewportHeight);
      bounds.Offset(0,before-offset);
      bounds.Intersect(new Rect(new Point(),viewport));
      return bounds;
    }
  }

  public sealed partial class SettingsWindow : Window {
    private const double CaptionHeight=32,CaptionButtonWidth=46,ResizeEdge=6,ActionAreaHeight=32,ListEdgePadding=8;
    private const double ListFadeExtent=80,TopFadeExtent=ListFadeExtent-CaptionHeight,FocusInset=TopFadeExtent+ListEdgePadding;
    private const double HeadingInset=FocusInset/2,SectionGap=19,SectionPadding=14,SectionActionGap=16,GuideRowGap=10;
    private const string DictionaryProject="https://github.com/gaboolic/rime-frost";
    private const int ScrollMs=308,WheelMs=150,NavMs=220;
    private static readonly CubicEase ScrollEase=new CubicEase(.25,.10,.25,1);
    private static readonly string[] SectionIds={"appearance","maintenance","guide"};
    private static readonly string[] SectionNames={"外观","输入","关于"};
    public readonly List<SettingsButton> Buttons=new List<SettingsButton>();
    private readonly Dictionary<string,SolidColorBrush> brushes=new Dictionary<string,SolidColorBrush>();
    private readonly Dictionary<string,string> icons=new Dictionary<string,string> {
      {"appearance","\ue790"},{"maintenance","\ue765"},{"guide","\ue82d"},{"menu","\ue700"},
      {"grid","\ue80a"},{"color","\ue790"},{"radius","\ue739"},{"font","\ue8d2"},{"preview","\ue765"},
      {"sun","\ue706"},{"moon","\ue708"},{"add","\ue710"},{"save","\ue74e"},{"update","\ue896"},
      {"check","\ue8fb"},{"folder","\ue8b7"},{"refresh","\ue72c"},{"tools","\ue713"}
    };
    private readonly string[] names={"石墨灰","晴空蓝","薄雾紫","青松绿"};
    private readonly string[] palettes={"graphite","fluent","violet","sage"};
    private readonly string[] light={"#252525","#2563EB","#7958D6","#258267"};
    private readonly string[] dark={"#D0D0D0","#89AAFF","#B7A0FF","#83D6BC"};
    private readonly Backend backend;
    private readonly string[] arguments;
    private Dictionary<string,object> cfg=new Dictionary<string,object>{{"scheme","mini_graphite_light"},{"ui_theme","system"},{"radius",10},{"fontsize",14},{"horizontal",false},{"custom_bg","#FFFFFF"},{"custom_fg","#1C2434"},{"custom_hl","#2563EB"}};
    private Grid root,frame,overlay,notice;
    private StackPanel list,section;
    private ScrollViewer scroll;
    private SettingsScrollSurface scrollSurface;
    private readonly GradientStop fadeSolid=new GradientStop(),fadeClear=new GradientStop {Offset=1};
    private Border fadeTop,fadeBottom;
    private TextBlock status,noticeLabel;
    private readonly ScaleTransform noticeScale=new ScaleTransform();
    private readonly DispatcherTimer noticeTimer=new DispatcherTimer {Interval=TimeSpan.FromSeconds(3.2)};
    private readonly DispatcherTimer settingsApplyTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(260)};
    private readonly DispatcherTimer previewUpdateTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(60)};
    private SettingsButton resetButton,versionNotesButton,updateButton,dictionaryProgressButton,checkUpdatesButton,systemButton,lightButton,darkButton;
    private Grid dictionaryUpdateAction;
    private readonly Dictionary<string,Ellipse> updateBadges=new Dictionary<string,Ellipse>();
    private UpdateFlags updateFlags=new UpdateFlags();
    private System.Windows.Threading.DispatcherTimer updatePoll;
    private CancellationTokenSource updateCancellation;
    private DictionaryUpdateJob dictionaryJob;
    private bool checkingUpdates;
    private Grid footerRegion;
    private readonly Dictionary<string,Border> navIconBoxes=new Dictionary<string,Border>();
    private readonly Dictionary<string,TextBlock> headings=new Dictionary<string,TextBlock>();
    private readonly TranslateTransform navPosition=new TranslateTransform();
    private Canvas navCanvas;
    private readonly Stopwatch scrollTime=new Stopwatch();
    private TimeSpan lastScrollFrame;
    private double scrollFrom,scrollTo;
    private bool locatingSection,scrolling;
    private FrameworkElement scrollFocus;
    private int navigationVersion;
    private bool rebuildingContent;
    private List<SettingsButton> modes=new List<SettingsButton>();
    private sealed class PaletteChoice {
      public SettingsButton Button;
      public Grid Check;
      public ScaleTransform Scale;
      public SolidColorBrush[] Segments;
    }
    private readonly List<PaletteChoice> paletteChoices=new List<PaletteChoice>();
    private Canvas preview;
    private string appDir="",programDir="",logDir="",backupDir="";
    private readonly List<SettingsButton> inputMethodChoices=new List<SettingsButton>();
    private readonly List<SettingsButton> shuangpinChoices=new List<SettingsButton>();
    private StackPanel shuangpinPanel;
    private readonly List<SettingsButton> fuzzyChoices=new List<SettingsButton>();
    private SettingsSwitch punctuationSwitch,correctionSwitch,learningSwitch,autonomousSwitch,cloudSwitch,emojiSwitch;
    private string page="appearance",rimeDir="",weaselDir="";
    private string statusText="正在读取设置…";
    private bool ready=false;
    private bool settingsApplyPending,settingsApplyRunning,previewDirty;
    private long settingsRevision;
    private bool systemDark=ReadSystemDark();
    public bool Busy=false;
    private TaskCompletionSource<bool> modalResult;
    private bool modalClosing;
    private IInputElement focusBeforeModal;
    private Border modalCard;
    private ScaleTransform modalScale;
    private BlurEffect blur=new BlurEffect {Radius=0};
    private string qaFolder;
    private readonly JavaScriptSerializer json=new JavaScriptSerializer();

    public SettingsWindow(string[] args) {
      arguments=args;
      string backendPath=IOPath.GetFullPath(IOPath.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","scripts","settings_backend.py"));
      for(int i=0;i<args.Length-1;i++){if(args[i]=="--backend")backendPath=args[i+1];if(args[i]=="--qa")qaFolder=args[i+1];}
      backend=new Backend(backendPath);
      Title="设置";Width=908;Height=740;MinWidth=760;MinHeight=600;WindowStartupLocation=WindowStartupLocation.CenterScreen;
      FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI");FontSize=14;UseLayoutRounding=true;
      TextOptions.SetTextRenderingMode(this,TextRenderingMode.Grayscale);
      TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
      settingsApplyTimer.Tick+=async delegate{settingsApplyTimer.Stop();await ApplyQueuedSettings();};
      previewUpdateTimer.Tick+=delegate{previewUpdateTimer.Stop();if(previewDirty){previewDirty=false;DrawPreview();}};
      InitBrushes();UpdateFadeColors(false);BuildShell();
      SystemEvents.UserPreferenceChanged+=SystemPreferenceChanged;
      SourceInitialized+=delegate{SetNativeTheme();};
      Closed+=delegate{SystemEvents.UserPreferenceChanged-=SystemPreferenceChanged;if(updatePoll!=null)updatePoll.Stop();noticeTimer.Stop();settingsApplyTimer.Stop();previewUpdateTimer.Stop();CancelScrollNavigation();};
      Loaded+=async delegate {await Initialize();};
      Closing+=delegate(object sender,CancelEventArgs e){
        if(!Busy && !settingsApplyPending && !settingsApplyRunning && voiceDownloadJob==null)return;
        e.Cancel=true;
        if(!settingsApplyPending && !settingsApplyRunning && dictionaryJob==null && !checkingUpdates)SetStatus("操作仍在进行，完成后可以关闭窗口。");
      };
      PreviewKeyDown+=async delegate(object sender,KeyEventArgs e){
        if(e.Key==Key.Escape && modalResult!=null){
          e.Handled=true;
          if(dictionaryJob!=null && dictionaryJob.Dialog==modalResult.Task)CancelDictionaryUpdate(dictionaryJob);
          else if(voiceDownloadJob!=null && voiceDownloadJob.Dialog==modalResult.Task)CancelVoiceDownload(voiceDownloadJob);
          else await Dismiss(false);
          return;
        }
        if(modalResult!=null)return;
      };
    }
    private string ThemeMode {get{return Convert.ToString(cfg["ui_theme"]);}}
    private bool IsDark {get{return ThemeMode=="system"?systemDark:ThemeMode=="dark";}}
    private static bool ReadSystemDark(){try{using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))return key!=null && Convert.ToInt32(key.GetValue("AppsUseLightTheme",1))==0;}catch{return false;}}
    private void SystemPreferenceChanged(object sender,UserPreferenceChangedEventArgs e){if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(delegate{bool value=ReadSystemDark();if(value==systemDark)return;systemDark=value;if(ThemeMode=="system")ApplyTheme(true);}));}
    public Color ColorOf(string key) {
      var values=IsDark?new Dictionary<string,string>{{"bg","#171717"},{"rail","#202020"},{"surface","#242424"},{"soft","#2D2D2D"},{"text","#EFEFEF"},{"muted","#BDBDBD"},{"line","#424242"},{"outline","#A8A8A8"},{"primary","#E6E6E6"},{"onPrimary","#171717"},{"selected","#454545"},{"track","#2D2D2D"},{"dialog","#303030"},{"scroll","#777777"},{"scrollHover","#A0A0A0"},{"navIcon","#999999"}}:
        new Dictionary<string,string>{{"bg","#F9F9F9"},{"rail","#EEEEEE"},{"surface","#F3F3F3"},{"soft","#EFEFEF"},{"text","#202020"},{"muted","#555555"},{"line","#E0E0E0"},{"outline","#5C5C5C"},{"primary","#202020"},{"onPrimary","#FFFFFF"},{"selected","#D5D5D5"},{"track","#F0F0F0"},{"dialog","#E8E8E8"},{"scroll","#B0B0B0"},{"scrollHover","#858585"},{"navIcon","#666666"}};
      values["switchTrack"]=IsDark?"#3A3A3A":"#E1E1E1";values["switchOutline"]=IsDark?"#A0A0A0":"#797979";
      values["correction"]=IsDark?"#F07E86":"#D94B54";
      values["sliderTrack"]=IsDark?"#202020":"#D6D6D6";
      values["voiceMic"]=IsDark?values["text"]:"#272636";values["voicePhone"]=IsDark?values["text"]:"#333333";
      return Parse(values[key]);
    }
    public static Color Parse(string color){return (Color)ColorConverter.ConvertFromString(color);}
    private void InitBrushes(){foreach(string key in new[]{"bg","rail","surface","soft","text","muted","line","outline","primary","onPrimary","selected","track","dialog","switchTrack","switchOutline","correction","sliderTrack","navIcon","voiceMic","voicePhone"})brushes[key]=new SolidColorBrush(ColorOf(key));}
    public SolidColorBrush BrushOf(string key){return brushes[key];}
    public TextBlock Text(string value,double size,string color) {return new TextBlock {Text=value,FontSize=size,Foreground=BrushOf(color),VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};}
    public TextBlock Glyph(string key,double size,Brush color,Thickness margin){return new TextBlock {Text=icons[key],FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=size,Foreground=color,Margin=margin,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};}
    private SettingsButton Btn(string text,Action action,double width,string kind,string icon,bool selected,double height){return new SettingsButton(this,text,action,width,kind,icon,selected,height);}
    private SettingsButton SectionAction(string caption,Action action){
      var button=Btn(caption,action,146,"secondary",null,false,44);
      button.HorizontalAlignment=HorizontalAlignment.Left;
      button.Margin=new Thickness(0,0,12,0);
      return button;
    }
    private Ellipse UpdateDot(string id){var dot=new Ellipse {Width=9,Height=9,Fill=new SolidColorBrush(Color.FromRgb(0xDD,0x78,0x82)),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false,Visibility=Visibility.Collapsed};AutomationProperties.SetName(dot,"有可用更新");updateBadges[id]=dot;return dot;}
    private Grid BadgeButton(SettingsButton button,string id){var grid=new Grid {Width=button.Width,Height=button.Height,HorizontalAlignment=button.HorizontalAlignment,Margin=button.Margin};button.Margin=new Thickness(0);grid.Children.Add(button);var dot=UpdateDot(id);dot.Margin=new Thickness(0,1,3,0);grid.Children.Add(dot);return grid;}
    private void RefreshUpdateIndicators(){
      updateFlags=UpdateIndicators.Load(rimeDir,Convert.ToString(ReadProjectInfo()["version"]));
      foreach(var item in updateBadges){
        bool available=item.Key=="nav-guide"?(updateFlags.Application || updateFlags.Dictionary):
          item.Key=="check-updates"?updateFlags.Application:updateFlags.Dictionary;
        item.Value.Visibility=available?Visibility.Visible:Visibility.Collapsed;
      }
    }
    private void LocateUpdateButton(bool dictionary){
      var action=dictionaryProgressButton.Visibility==Visibility.Visible?dictionaryProgressButton:updateButton;
      ScrollToSection("guide",dictionary?action:checkUpdatesButton);
    }

    private void BuildCaption() {
      WindowChrome.SetWindowChrome(this,new WindowChrome {
        CaptionHeight=CaptionHeight-ResizeEdge,ResizeBorderThickness=new Thickness(ResizeEdge),
        GlassFrameThickness=new Thickness(0),CornerRadius=new CornerRadius(0)
      });
      var caption=new Grid {Background=BrushOf("rail")};
      var label=Text(Title,12,"text");
      label.Margin=new Thickness(16,0,0,0);
      label.HorizontalAlignment=HorizontalAlignment.Left;
      caption.Children.Add(label);
      var actions=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
      caption.Children.Add(actions);
      var template=(ControlTemplate)XamlReader.Parse(@"
        <ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                         xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>
          <Grid Background='Transparent'>
            <Border x:Name='Hover' Background='{TemplateBinding Foreground}' Opacity='0'/>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Hover' Property='Opacity' Value='.09'/></Trigger>
            <Trigger Property='IsPressed' Value='True'><Setter TargetName='Hover' Property='Opacity' Value='.15'/></Trigger>
            <MultiTrigger><MultiTrigger.Conditions><Condition Property='IsMouseOver' Value='True'/><Condition Property='Tag' Value='Close'/></MultiTrigger.Conditions>
              <Setter TargetName='Hover' Property='Background' Value='#C42B1C'/>
              <Setter TargetName='Hover' Property='Opacity' Value='1'/>
              <Setter Property='Foreground' Value='White'/>
            </MultiTrigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>");
      var minimize=CaptionButton(template,"\ue921","最小化",delegate{SystemCommands.MinimizeWindow(this);});
      var maximize=CaptionButton(template,"\ue922","最大化",delegate{
        if(WindowState==WindowState.Maximized)SystemCommands.RestoreWindow(this);else SystemCommands.MaximizeWindow(this);
      });
      StateChanged+=delegate {
        bool maximized=WindowState==WindowState.Maximized;
        maximize.Content=maximized?"\ue923":"\ue922";
        maximize.ToolTip=maximized?"还原":"最大化";
        AutomationProperties.SetName(maximize,(string)maximize.ToolTip);
      };
      var close=CaptionButton(template,"\ue8bb","关闭",delegate{SystemCommands.CloseWindow(this);});
      close.Tag="Close";
      actions.Children.Add(minimize);actions.Children.Add(maximize);actions.Children.Add(close);
      caption.Children.Add(new Border {Height=1,Background=BrushOf("line"),Opacity=.5,VerticalAlignment=VerticalAlignment.Bottom,IsHitTestVisible=false});
      root.Children.Add(caption);
    }

    private Button CaptionButton(ControlTemplate template,string glyph,string label,Action action) {
      var button=new Button {
        Width=CaptionButtonWidth,Height=CaptionHeight,Content=glyph,Template=template,
        Foreground=BrushOf("text"),FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=10,
        Focusable=false,ToolTip=label
      };
      AutomationProperties.SetName(button,label);
      WindowChrome.SetIsHitTestVisibleInChrome(button,true);
      button.Click+=delegate{action();};
      return button;
    }

    private void BuildShell() {
      root=new Grid {Background=BrushOf("bg")};Content=root;
      root.RowDefinitions.Add(new RowDefinition {Height=new GridLength(CaptionHeight)});
      root.RowDefinitions.Add(new RowDefinition());
      BuildCaption();
      frame=new Grid();Grid.SetRow(frame,1);root.Children.Add(frame);frame.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(80)});frame.ColumnDefinitions.Add(new ColumnDefinition());
      var rail=new Grid {Background=BrushOf("rail")};frame.Children.Add(rail);
      navCanvas=new Canvas {IsHitTestVisible=false};
      var navPill=new Border {Width=56,Height=32,CornerRadius=new CornerRadius(16),Background=BrushOf("selected"),RenderTransform=navPosition};
      Canvas.SetLeft(navPill,12);navCanvas.Children.Add(navPill);rail.Children.Add(navCanvas);
      var navigation=new StackPanel {Margin=new Thickness(0,6,0,0)};rail.Children.Add(navigation);
      for(int i=0;i<SectionIds.Length;i++){
        string id=SectionIds[i],label=SectionNames[i];var container=new StackPanel {Margin=new Thickness(4,2,4,2)};
        var button=Btn(null,delegate{Navigate(id);},72,"nav",null,false,66);button.Padding=new Thickness(0);
        AutomationProperties.SetName(button,label);
        var contents=new StackPanel();var iconBox=new Border {Width=56,Height=32,Margin=new Thickness(0,3,0,4)};
        var iconGrid=new Grid();iconGrid.Children.Add(new NavigationIcon(id,BrushOf("navIcon")));if(id=="guide"){var dot=UpdateDot("nav-guide");dot.Margin=new Thickness(0,0,3,0);iconGrid.Children.Add(dot);}iconBox.Child=iconGrid;contents.Children.Add(iconBox);contents.Children.Add(Text(label,12,"text"));
        ((TextBlock)contents.Children[1]).TextAlignment=TextAlignment.Center;
        button.Content=contents;container.Children.Add(button);navigation.Children.Add(container);navIconBoxes[id]=iconBox;
      }
      navigation.Loaded+=delegate{MoveNavPill(false);};
      var mark=Text("Mason",10,"muted");mark.HorizontalAlignment=HorizontalAlignment.Center;mark.VerticalAlignment=VerticalAlignment.Bottom;mark.Margin=new Thickness(0,0,0,20);rail.Children.Add(mark);
      var main=new Grid();Grid.SetColumn(main,1);frame.Children.Add(main);
      scroll=new ScrollViewer {VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Padding=new Thickness(16,0,16,0),PanningMode=PanningMode.VerticalOnly,CanContentScroll=true};
      InstallScrollStyle();
      scroll.ScrollChanged+=delegate(object sender,ScrollChangedEventArgs e){
        if(e.OriginalSource!=scroll)return;
        UpdateScrollFades();
        if(!locatingSection && !rebuildingContent)SyncSection();
      };
      scroll.PreviewMouseWheel+=ScrollWheel;
      scroll.PreviewMouseLeftButtonDown+=delegate{InterruptScrollNavigation();};
      scroll.PreviewTouchDown+=delegate{InterruptScrollNavigation();};
      scroll.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
        if(e.Key==Key.Up || e.Key==Key.Down || e.Key==Key.PageUp || e.Key==Key.PageDown || e.Key==Key.Home || e.Key==Key.End)InterruptScrollNavigation();
      };
      var scrollingArea=new Grid {ClipToBounds=true};main.Children.Add(scrollingArea);scrollingArea.Children.Add(scroll);
      fadeTop=new Border {Height=TopFadeExtent,Background=FadeBrush(true),HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0),IsHitTestVisible=false,Opacity=0};
      fadeBottom=new Border {Height=ListFadeExtent,Background=FadeBrush(false),HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(0),IsHitTestVisible=false,Opacity=0};
      scrollingArea.Children.Add(fadeTop);scrollingArea.Children.Add(fadeBottom);
      Panel.SetZIndex(fadeTop,1);Panel.SetZIndex(fadeBottom,1);
      list=new StackPanel {Margin=new Thickness(0,HeadingInset,0,CaptionHeight+HeadingInset)};
      scrollSurface=new SettingsScrollSurface(list);
      scroll.Content=scrollSurface;
      footerRegion=new Grid {Height=ActionAreaHeight,VerticalAlignment=VerticalAlignment.Bottom};main.Children.Add(footerRegion);
      var foot=new Grid {Margin=new Thickness(16,0,16,0),Background=Brushes.Transparent};footerRegion.Children.Add(foot);
      status=Text(statusText,12,"muted");status.HorizontalAlignment=HorizontalAlignment.Left;foot.Children.Add(status);
      overlay=new Grid {Visibility=Visibility.Collapsed};Grid.SetRow(overlay,1);root.Children.Add(overlay);
      KeyboardNavigation.SetTabNavigation(overlay,KeyboardNavigationMode.Cycle);
      KeyboardNavigation.SetControlTabNavigation(overlay,KeyboardNavigationMode.Cycle);
      FocusManager.SetIsFocusScope(overlay,true);
      BuildNotice();
      BuildContent();
    }
    private void BuildNotice(){
      notice=new Grid {
        HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top,
        Margin=new Thickness(16,10,16,0),MinWidth=192,MaxWidth=520,MinHeight=38,
        RenderTransform=noticeScale,RenderTransformOrigin=new Point(.5,0),
        IsHitTestVisible=false,Visibility=Visibility.Collapsed
      };
      notice.Children.Add(new SmoothSurface {
        Fill=Brushes.White,Stroke=new SolidColorBrush(Parse("#E0E0E0")),
        StrokeWidth=new Thickness(1),Radius=new CornerRadius(19)
      });
      noticeLabel=new TextBlock {
        FontSize=14,Foreground=new SolidColorBrush(Parse("#202020")),Margin=new Thickness(18,8,18,8),
        TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center
      };
      AutomationProperties.SetLiveSetting(noticeLabel,AutomationLiveSetting.Polite);
      notice.Children.Add(noticeLabel);
      Grid.SetRow(notice,1);
      root.Children.Add(notice);
      noticeTimer.Tick+=delegate{HideNotice();};
    }
    private void HideNotice(){
      noticeTimer.Stop();
      notice.Visibility=Visibility.Collapsed;
    }
    private void ShowNotice(string message,bool autoDismiss=true){
      noticeTimer.Stop();
      noticeLabel.Text=message;
      NoticeMotion.Reset(notice,noticeScale);
      notice.Visibility=Visibility.Visible;
      if(Motion.Enabled)NoticeMotion.Enter(notice,noticeScale);
      var peer=UIElementAutomationPeer.CreatePeerForElement(noticeLabel);
      if(peer!=null)peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
      if(autoDismiss)noticeTimer.Start();
    }
    private LinearGradientBrush FadeBrush(bool top) {
      return new LinearGradientBrush {
        StartPoint=new Point(0,top?0:1),EndPoint=new Point(0,top?1:0),
        GradientStops=new GradientStopCollection {fadeSolid,fadeClear}
      };
    }
    private void UpdateScrollFades() {
      double offset=scrollSurface.VerticalOffset;
      fadeTop.Opacity=Math.Min(1,offset/12);
      fadeBottom.Opacity=Math.Max(0,Math.Min(1,(scrollSurface.ScrollableHeight-offset)/12));
    }
    private void UpdateFadeColors(bool animate) {
      Color color=ColorOf("rail");
      SetFadeColor(fadeSolid,color,animate);
      color.A=0;
      SetFadeColor(fadeClear,color,animate);
    }
    private static void SetFadeColor(GradientStop stop,Color target,bool animate) {
      Color previous=stop.Color;
      stop.BeginAnimation(GradientStop.ColorProperty,null);
      stop.Color=target;
      if(animate && Motion.Enabled && previous!=target)stop.BeginAnimation(GradientStop.ColorProperty,
        new ColorAnimation(previous,target,TimeSpan.FromMilliseconds(Motion.ThemeMs)) {
          EasingFunction=Motion.FastOutSlowIn,FillBehavior=FillBehavior.Stop
        });
    }
    private void InstallScrollStyle(){
      UpdateScrollColors();
      scroll.Resources["RimeScrollTrackMargin"]=new Thickness(0,4,0,ActionAreaHeight+4);
      scroll.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)]=(Style)XamlReader.Parse(@"
        <Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' xmlns:local='clr-namespace:Mason;assembly=Mason.Settings' xmlns:sys='clr-namespace:System;assembly=mscorlib' TargetType='{x:Type ScrollBar}'>
          <Setter Property='Width' Value='10'/><Setter Property='Background' Value='Transparent'/><Setter Property='Focusable' Value='False'/>
          <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='{x:Type ScrollBar}'>
            <Grid Width='10' Margin='{DynamicResource RimeScrollTrackMargin}'>
              <Track x:Name='PART_Track' Orientation='Vertical' IsDirectionReversed='True' Minimum='{TemplateBinding Minimum}' Maximum='{TemplateBinding Maximum}' Value='{TemplateBinding Value}' ViewportSize='{TemplateBinding ViewportSize}'>
                <!-- Track uses half this resource as its minimum thumb length. -->
                <Track.Resources><sys:Double x:Key='{x:Static SystemParameters.VerticalScrollBarButtonHeightKey}'>80</sys:Double></Track.Resources>
                <Track.DecreaseRepeatButton><RepeatButton Command='{x:Static ScrollBar.PageUpCommand}' Focusable='False'><RepeatButton.Template><ControlTemplate><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.DecreaseRepeatButton>
                <Track.Thumb><Thumb Cursor='Arrow'><Thumb.Template><ControlTemplate TargetType='{x:Type Thumb}'>
                  <local:SmoothSurface x:Name='Shape' Fill='{DynamicResource RimeScrollThumb}' Radius='3' Margin='2,1'/>
                  <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Shape' Property='Fill' Value='{DynamicResource RimeScrollHover}'/></Trigger></ControlTemplate.Triggers>
                </ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
                <Track.IncreaseRepeatButton><RepeatButton Command='{x:Static ScrollBar.PageDownCommand}' Focusable='False'><RepeatButton.Template><ControlTemplate><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.IncreaseRepeatButton>
              </Track>
            </Grid>
          </ControlTemplate></Setter.Value></Setter>
        </Style>");
    }
    private void UpdateScrollColors(){scroll.Resources["RimeScrollThumb"]=new SolidColorBrush(ColorOf("scroll"));scroll.Resources["RimeScrollHover"]=new SolidColorBrush(ColorOf("scrollHover"));}
    private void BuildContent() {
      double offset=scrollSurface.VerticalOffset;
      bool keepSection=list.IsArrangeValid && headings.ContainsKey(page);
      if(keepSection)offset-=SectionOffset(headings[page]);
      CancelScrollNavigation();
      rebuildingContent=true;
      try {
        list.Children.Clear();PruneButtons();headings.Clear();modes.Clear();inputMethodChoices.Clear();shuangpinChoices.Clear();fuzzyChoices.Clear();paletteChoices.Clear();
        StartSection(0);BuildAppearance();
        StartSection(1);BuildMaintenance();
        StartSection(2);BuildAbout();
        if(checkingUpdates || dictionaryJob!=null)EnableDictionaryControls(false);
        RefreshUpdateIndicators();
        if(scroll.IsLoaded){
          scroll.UpdateLayout();
          scrollSurface.SetVerticalOffset(keepSection?SectionOffset(headings[page])+offset:offset);
        }
      } finally {rebuildingContent=false;}
      if(scroll.IsLoaded)SyncSection();
    }
    private void StartSection(int index) {
      section=new StackPanel {Margin=new Thickness(0,index==0?0:SectionGap,0,0)};
      list.Children.Add(section);
      var heading=Text(SectionNames[index],24,"text");
      heading.FontWeight=FontWeights.Bold;
      heading.Margin=new Thickness(SectionPadding,0,0,14);
      headings.Add(SectionIds[index],heading);
      section.Children.Add(heading);
    }
    private double SectionOffset(FrameworkElement element) {
      return element.TranslatePoint(new Point(),list).Y;
    }
    private void MoveNavPill(bool animate) {
      var icon=navIconBoxes[page];
      if(!icon.IsArrangeValid)return;
      double destination=icon.TranslatePoint(new Point(),navCanvas).Y;
      double start=navPosition.Y;
      navPosition.BeginAnimation(TranslateTransform.YProperty,null);
      navPosition.Y=destination;
      if(animate && Motion.Enabled && Math.Abs(start-destination)>.5){
        var move=Motion.Number(start,destination,NavMs,Motion.FastOutSlowIn);
        move.FillBehavior=FillBehavior.Stop;
        navPosition.BeginAnimation(TranslateTransform.YProperty,move);
      }
    }
    private void SelectSection(string target) {
      if(page==target)return;
      page=target;
      MoveNavPill(true);
    }
    private void SyncSection() {
      if(headings.Count!=SectionIds.Length || !list.IsArrangeValid)return;
      string target=SectionIds[0];
      for(int i=1;i<SectionIds.Length;i++){
        string id=SectionIds[i];
        if(SectionOffset(headings[id])>scrollSurface.VerticalOffset+1)break;
        target=id;
      }
      SelectSection(target);
    }
    private void CancelScrollNavigation() {
      navigationVersion++;
      StopScrollClock();
      scrollFocus=null;
      locatingSection=false;
    }
    private void InterruptScrollNavigation() {
      bool moving=scrolling;
      CancelScrollNavigation();
      if(moving)SyncSection();
    }
    private void ScrollToSection(string target,FrameworkElement focus=null) {
      CancelScrollNavigation();
      scroll.UpdateLayout();
      SelectSection(target);
      locatingSection=true;
      scrollFocus=focus;
      double offset=SectionOffset(focus??headings[target]);
      BeginScroll(focus==null?offset:offset+HeadingInset-FocusInset);
    }
    private void ScrollWheel(object sender,MouseWheelEventArgs e) {
      if(!Motion.Enabled){InterruptScrollNavigation();return;}
      int lines=SystemParameters.WheelScrollLines;
      double step=lines<0?scrollSurface.ViewportHeight:SettingsScrollSurface.LineHeight*lines;
      double delta=-e.Delta*step/120;
      if(delta==0)return;
      double from=scrollSurface.VerticalOffset;
      double target=scrolling && !locatingSection && (scrollTo-from)*delta>0?scrollTo:from;
      InterruptScrollNavigation();
      e.Handled=true;
      BeginScroll(target+delta);
    }
    private void BeginScroll(double destination) {
      scrollFrom=scrollSurface.VerticalOffset;
      scrollTo=Math.Max(0,Math.Min(scrollSurface.ScrollableHeight,destination));
      if(Motion.Enabled && Math.Abs(scrollTo-scrollFrom)>.1){
        lastScrollFrame=TimeSpan.MinValue;
        scrollTime.Restart();
        scrolling=true;
        CompositionTarget.Rendering+=AdvanceScroll;
      } else FinishScroll();
    }
    private void AdvanceScroll(object sender,EventArgs e) {
      var frame=(RenderingEventArgs)e;
      if(frame.RenderingTime==lastScrollFrame)return;
      lastScrollFrame=frame.RenderingTime;
      double progress=scrollTime.Elapsed.TotalMilliseconds/(locatingSection?ScrollMs:WheelMs);
      if(progress>=1 || !Motion.Enabled){FinishScroll();return;}
      var ease=locatingSection?ScrollEase:Motion.OutCubic;
      scrollSurface.SetVerticalOffset(scrollFrom+(scrollTo-scrollFrom)*ease.Ease(progress));
    }
    private void StopScrollClock() {
      if(!scrolling)return;
      CompositionTarget.Rendering-=AdvanceScroll;
      scrolling=false;
    }
    private void FinishScroll() {
      StopScrollClock();
      locatingSection=false;
      scrollSurface.SetVerticalOffset(scrollTo);
      var focus=scrollFocus;
      scrollFocus=null;
      if(focus==null)return;
      int version=navigationVersion;
      Dispatcher.BeginInvoke(new Action(delegate{
        if(version==navigationVersion && modalResult==null && focus.IsVisible)focus.Focus();
      }),DispatcherPriority.Loaded);
    }
    private void PruneButtons(){Buttons.RemoveAll(button=>!button.IsDescendantOf(root));}
    private void CardHeading(StackPanel content,string caption,double top=0) {
      var label=Text(caption,16,"text");
      label.FontWeight=FontWeights.SemiBold;
      label.Margin=new Thickness(0,top,0,10);
      content.Children.Add(label);
    }
    private StackPanel SectionCard(double top=0) {
      var content=new StackPanel();
      section.Children.Add(new Border {
        CornerRadius=new CornerRadius(16),Background=BrushOf("soft"),
        Padding=new Thickness(SectionPadding,12,SectionPadding,12),Margin=new Thickness(0,top,0,0),Child=content
      });
      return content;
    }
    private string EffectiveScheme(){string scheme=Convert.ToString(cfg["scheme"]);if(ThemeMode=="system")foreach(string name in palettes)if(scheme.StartsWith("mini_"+name+"_"))return "mini_"+name+"_"+(IsDark?"dark":"light");return scheme;}
    private string[] CandidateColors(string scheme) {
      if(scheme=="__custom__"){string hl=Convert.ToString(cfg["custom_hl"]);return new[]{Convert.ToString(cfg["custom_bg"]),Convert.ToString(cfg["custom_fg"]),hl,Luminance(hl)>.179?"#111827":"#FFFFFF"};}
      for(int i=0;i<palettes.Length;i++){if(scheme=="mini_"+palettes[i]+"_light")return new[]{"#FFFFFF","#243047",light[i],"#FFFFFF"};if(scheme=="mini_"+palettes[i]+"_dark")return new[]{"#333333","#EDF1FA",dark[i],"#111827"};}
      switch(scheme){
        case "aqua":return new[]{"#EEEEEC","#000000","#0A3AFA","#FFFFFF"};
        case "luna":case "ink":return new[]{"#FFFFFF","#000000","#000000","#FFFFFF"};
        case "google":return new[]{"#FFFFFF","#000000","#3975CE","#FFFFFF"};
        case "azure":return new[]{"#014E8B","#EEF8FF","#015EA9","#FFFF7F"};
        case "dark_temple":return new[]{"#222222","#E6E3D8","#333333","#DAF692"};
      }
      return new[]{"#FFFFFF","#243047","#252525","#FFFFFF"};
    }
    private static double Luminance(string hex){Color c=Parse(hex);Func<byte,double> f=delegate(byte n){double v=n/255.0;return v<=.04045?v/12.92:Math.Pow((v+.055)/1.055,2.4);};return .2126*f(c.R)+.7152*f(c.G)+.0722*f(c.B);}
    private string PaletteScheme(int index){return "mini_"+palettes[index]+"_"+(IsDark?"dark":"light");}
    private Color[] PaletteSegments(int index) {
      string[] colors=CandidateColors(PaletteScheme(index));
      bool graphite=palettes[index]=="graphite";
      return new[]{Parse(colors[2]),Parse(graphite?"#606060":colors[1]),Parse(graphite?"#999999":colors[0])};
    }
    private SettingsButton SegmentButton(string label,Action selected,bool active){
      var button=Btn(label,selected,120,"secondary",null,active,44);
      button.Margin=new Thickness(0,0,12,0);return button;
    }
    private void BuildAppearance() {
      var content=SectionCard();
      CardHeading(content,"预览");
      var themes=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,0,0,10)};content.Children.Add(themes);
      systemButton=Btn("跟随系统",delegate{Theme("system");},114,"secondary","refresh",ThemeMode=="system",40);themes.Children.Add(systemButton);
      lightButton=Btn("浅色",delegate{Theme("light");},88,"secondary","sun",ThemeMode=="light",40);lightButton.Margin=new Thickness(8,0,0,0);themes.Children.Add(lightButton);
      darkButton=Btn("深色",delegate{Theme("dark");},88,"secondary","moon",ThemeMode=="dark",40);darkButton.Margin=new Thickness(8,0,0,0);themes.Children.Add(darkButton);
      preview=new Canvas {Height=136,Background=Brushes.Transparent};
      preview.SizeChanged+=delegate(object sender,SizeChangedEventArgs e){if(e.WidthChanged)DrawPreview();};
      content.Children.Add(preview);DrawPreview();
      CardHeading(content,"排列",18);
      var modeRow=new StackPanel {Orientation=Orientation.Horizontal};content.Children.Add(modeRow);
      for(int i=0;i<2;i++){bool horizontal=i==1;var mode=SegmentButton(horizontal?"横排":"竖排",delegate{SetOrientation(horizontal);},Convert.ToBoolean(cfg["horizontal"])==horizontal);modes.Add(mode);modeRow.Children.Add(mode);}
      CardHeading(content,"配色",18);
      var colorsRow=new WrapPanel {Orientation=Orientation.Horizontal};content.Children.Add(colorsRow);
      for(int index=0;index<palettes.Length;index++) {
        int i=index;bool chosen=EffectiveScheme()==PaletteScheme(i);
        var column=new StackPanel {Margin=new Thickness(0,0,14,0)};
        var button=Btn(null,delegate{SelectPalette(i);},72,"palette",null,chosen,72);button.Padding=new Thickness(0);AutomationProperties.SetName(button,names[i]);
        var segments=PaletteSegments(i).Select(color=>new SolidColorBrush(color)).ToArray();
        var canvas=new Canvas {Width=58,Height=58};
        // Draw curved sectors directly. Geometry clipping itself can leave a jagged edge in WPF.
        canvas.Children.Add(new System.Windows.Shapes.Path {Data=Geometry.Parse("M29,0 A29,29 0 0 0 29,58 L29,0 Z"),Fill=segments[0]});
        canvas.Children.Add(new System.Windows.Shapes.Path {Data=Geometry.Parse("M29,0 A29,29 0 0 1 58,29 L29,29 Z"),Fill=segments[1]});
        canvas.Children.Add(new System.Windows.Shapes.Path {Data=Geometry.Parse("M58,29 A29,29 0 0 1 29,58 L29,29 Z"),Fill=segments[2]});
        double startScale=chosen?1:.88;
        var scale=new ScaleTransform(startScale,startScale);
        var badge=new Grid {Width=24,Height=24,Opacity=chosen?1:0,IsHitTestVisible=false,RenderTransformOrigin=new Point(.5,.5),RenderTransform=scale};
        badge.Children.Add(new Ellipse {Fill=new SolidColorBrush(Parse("#D0D0D0"))});
        badge.Children.Add(Glyph("check",14,new SolidColorBrush(Parse("#222222")),new Thickness()));
        Canvas.SetLeft(badge,17);Canvas.SetTop(badge,17);canvas.Children.Add(badge);
        paletteChoices.Add(new PaletteChoice {Button=button,Check=badge,Scale=scale,Segments=segments});
        button.Content=canvas;column.Children.Add(button);var label=Text(names[i],12,"muted");label.HorizontalAlignment=HorizontalAlignment.Center;label.Margin=new Thickness(0,7,0,0);column.Children.Add(label);colorsRow.Children.Add(column);
      }
      var customColumn=new StackPanel();var custom=Btn(null,async delegate{await CustomColors();},64,"text",null,false,72);custom.Padding=new Thickness(0);
      var plus=new Grid {Width=64,Height=64};plus.Children.Add(new Ellipse {Fill=BrushOf("selected")});plus.Children.Add(Glyph("add",26,BrushOf("text"),new Thickness()));custom.Content=plus;AutomationProperties.SetName(custom,"自定义配色");customColumn.Children.Add(custom);
      var customLabel=Text("自定义",12,"muted");customLabel.Margin=new Thickness(0,7,0,0);customLabel.HorizontalAlignment=HorizontalAlignment.Center;customColumn.Children.Add(customLabel);colorsRow.Children.Add(customColumn);
      AddSlider(content,"圆角","radius",0,20,"px",18);
      AddSlider(content,"字号","fontsize",11,24,"pt",14);
    }
    private void RefreshPaletteSelection() {
      string selected=EffectiveScheme();
      for(int i=0;i<paletteChoices.Count;i++){
        var choice=paletteChoices[i];
        bool chosen=PaletteScheme(i)==selected;
        if(choice.Button.Selected==chosen)continue;
        choice.Button.SetSelected(chosen);
        double from=choice.Check.Opacity,to=chosen?1:0;
        choice.Check.BeginAnimation(OpacityProperty,null);
        choice.Check.Opacity=to;
        if(Motion.Enabled && from!=to){
          var fade=Motion.Number(from,to,Motion.CheckMs,Motion.FastOutSlowIn);
          fade.FillBehavior=FillBehavior.Stop;
          choice.Check.BeginAnimation(OpacityProperty,fade);
        }
        Motion.Scale(choice.Scale,chosen?1:.88,Motion.CheckMs);
      }
    }
    private void AddSlider(StackPanel content,string name,string key,int low,int high,string unit,double top){
      CardHeading(content,name,top);
      var controls=new Grid();controls.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(1,GridUnitType.Star)});controls.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(1,GridUnitType.Star)});
      var slider=new SettingsSlider(this,low,high,Convert.ToDouble(cfg[key]),name);controls.Children.Add(slider);
      var value=Text(Convert.ToString(cfg[key])+" "+unit,14,"text");value.Margin=new Thickness(16,0,0,0);value.HorizontalAlignment=HorizontalAlignment.Left;Grid.SetColumn(value,1);controls.Children.Add(value);content.Children.Add(controls);
      slider.ValueChanged+=delegate{if(Busy)return;cfg[key]=(int)Math.Round(slider.Value);value.Text=Convert.ToString(cfg[key])+" "+unit;QueuePreviewUpdate();QueueSettingsApply(360);};
    }
    private void DrawPreview(bool animate=false){
      if(preview==null)return;preview.Children.Clear();double width=Math.Max(300,preview.ActualWidth);
      string[] colors=CandidateColors(EffectiveScheme());double fs=Convert.ToDouble(cfg["fontsize"])*4/3,corner=Convert.ToDouble(cfg["radius"]);
      string muted=Luminance(colors[0])<.3?"#A3B0C5":"#66758C",line=Luminance(colors[0])<.3?"#555555":"#DFE5EF";
      var popup=new Border {CornerRadius=new CornerRadius(corner),Background=new SolidColorBrush(Parse(colors[0])),BorderBrush=new SolidColorBrush(Parse(line)),BorderThickness=new Thickness(1),Padding=new Thickness(6,8,6,8),Effect=new DropShadowEffect {BlurRadius=5,ShadowDepth=2,Opacity=.1,Color=Colors.Black}};
      var stack=new StackPanel();popup.Child=stack;
      var pre=new TextBlock {Text="ni hao",FontFamily=new FontFamily("Microsoft YaHei UI"),FontSize=Math.Max(10,Convert.ToDouble(cfg["fontsize"])-2)*4/3,Foreground=new SolidColorBrush(Parse(muted)),Margin=new Thickness(6,0,6,8)};stack.Children.Add(pre);
      var candidates=new StackPanel {Orientation=Convert.ToBoolean(cfg["horizontal"])?Orientation.Horizontal:Orientation.Vertical};stack.Children.Add(candidates);
      string[] words={"你好","您好","你好呀"};double boxWidth=Math.Ceiling(Measure(words[2],fs)+Measure("3",Math.Max(10,Convert.ToDouble(cfg["fontsize"])-3)*4/3)+16);
      for(int i=0;i<words.Length;i++){
        var row=new StackPanel {Orientation=Orientation.Horizontal};
        row.Children.Add(new TextBlock {Text=(i+1).ToString(),FontSize=Math.Max(10,Convert.ToDouble(cfg["fontsize"])-3)*4/3,Foreground=new SolidColorBrush(Parse(i==0?colors[3]:muted)),Margin=new Thickness(0,0,2,0),VerticalAlignment=VerticalAlignment.Center});
        row.Children.Add(new TextBlock {Text=words[i],FontSize=fs,FontFamily=new FontFamily("Microsoft YaHei UI"),Foreground=new SolidColorBrush(Parse(i==0?colors[3]:colors[1]))});
        var selection=new Border {CornerRadius=new CornerRadius(Math.Max(0,corner-3)),Padding=new Thickness(6,4,8,4),Margin=new Thickness(0,0,0,3),Background=i==0?new SolidColorBrush(Parse(colors[2])):Brushes.Transparent,Child=row};
        if(!Convert.ToBoolean(cfg["horizontal"]))selection.MinWidth=boxWidth;
        else selection.Margin=new Thickness(0,0,6,0);
        candidates.Children.Add(selection);
      }
      Canvas.SetLeft(popup,0);Canvas.SetTop(popup,0);preview.Children.Add(popup);
      popup.Measure(new Size(width,Double.PositiveInfinity));preview.Height=Math.Max(78,popup.DesiredSize.Height+4);
      if(animate && Motion.Enabled){
        var fade=Motion.Number(.82,1,160,Motion.OutCubic);
        fade.FillBehavior=FillBehavior.Stop;
        popup.BeginAnimation(OpacityProperty,fade);
        var scale=new ScaleTransform(.985,.985);
        popup.RenderTransform=scale;
        Motion.Scale(scale,1,160);
      }
    }
    private double Measure(string text,double size){return new FormattedText(text,CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,new Typeface("Microsoft YaHei UI"),size,Brushes.Black,VisualTreeHelper.GetDpi(this).PixelsPerDip).WidthIncludingTrailingWhitespace;}
    private static readonly string[][] FuzzyOptions={
      new[]{"nl","n ↔ l"},new[]{"lr","l ↔ r"},new[]{"fh","f ↔ h"},new[]{"gk","g ↔ k"},
      new[]{"z_zh","z ↔ zh"},new[]{"c_ch","c ↔ ch"},new[]{"s_sh","s ↔ sh"},
      new[]{"an_ang","an ↔ ang"},new[]{"en_eng","en ↔ eng"},new[]{"in_ing","in ↔ ing"},
      new[]{"ian_iang","ian ↔ iang"},new[]{"uan_uang","uan ↔ uang"}
    };
    private bool Fuzzy(string key){object value;return cfg.TryGetValue(key,out value) && value is bool && (bool)value;}
    private static readonly string[][] ShuangpinOptions={
      new[]{"natural","自然码"},new[]{"flypy","小鹤双拼"},new[]{"mspy","微软双拼"},
      new[]{"abc","智能 ABC"},new[]{"pyjj","拼音加加"},new[]{"st","四通双拼"}
    };
    private string ShuangpinScheme {get{object value;return cfg.TryGetValue("shuangpin_scheme",out value)?Convert.ToString(value):"natural";}}
    private void BuildInputMethod(){
      var content=SectionCard();
      CardHeading(content,"输入方式");
      var row=new StackPanel {Orientation=Orientation.Horizontal};content.Children.Add(row);
      for(int index=0;index<2;index++){
        bool shuangpin=index==1;
        var button=SegmentButton(shuangpin?"双拼":"全拼",delegate{SetInputMethod(shuangpin);},Fuzzy("shuangpin_enabled")==shuangpin);
        inputMethodChoices.Add(button);row.Children.Add(button);
      }
      shuangpinPanel=new StackPanel {Visibility=Fuzzy("shuangpin_enabled")?Visibility.Visible:Visibility.Collapsed};
      content.Children.Add(shuangpinPanel);CardHeading(shuangpinPanel,"双拼方案",16);
      var schemes=new WrapPanel();shuangpinPanel.Children.Add(schemes);
      foreach(var option in ShuangpinOptions){
        string scheme=option[0];
        var choice=SegmentButton(option[1],delegate{
          if(Busy || ShuangpinScheme==scheme)return;
          cfg["shuangpin_scheme"]=scheme;
          for(int i=0;i<ShuangpinOptions.Length;i++)shuangpinChoices[i].SetSelected(ShuangpinOptions[i][0]==scheme,Motion.SegmentMs,Motion.OutCubic);
          QueueSettingsApply();
        },ShuangpinScheme==scheme);
        choice.Width=112;choice.Margin=new Thickness(0,0,8,8);shuangpinChoices.Add(choice);schemes.Children.Add(choice);
      }
    }
    private void SetInputMethod(bool shuangpin){
      if(Busy || Fuzzy("shuangpin_enabled")==shuangpin)return;
      cfg["shuangpin_enabled"]=shuangpin;
      for(int i=0;i<inputMethodChoices.Count;i++)inputMethodChoices[i].SetSelected(shuangpin==(i==1),Motion.SegmentMs,Motion.OutCubic);
      shuangpinPanel.Visibility=shuangpin?Visibility.Visible:Visibility.Collapsed;
      QueueSettingsApply();
    }
    private void BuildFuzzy(){
      var content=SectionCard(10);
      CardHeading(content,"模糊音");
      var choices=new WrapPanel();content.Children.Add(choices);
      foreach(var option in FuzzyOptions){
        string key="fuzzy_"+option[0];SettingsButton choice=null;
        choice=Btn(option[1],delegate {
          if(Busy)return;
          // Old installations could keep checked pairs under a disabled master switch.
          if(!Fuzzy("fuzzy_enabled"))foreach(var pair in FuzzyOptions)cfg["fuzzy_"+pair[0]]=false;
          cfg[key]=!choice.Selected;
          choice.SetSelected(Fuzzy(key));
          cfg["fuzzy_enabled"]=fuzzyChoices.Any(pair=>pair.Selected);
          QueueSettingsApply();
        },112,"secondary",null,Fuzzy("fuzzy_enabled") && Fuzzy(key),40);
        choice.Margin=new Thickness(0,0,8,8);
        choice.IsEnabled=!Busy;
        fuzzyChoices.Add(choice);
        AutomationProperties.SetName(choice,"模糊音 "+option[1]);choices.Children.Add(choice);
      }
    }
    private void BuildPunctuationAdaptive(){
      var content=SectionCard(10);
      var row=new DockPanel {Margin=new Thickness(0,0,0,4)};
      punctuationSwitch=new SettingsSwitch(this,Fuzzy("punctuation_adaptive"),"中英标点自适应");
      DockPanel.SetDock(punctuationSwitch,Dock.Right);row.Children.Add(punctuationSwitch);
      var title=Text("中英标点自适应",16,"text");title.FontWeight=FontWeights.SemiBold;title.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(title);content.Children.Add(row);
      content.Children.Add(Text("输入数字或英文后一秒内输入逗号、句号，自动变为英文逗号、句号",14,"muted"));
      RoutedEventHandler changed=delegate{
        if(Busy)return;
        cfg["punctuation_adaptive"]=punctuationSwitch.IsChecked==true;
        QueueSettingsApply();
      };
      punctuationSwitch.Checked+=changed;punctuationSwitch.Unchecked+=changed;
    }
    private void BuildCorrection(){
      var content=SectionCard(10);
      var correctionRow=new DockPanel {Margin=new Thickness(0,0,0,4)};
      correctionSwitch=new SettingsSwitch(this,Fuzzy("correction_enabled"),"输入纠错标红");
      DockPanel.SetDock(correctionSwitch,Dock.Right);correctionRow.Children.Add(correctionSwitch);
      var correctionTitle=Text("输入纠错标红",16,"text");correctionTitle.FontWeight=FontWeights.SemiBold;correctionTitle.VerticalAlignment=VerticalAlignment.Center;correctionRow.Children.Add(correctionTitle);content.Children.Add(correctionRow);
      var description=Text("自动纠正可能输入错误的拼音字母并生成正确的中文待选",14,"muted");
      content.Children.Add(description);
      var example=Text("",16,"text");example.Margin=new Thickness(0,12,0,0);example.Opacity=Fuzzy("correction_enabled")?1:.55;
      example.Inlines.Add(new System.Windows.Documents.Run("ni ga"));
      example.Inlines.Add(new System.Windows.Documents.Run("p") {Foreground=BrushOf("correction")});
      example.Inlines.Add(new System.Windows.Documents.Run(" su wo"));
      example.Inlines.Add(new System.Windows.Documents.Run("  →  ") {Foreground=BrushOf("muted")});
      example.Inlines.Add(new System.Windows.Documents.Run("你告诉我"));content.Children.Add(example);
      AutomationProperties.SetName(example,"纠错示例：nigapsuwo，字母 p 标红，中文候选为你告诉我");
      content.Children.Add(new Border {Height=1,Background=BrushOf("line"),Margin=new Thickness(0,18,0,14)});
      var learningRow=new DockPanel {Margin=new Thickness(0,0,0,4)};
      learningSwitch=new SettingsSwitch(this,Fuzzy("learning_flexible"),"柔性词频学习");
      DockPanel.SetDock(learningSwitch,Dock.Right);learningRow.Children.Add(learningSwitch);
      var learningTitle=Text("柔性词频学习",16,"text");learningTitle.FontWeight=FontWeights.SemiBold;learningTitle.VerticalAlignment=VerticalAlignment.Center;learningRow.Children.Add(learningTitle);content.Children.Add(learningRow);
      AddLearningAction(content,"开启后根据输入频次权重修改排序，关闭则默认两次选择会自动置顶","柔性词频学习","selection");
      RoutedEventHandler learningChanged=delegate{
         if(Busy)return;
         cfg["learning_flexible"]=learningSwitch.IsChecked==true;
         QueueSettingsApply();
       };
      learningSwitch.Checked+=learningChanged;learningSwitch.Unchecked+=learningChanged;
      content.Children.Add(new Border {Height=1,Background=BrushOf("line"),Margin=new Thickness(0,18,0,14)});
      var autonomousRow=new DockPanel {Margin=new Thickness(0,0,0,4)};
      autonomousSwitch=new SettingsSwitch(this,Fuzzy("learning_autonomous"),"键入自主学习");
      DockPanel.SetDock(autonomousSwitch,Dock.Right);autonomousRow.Children.Add(autonomousSwitch);
      var autonomousTitle=Text("键入自主学习",16,"text");autonomousTitle.FontWeight=FontWeights.SemiBold;autonomousTitle.VerticalAlignment=VerticalAlignment.Center;autonomousRow.Children.Add(autonomousTitle);content.Children.Add(autonomousRow);
      AddLearningAction(content,"退格改词后记住原拼音和最终上屏的中文，一次修改即可学习","键入自主学习","autonomous");
      RoutedEventHandler autonomousChanged=delegate{
         if(Busy)return;
         cfg["learning_autonomous"]=autonomousSwitch.IsChecked==true;
         QueueSettingsApply();
       };
      autonomousSwitch.Checked+=autonomousChanged;autonomousSwitch.Unchecked+=autonomousChanged;
      RoutedEventHandler changed=delegate{
         if(Busy)return;
         cfg["correction_enabled"]=correctionSwitch.IsChecked==true;
         example.Opacity=correctionSwitch.IsChecked==true?1:.55;
         QueueSettingsApply();
       };
      correctionSwitch.Checked+=changed;correctionSwitch.Unchecked+=changed;
    }
    private void BuildInputContent(){
      var content=SectionCard(10);
      var cloudRow=new DockPanel {Margin=new Thickness(0,0,0,4)};
      cloudSwitch=new SettingsSwitch(this,Fuzzy("cloud_enabled"),"云候选");
      DockPanel.SetDock(cloudSwitch,Dock.Right);cloudRow.Children.Add(cloudSwitch);
      var cloudTitle=Text("云候选",16,"text");cloudTitle.FontWeight=FontWeights.SemiBold;cloudTitle.VerticalAlignment=VerticalAlignment.Center;cloudRow.Children.Add(cloudTitle);content.Children.Add(cloudRow);
      content.Children.Add(Text("自动补充云端词语，云候选右上角显示小云朵",14,"muted"));
      RoutedEventHandler cloudChanged=delegate{
         if(Busy)return;
         cfg["cloud_enabled"]=cloudSwitch.IsChecked==true;
         QueueSettingsApply();
       };
      cloudSwitch.Checked+=cloudChanged;cloudSwitch.Unchecked+=cloudChanged;
      content.Children.Add(new Border {Height=1,Background=BrushOf("line"),Margin=new Thickness(0,18,0,14)});
      var emojiRow=new DockPanel {Margin=new Thickness(0,0,0,4)};
      emojiSwitch=new SettingsSwitch(this,Fuzzy("emoji_enabled"),"表情");
      DockPanel.SetDock(emojiSwitch,Dock.Right);emojiRow.Children.Add(emojiSwitch);
      var emojiTitle=Text("表情",16,"text");emojiTitle.FontWeight=FontWeights.SemiBold;emojiTitle.VerticalAlignment=VerticalAlignment.Center;emojiRow.Children.Add(emojiTitle);content.Children.Add(emojiRow);
      content.Children.Add(Text("输入词语时显示对应的表情候选，例如「笑哭」「开心」",14,"muted"));
      RoutedEventHandler emojiChanged=delegate{
         if(Busy)return;
         cfg["emoji_enabled"]=emojiSwitch.IsChecked==true;
         QueueSettingsApply();
       };
      emojiSwitch.Checked+=emojiChanged;emojiSwitch.Unchecked+=emojiChanged;
    }
    private void BuildMaintenance(){
      BuildInputMethod();BuildFuzzy();BuildVoice();BuildPunctuationAdaptive();BuildCorrection();BuildInputContent();
    }
    private void BuildDictionary(StackPanel content){
      var source=GitHubText("来源于白霜拼音项目",DictionaryProject,"打开白霜拼音的 GitHub 项目","白霜拼音");
      source.Margin=new Thickness(0,0,0,SectionActionGap);
      content.Children.Add(source);
      updateButton=Btn("更新词库",async delegate{await UpdateDictionary();},136,"primary",null,false,44);
      updateButton.HorizontalAlignment=HorizontalAlignment.Left;
      updateButton.IsEnabled=!Busy;
      dictionaryUpdateAction=BadgeButton(updateButton,"dictionary-button");
      dictionaryProgressButton=SectionAction("更新中",delegate{OpenDictionaryProgress(dictionaryJob);});
      dictionaryProgressButton.ToolTip="查看词库更新进度";
      var actions=new Grid {Margin=new Thickness(0,0,0,20)};
      actions.Children.Add(dictionaryUpdateAction);
      actions.Children.Add(dictionaryProgressButton);
      content.Children.Add(actions);
      RefreshDictionaryAction();
      content.Children.Add(new Border {Height=1,Background=BrushOf("line"),Margin=new Thickness(0,0,0,16)});
      content.Children.Add(Text("个人数据",14,"text"));
      var path=String.IsNullOrEmpty(rimeDir)?Text("",12,"muted"):
        LinkText(rimeDir,12,"打开个人数据文件夹",delegate{OpenFolder(rimeDir);});
      path.Margin=new Thickness(0,8,0,SectionActionGap);
      content.Children.Add(path);
      var export=SectionAction("导出数据",async delegate{await Export();});
      content.Children.Add(export);
    }
    private void RefreshDictionaryAction(){
      bool background=dictionaryJob!=null && dictionaryJob.Background;
      dictionaryUpdateAction.Visibility=background?Visibility.Collapsed:Visibility.Visible;
      dictionaryProgressButton.Visibility=background?Visibility.Visible:Visibility.Collapsed;
    }
    private void BuildAbout(){
      var content=SectionCard();
      CardHeading(content,"词库");
      BuildDictionary(content);
      content.Children.Add(new Border {Height=1,Background=BrushOf("line"),Margin=new Thickness(0,18,0,16)});
      CardHeading(content,"快捷键");
      var shuangpinHint=Text("双拼中若符号码与拼音码重合，请在双拼音节间加撇号分隔，例如“书房”输入 uu'fh。",14,"muted");
      shuangpinHint.Margin=new Thickness(0,0,0,GuideRowGap);content.Children.Add(shuangpinHint);
      foreach(var item in new[]{
        new[]{"uufh","常用符号：© ® ™"},
        new[]{"uubq","表情符号：☻ ☺ ☹"},
        new[]{"uujt","箭头：↑ ↓ ← →"},
        new[]{"uusx","数学符号：± × ÷ ∞"},
        new[]{"uuszq","圈号数字：⓪ ① ② ③"},
        new[]{"uupk","扑克牌：♠ ♥ ♣ ♦"},
        new[]{"xiaoku / kaixin","笑哭 / 开心的表情，需开启「表情」"},
        new[]{"dianzan","点赞表情，需开启「表情」"},
        new[]{"Win + .","打开 Windows 表情面板"},
        new[]{"数字 / 空格","选择候选；+ / - 翻页；回车输入原文"},
        new[]{"uriyue / UUriyue","拆字查字：「日月」查「明」（双拼用大写 UU）"},
        new[]{"rq / sj / xq","日期 / 时间 / 星期（双拼用大写 RQ / SJ / XQ）"},
        new[]{"nl / NL","农历（全拼 / 双拼）"}})GuideRow(content,item[0],item[1]);
      content.Children.Add(new Border {Height=1,Background=BrushOf("line"),Margin=new Thickness(0,0,0,16)});
      var product=ReadProjectInfo();
      object displayVersion;
      string version=Convert.ToString(product.TryGetValue("display_version",out displayVersion)?displayVersion:product["version"]);
      CardHeading(content,"Mason "+version);
      GuideRow(content,"开源协议",Convert.ToString(product["license"]));
      string github=Convert.ToString(product["github_url"]);GuideRow(content,"GitHub 地址",GitHubText(github,github,"打开 Mason 的 GitHub 项目"));
      content.Children.Add(Text("鸣谢",14,"text"));var projects=product["thanks"] as System.Collections.IList;string names=projects==null?"Rime / 小狼毫、librime、librime-lua、白霜拼音、雾凇拼音、librime-cloud、OpenCC、FlClash":String.Join("、",projects.Cast<object>().Select(Convert.ToString));
      var thanks=Text(names,13,"muted");thanks.Margin=new Thickness(0,3,0,6);content.Children.Add(thanks);
      var licenses=Text("第三方组件保留各自的开源协议和版权说明。",12,"muted");licenses.Margin=new Thickness(0,0,0,18);content.Children.Add(licenses);
      var updateActions=new StackPanel {Orientation=Orientation.Horizontal};
      checkUpdatesButton=Btn("检查更新",async delegate{await CheckUpdates();},136,"primary",null,false,44);checkUpdatesButton.HorizontalAlignment=HorizontalAlignment.Left;checkUpdatesButton.IsEnabled=!Busy;updateActions.Children.Add(BadgeButton(checkUpdatesButton,"check-updates"));
      versionNotesButton=SectionAction("更新内容",async delegate{await ShowVersionNotes(product,version);});versionNotesButton.Margin=new Thickness(12,0,0,0);versionNotesButton.IsEnabled=!Busy;updateActions.Children.Add(versionNotesButton);
      resetButton=SectionAction("恢复默认设置",async delegate{await ResetSettings();});resetButton.Margin=new Thickness(12,0,0,0);resetButton.IsEnabled=!Busy;updateActions.Children.Add(resetButton);
      content.Children.Add(updateActions);
    }
    private async Task ShowVersionNotes(Dictionary<string,object> product,string version){
      if(modalResult!=null)return;
      var body=new StackPanel();
      var notes=product.ContainsKey("release_notes")?product["release_notes"] as System.Collections.IList:null;
      if(notes==null || notes.Count==0)body.Children.Add(Text("暂无更新内容。",14,"muted"));
      else foreach(object note in notes){var line=Text((notes.Count==1?String.Empty:"• ")+Convert.ToString(note),14,"text");line.VerticalAlignment=VerticalAlignment.Top;line.Margin=new Thickness(0,0,0,8);body.Children.Add(line);}
      await ShowModal("Mason "+version+" 更新内容",body,false,null,"关闭","text",64);
    }
    private Dictionary<string,object> ReadProjectInfo(){
      string file=IOPath.Combine(AppDomain.CurrentDomain.BaseDirectory,"project-info.json");
      return json.Deserialize<Dictionary<string,object>>(File.ReadAllText(file,Encoding.UTF8));
    }
    private async Task CheckUpdates(){
      if(Busy || modalResult!=null)return;
      var data=await RunUpdateCheck("check_update","检查更新未完成");
      if(data==null)return;
      string message=Convert.ToString(data["message"]);
      ShowNotice(message);
      if(!Convert.ToBoolean(data["has_update"]))return;
      var body=new StackPanel();body.Children.Add(Text(message,14,"text"));
      var notes=data.ContainsKey("release_notes")?data["release_notes"] as System.Collections.IList:null;
      if(notes!=null && notes.Count>0){
        var heading=Text("更新内容",14,"text");heading.FontWeight=FontWeights.SemiBold;heading.Margin=new Thickness(0,14,0,5);body.Children.Add(heading);
        foreach(object note in notes){var line=Text((notes.Count==1?String.Empty:"• ")+Convert.ToString(note),13,"text");line.VerticalAlignment=VerticalAlignment.Top;line.Margin=new Thickness(0,3,0,0);body.Children.Add(line);}
      }
      var hint=Text("下载完成后自动打开升级窗口，沿用当前安装位置。",13,"muted");hint.Margin=new Thickness(0,12,0,0);body.Children.Add(hint);
      if(await ShowModal("发现新版本",body,true,null,"立即更新","primary",112))await UpdateApplication(Convert.ToString(data["latest_version"]));
    }
    private async Task<Dictionary<string,object>> RunUpdateCheck(string action,string errorTitle){
      await FlushQueuedSettings();
      if(Busy)return null;
      Busy=checkingUpdates=true;
      EnableDictionaryControls(false);
      ShowNotice("正在检查更新",false);
      string failure;
      try {
        var result=await backend.Run(action,null,null);
        if(!Convert.ToBoolean(result["ok"]))throw new InvalidOperationException(Convert.ToString(result["message"]));
        RefreshUpdateIndicators();
        return (Dictionary<string,object>)result["data"];
      } catch(Exception error) {
        failure=error.Message;
      } finally {
        Busy=checkingUpdates=false;
        EnableDictionaryControls(true);
      }
      HideNotice();
      await Info(errorTitle,failure);
      return null;
    }
    private static string FormatBytes(double bytes){if(bytes<1024)return bytes.ToString("0")+" B";if(bytes<1048576)return (bytes/1024).ToString("0.0")+" KB";return (bytes/1048576).ToString("0.0")+" MB";}
    private sealed class UpdateProgressView {
      public readonly StackPanel Body=new StackPanel();
      private readonly TextBlock phase, amount, speed;
      private readonly Border track, fill;
      private double fraction;

      public UpdateProgressView(SettingsWindow window,string message) {
        phase=window.Text(message,14,"text");
        track=new Border {
          Height=8, CornerRadius=new CornerRadius(4), Background=window.BrushOf("track"),
          Margin=new Thickness(0,18,0,10), ClipToBounds=true
        };
        fill=new Border {
          Height=8, CornerRadius=new CornerRadius(4), Background=window.BrushOf("primary"),
          HorizontalAlignment=HorizontalAlignment.Left, Width=0
        };
        track.Child=fill;
        track.SizeChanged+=delegate {PositionFill();};
        amount=window.Text("0%",13,"muted");
        speed=window.Text("正在连接…",12,"muted");
        speed.Margin=new Thickness(0,8,0,0);
        Body.Children.Add(phase);
        Body.Children.Add(track);
        Body.Children.Add(amount);
        Body.Children.Add(speed);
      }

      private void PositionFill() {fill.Width=track.ActualWidth*fraction;}

      public void Report(Dictionary<string,object> item,string afterDownload="") {
        phase.Text=Convert.ToString(item["message"]);
        bool download=Convert.ToString(item["phase"])=="download";
        object percentage;
        bool determinate=item.TryGetValue("percent",out percentage) && percentage!=null;
        double percent=determinate?Math.Max(0,Math.Min(100,Convert.ToDouble(percentage))):0;
        if(determinate)fraction=percent/100;
        else if(download)fraction=0;
        PositionFill();
        double received=Number(item,"received"),total=Number(item,"total"),rate=Number(item,"bytes_per_second");
        string bytes=download && (received>0 || total>0)?FormatBytes(received)+(total>0?" / "+FormatBytes(total):""):"";
        amount.Text=(determinate?percent.ToString("0")+"%":"")
          +(bytes.Length==0?"":(determinate?"  ·  ":"")+bytes);
        amount.Visibility=amount.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        speed.Text=download && rate>0?FormatBytes(rate)+"/s":download?"":afterDownload;
        speed.Visibility=speed.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
      }

      private static double Number(Dictionary<string,object> item,string key) {
        object value;
        return item.TryGetValue(key,out value)?Convert.ToDouble(value):0;
      }
    }

    private async Task UpdateApplication(string version){
      if(Busy)return;bool retry=true;
      while(retry){retry=false;Busy=true;updateCancellation=new CancellationTokenSource();
        var progress=new UpdateProgressView(this,"正在下载 Mason "+version);
        var modal=ShowModal("正在更新",progress.Body,true,null,null,"primary",0);
        Dictionary<string,object> prepared=null;string failure=null;
        try{var result=await backend.RunEvents("download_update",new Dictionary<string,object>{{"version",version}},delegate(Dictionary<string,object> item){Dispatcher.BeginInvoke(new Action(delegate{
            if(updateCancellation==null || updateCancellation.IsCancellationRequested || modalResult==null)return;
            progress.Report(item,"正在准备覆盖升级…");
          }));},updateCancellation.Token);if(!Convert.ToBoolean(result["ok"]))throw new InvalidOperationException(Convert.ToString(result["message"]));prepared=(Dictionary<string,object>)result["data"];
        }catch(OperationCanceledException){}catch(Exception error){failure=error.Message;}
        bool canceled=updateCancellation.IsCancellationRequested;updateCancellation.Dispose();updateCancellation=null;Busy=false;
        if(modalResult!=null)await Dismiss(!canceled && failure==null);await modal;SetStatus("");
        if(canceled)return;
        if(failure!=null){retry=await ShowModal("更新未完成",Text(failure,14,"text"),true,null,"重试","primary",88);continue;}
        string launchFailure=null;try{Busy=true;var launched=await backend.Run("launch_update",new Dictionary<string,object>{{"prepared_path",prepared["prepared_path"]},{"settings_pid",Process.GetCurrentProcess().Id}},null);if(!Convert.ToBoolean(launched["ok"]))throw new InvalidOperationException(Convert.ToString(launched["message"]));Busy=false;Close();}
        catch(Exception error){Busy=false;launchFailure=error.Message;}if(launchFailure!=null)await Info("无法开始升级",launchFailure);return;
      }
    }
    private void GuideRow(StackPanel content,string code,string meaning){GuideRow(content,code,Text(meaning,14,"muted"));}
    private void GuideRow(StackPanel content,string heading,TextBlock value){
      var row=new DockPanel {Margin=new Thickness(0,0,0,GuideRowGap)};
      var label=Text(heading,14,"text");label.Width=154;
      row.Children.Add(label);row.Children.Add(value);content.Children.Add(row);
    }
    private TextBlock GitHubText(string label,string address,string description,string underlinedText=null){
      Uri uri;
      if(!Uri.TryCreate(address,UriKind.Absolute,out uri) || uri.Scheme!=Uri.UriSchemeHttps || !String.Equals(uri.Host,"github.com",StringComparison.OrdinalIgnoreCase))return Text("待填写",14,"muted");
      Action open=delegate{OpenLocation(uri.AbsoluteUri);};
      if(String.IsNullOrEmpty(underlinedText))return LinkText(label,14,description,open,uri);
      int match=label.IndexOf(underlinedText,StringComparison.Ordinal);
      if(match<0)return LinkText(label,14,description,open,uri);
      var value=Text("",14,"muted");
      if(match>0)value.Inlines.Add(new System.Windows.Documents.Run(label.Substring(0,match)));
      value.Inlines.Add(CreateHyperlink(underlinedText,description,uri,open));
      int after=match+underlinedText.Length;
      if(after<label.Length)value.Inlines.Add(new System.Windows.Documents.Run(label.Substring(after)));
      return value;
    }
    private TextBlock LinkText(string label,double size,string description,Action open,Uri uri=null){
      var value=Text("",size,"muted");
      value.Inlines.Add(CreateHyperlink(label,description,uri,open));
      return value;
    }
    private System.Windows.Documents.Hyperlink CreateHyperlink(string label,string description,Uri uri,Action open){
      var link=new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(label)) {
        NavigateUri=uri,Foreground=BrushOf("muted"),TextDecorations=TextDecorations.Underline,Cursor=Cursors.Hand,Focusable=true,ToolTip=description
      };
      if(uri==null)link.Click+=delegate{open();};
      else link.RequestNavigate+=delegate(object sender,System.Windows.Navigation.RequestNavigateEventArgs e){e.Handled=true;open();};
      AutomationProperties.SetName(link,description);
      return link;
    }
    private void Navigate(string target){ScrollToSection(target);}
    public async void ReceiveLaunch(string command){
      for(int attempt=0;!ready && attempt<40;attempt++)await Task.Delay(100);
      if(!ready)return;if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Show();Activate();
      if(command=="update" && (!Busy || dictionaryJob!=null)){LocateUpdateButton(true);await UpdateDictionary();}
      if(command=="check_updates" && !Busy){LocateUpdateButton(false);await CheckUpdates();}
      if(command=="guide_updates")LocateUpdateButton(false);
      if(command=="dictionary_updates")LocateUpdateButton(true);
    }
    private void SetOrientation(bool value){
      if(Busy || Convert.ToBoolean(cfg["horizontal"])==value)return;
      cfg["horizontal"]=value;
      for(int i=0;i<modes.Count;i++)modes[i].SetSelected(value==(i==1),Motion.SegmentMs,Motion.OutCubic);
      DrawPreview(true);QueueSettingsApply();
    }
    private void SelectPalette(int i){
      string target=PaletteScheme(i);
      if(Busy || EffectiveScheme()==target)return;
      cfg["scheme"]=target;
      RefreshPaletteSelection();
      DrawPreview(true);QueueSettingsApply();
    }
    private void Theme(string value){
      if(Busy || ThemeMode==value)return;
      cfg["ui_theme"]=value;
      systemDark=ReadSystemDark();
      for(int i=0;i<palettes.Length;i++){
        if(!Convert.ToString(cfg["scheme"]).StartsWith("mini_"+palettes[i]+"_"))continue;
        cfg["scheme"]=PaletteScheme(i);
        break;
      }
      ApplyTheme(true);QueueSettingsApply();
    }
    private void ApplyTheme(bool animate){
      foreach(var pair in brushes){
        if(animate)Motion.Color(pair.Value,ColorOf(pair.Key),Motion.ThemeMs,Motion.FastOutSlowIn);
        else pair.Value.Color=ColorOf(pair.Key);
      }
      UpdateFadeColors(animate);
      UpdateScrollColors();
      if(systemButton!=null)systemButton.Selected=ThemeMode=="system";
      if(lightButton!=null)lightButton.Selected=ThemeMode=="light";
      if(darkButton!=null)darkButton.Selected=ThemeMode=="dark";
      foreach(var button in Buttons)button.ApplyColors(animate,Motion.ThemeMs,Motion.FastOutSlowIn);
      if(animate){
        for(int i=0;i<paletteChoices.Count;i++){
          var colors=PaletteSegments(i);
          for(int j=0;j<colors.Length;j++)Motion.Color(paletteChoices[i].Segments[j],colors[j],Motion.ThemeMs,Motion.FastOutSlowIn);
        }
        RefreshPaletteSelection();DrawPreview();
      }
      SetNativeTheme();
    }
    private void Reset(){
      if(Busy)return;
      cfg=DefaultSettings();
      systemDark=ReadSystemDark();
      ApplyTheme(false);BuildContent();
    }
    private Dictionary<string,object> DefaultSettings(){
      var defaults=new Dictionary<string,object>{{"scheme","mini_graphite_light"},{"ui_theme","system"},{"radius",10},{"fontsize",14},{"horizontal",false},{"custom_bg","#FFFFFF"},{"custom_fg","#1C2434"},{"custom_hl","#2563EB"},
        {"shuangpin_enabled",false},{"shuangpin_scheme","natural"},{"fuzzy_enabled",false},{"punctuation_adaptive",false},
        {"correction_enabled",true},{"learning_flexible",false},{"learning_autonomous",false},{"cloud_enabled",false},{"emoji_enabled",true}};
      foreach(var option in FuzzyOptions)defaults["fuzzy_"+option[0]]=false;
      return defaults;
    }
    private async Task ResetSettings(){
      if(Busy || modalResult!=null)return;
      bool accepted=await Confirm("恢复默认设置","确定要重置所有设置吗？个人词库和学习记录会保留。");
      if(!accepted)return;
      if(Installed() && qaFolder==null && File.Exists(VoiceOptions.PathIn(rimeDir)) &&
          !ApplyVoice(VoiceOptions.Read(rimeDir),VoiceOptions.Default))return;
      Reset();
      ShowNotice(Installed()?"正在恢复默认设置":"预览已恢复默认设置");
      QueueSettingsApply(0);
    }
    private void SetStatus(string message){if(statusText==message)return;statusText=message;status.Text=message;}
    private async Task Initialize(){
      string failure=null;
      try{var result=await backend.Run("state",null,null);if(!Convert.ToBoolean(result["ok"]))throw new InvalidOperationException(Convert.ToString(result["message"]));LoadData((Dictionary<string,object>)result["data"],true);SetStatus(String.IsNullOrEmpty(weaselDir)?"尚未安装 · 可以预览外观":"");ready=true;}
      catch(Exception error){failure=error.Message;SetStatus("设置读取未完成");}
      if(failure!=null){if(qaFolder!=null){WriteQaError(failure);Close();return;}await Info("提示",failure);}
      if(qaFolder!=null){await QualityCapture();return;}
      RefreshUpdateIndicators();updatePoll=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromSeconds(3)};updatePoll.Tick+=delegate{RefreshUpdateIndicators();};updatePoll.Start();
      if(arguments.Contains("--update-dictionary")){LocateUpdateButton(true);await UpdateDictionary();}
      if(arguments.Contains("--check-updates")){LocateUpdateButton(false);await CheckUpdates();}
      if(arguments.Contains("--update-notification")){bool dictionary=arguments.Any(value=>String.Equals(value,"mason-ime://dictionary/",StringComparison.OrdinalIgnoreCase) || String.Equals(value,"mason-ime://dictionary",StringComparison.OrdinalIgnoreCase));LocateUpdateButton(dictionary);}
    }
    private void LoadData(Dictionary<string,object> data,bool loadCfg){appDir=data.ContainsKey("app_dir")?Convert.ToString(data["app_dir"]):"";programDir=data.ContainsKey("program_dir")?Convert.ToString(data["program_dir"]):Convert.ToString(data["weasel_dir"]);logDir=data.ContainsKey("log_dir")?Convert.ToString(data["log_dir"]):"";backupDir=data.ContainsKey("backup_dir")?Convert.ToString(data["backup_dir"]):"";rimeDir=Convert.ToString(data["rime_dir"]);weaselDir=Convert.ToString(data["weasel_dir"]);if(loadCfg)cfg=(Dictionary<string,object>)data["cfg"];ApplyTheme(false);BuildContent();}
    private bool Installed(){return !String.IsNullOrEmpty(weaselDir) && Directory.Exists(rimeDir);}
    private async Task<bool> RequireInstalled(){
      if(Busy)return false;
      await FlushQueuedSettings();
      if(Busy)return false;
      if(Installed())return true;
      await Info("提示","请先运行 Mason.Install.exe 安装麻绳输入法。\n当前可预览和调整外观。");return false;
    }
    private void QueueSettingsApply(int delayMilliseconds=260){
      settingsRevision++;
      if(!ready || qaFolder!=null)return;
      if(!Installed()){SetStatus("尚未安装 · 当前设置仅用于预览");return;}
      settingsApplyPending=true;
      settingsApplyTimer.Stop();
      settingsApplyTimer.Interval=TimeSpan.FromMilliseconds(Math.Max(0,delayMilliseconds));
      settingsApplyTimer.Start();
    }
    private void QueuePreviewUpdate(){
      previewDirty=true;
      if(!previewUpdateTimer.IsEnabled)previewUpdateTimer.Start();
    }
    private async Task FlushQueuedSettings(){
      while(settingsApplyPending || settingsApplyRunning){
        if(settingsApplyPending && !settingsApplyRunning){
          settingsApplyTimer.Stop();
          await ApplyQueuedSettings();
        } else await Task.Delay(30);
      }
    }
    private async Task ApplyQueuedSettings(){
      if(!settingsApplyPending)return;
      if(!ready || qaFolder!=null){settingsApplyPending=false;return;}
      if(Busy || settingsApplyRunning){
        settingsApplyTimer.Stop();settingsApplyTimer.Interval=TimeSpan.FromMilliseconds(120);settingsApplyTimer.Start();return;
      }
      if(!Installed()){settingsApplyPending=false;SetStatus("尚未安装 · 当前设置仅用于预览");return;}
      settingsApplyPending=false;settingsApplyRunning=true;
      long revision=settingsRevision;
      var snapshot=new Dictionary<string,object>(cfg);
      Exception failure=null;
      try{
        var result=await backend.Run("save",new Dictionary<string,object>{{"cfg",snapshot}},null);
        if(!Convert.ToBoolean(result["ok"]))throw new InvalidOperationException(Convert.ToString(result["message"]));
        if(revision==settingsRevision && !settingsApplyPending)SetStatus("");
      }catch(Exception error){
        if(revision==settingsRevision && !settingsApplyPending){HideNotice();SetStatus("设置应用失败");failure=error;}
        else settingsApplyPending=true;
      }finally{
        settingsApplyRunning=false;
        if(settingsApplyPending && !settingsApplyTimer.IsEnabled){settingsApplyTimer.Interval=TimeSpan.FromMilliseconds(120);settingsApplyTimer.Start();}
      }
      if(failure!=null)await Info("设置未能应用",failure.Message);
    }
    private sealed class DictionaryUpdateJob {
      public EventWaitHandle CancelSignal;
      public UpdateProgressView View;
      public Task<bool> Dialog;
      public SettingsButton CancelButton;
      public Dictionary<string,object> Progress;
      public bool Background, CancelRequested;
    }

    private void EnableDictionaryControls(bool enabled) {
      foreach(var control in new Control[]{resetButton,versionNotesButton,updateButton,checkUpdatesButton,punctuationSwitch,
          correctionSwitch,learningSwitch,autonomousSwitch,cloudSwitch,emojiSwitch}) {
        if(control!=null)control.IsEnabled=enabled;
      }
      foreach(var choice in fuzzyChoices)choice.IsEnabled=enabled;
      foreach(var choice in inputMethodChoices)choice.IsEnabled=enabled;
      foreach(var choice in shuangpinChoices)choice.IsEnabled=enabled;
      foreach(var control in voiceControls)control.IsEnabled=enabled && Installed();
      if(enabled && voiceDownloadJob!=null)RefreshVoiceDownloadButtons();
    }

    private async Task UpdateDictionary() {
      if(dictionaryJob!=null){OpenDictionaryProgress(dictionaryJob);return;}
      if(modalResult!=null || !await RequireInstalled())return;
      var data=await RunUpdateCheck("check_dictionary","检查词库未完成");
      if(data==null)return;
      if(!Convert.ToBoolean(data["has_update"])){ShowNotice("词库已是最新");return;}

      var release=(Dictionary<string,object>)data["release"];
      string version=Convert.ToString(release["tag"]), current=Convert.ToString(data["current_version"]);
      ShowNotice("发现新版词库 "+version);
      var body=new StackPanel();
      body.Children.Add(Text("白霜拼音词库 "+version+(String.IsNullOrEmpty(current)?"":" · 当前 "+current),14,"text"));
      var notes=((System.Collections.IEnumerable)data["notes"]).Cast<string>().ToArray();
      if(notes.Length>0) {
        var contents=new StackPanel();
        foreach(string note in notes) {
          var line=Text("• "+note,13,"muted");
          line.Margin=new Thickness(0,0,8,8);
          contents.Children.Add(line);
        }
        body.Children.Add(new ScrollViewer {
          Content=contents,Margin=new Thickness(0,12,0,0),MaxHeight=180,
          VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled
        });
      } else {
        var unavailable=Text("上游发布说明未列出具体词条。",13,"muted");
        unavailable.Margin=new Thickness(0,12,0,0);
        body.Children.Add(unavailable);
      }
      if(await ShowModal("是否更新词库？",body,true,null,"现在更新","primary",112))await InstallDictionaryUpdate(release);
    }

    private void OpenDictionaryProgress(DictionaryUpdateJob job) {
      if(job==null || modalResult!=null)return;
      job.Background=false;
      RefreshDictionaryAction();
      job.View=new UpdateProgressView(this,"正在准备词库更新…");
      if(job.Progress!=null)job.View.Report(job.Progress);
      job.Dialog=ShowModal("正在更新词库",job.View.Body,false,null,confirmText:null,configureActions:actions=>{
        job.CancelButton=Btn("取消",delegate {CancelDictionaryUpdate(job);},64,"text",null,false,40);
        job.CancelButton.IsEnabled=!job.CancelRequested;
        actions.Children.Add(job.CancelButton);
        var background=Btn("后台更新",async delegate {
          job.Background=true;
          RefreshDictionaryAction();
          await Dismiss(true);
          if(page=="maintenance")scroll.ScrollToBottom();
        },108,"secondary",null,false,40);
        background.Margin=new Thickness(8,0,0,0);
        actions.Children.Add(background);
      });
    }

    private void CancelDictionaryUpdate(DictionaryUpdateJob job) {
      if(job.CancelRequested || dictionaryJob!=job)return;
      job.CancelRequested=true;
      job.CancelSignal.Set();
      if(job.CancelButton!=null)job.CancelButton.IsEnabled=false;
      job.Progress=new Dictionary<string,object>{{"phase","cancel"},{"message","正在取消更新…"}};
      job.View.Report(job.Progress);
    }

    private async Task InstallDictionaryUpdate(Dictionary<string,object> release) {
      if(Busy || dictionaryJob!=null)return;
      string token=Guid.NewGuid().ToString("N");
      using(var signal=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\Mason.Dictionary.Cancel."+token)) {
        var job=new DictionaryUpdateJob {CancelSignal=signal};
        dictionaryJob=job;
        Busy=true;
        EnableDictionaryControls(false);
        HideNotice();
        OpenDictionaryProgress(job);
        string message;
        bool ok=false,canceled=false;
        try {
          var payload=new Dictionary<string,object> {
            {"tag",release["tag"]},{"asset_id",release["asset_id"]},{"digest",release["digest"]},{"cancel_token",token}
          };
          var result=await backend.RunEvents("update",payload,item=>Dispatcher.BeginInvoke(new Action(delegate {
            if(dictionaryJob!=job || (job.CancelRequested && Convert.ToString(item["phase"])!="rollback"))return;
            job.Progress=item;
            if(!job.Background)job.View.Report(item);
          })),CancellationToken.None);
          ok=Convert.ToBoolean(result["ok"]);
          canceled=result.ContainsKey("canceled") && Convert.ToBoolean(result["canceled"]);
          message=Convert.ToString(result["message"]);
        } catch(Exception error) {
          message=error.Message;
        }

        bool foreground=!job.Background && modalResult!=null && job.Dialog==modalResult.Task;
        if(job.CancelButton!=null)job.CancelButton.IsEnabled=false;
        if(modalResult!=null && job.Dialog==modalResult.Task) {
          await Dismiss(true);
          await job.Dialog;
        }
        dictionaryJob=null;
        Busy=false;
        EnableDictionaryControls(true);
        RefreshDictionaryAction();
        RefreshUpdateIndicators();
        if(canceled)ShowNotice("已取消词库更新");
        else if(ok)ShowNotice(message);
        else if(foreground)await Info("词库更新未完成",message);
        else ShowNotice("词库更新未完成 · "+message.Split('\n')[0]);
      }
    }
    private async Task<bool> RunJob(string action,object payload,string pending,bool showDetails){
      if(Busy)return false;
      if(!Installed()){await Info("提示","请先安装麻绳输入法。");return false;}
      Busy=true;SetStatus(pending??"");EnableDictionaryControls(false);
      Action<string> progress=null;
      if(pending!=null)progress=update=>Dispatcher.BeginInvoke(new Action(delegate{if(Busy)SetStatus(update);}));
      string message=null,failure=null;
      try{
        var result=await backend.Run(action,payload,progress);
        message=Convert.ToString(result["message"]);
        if(!Convert.ToBoolean(result["ok"]))throw new InvalidOperationException(message);
        Busy=false;
        if(result.ContainsKey("data"))LoadData((Dictionary<string,object>)result["data"],false);
      }catch(Exception error){failure=error.Message;}
      finally{Busy=false;EnableDictionaryControls(true);}
      if(failure!=null){HideNotice();SetStatus("操作未完成");await Info("提示",failure);return false;}
      SetStatus(showDetails?message.Replace("\n"," · "):"");
      if(showDetails)await Info("提示",message);
      else ShowNotice(message);
      return true;
    }
    private void OpenLocation(string location){
      try{Process.Start(new ProcessStartInfo(location){UseShellExecute=true});}catch(Exception error){ShowInfo(error.Message);}
    }
    private void OpenFolder(string path){if(Busy)return;if(Directory.Exists(path))OpenLocation(path);else ShowInfo("目录尚不存在，请先安装输入法。");}
    private async void ShowInfo(string text){await Info("提示",text);}
    private async Task Export(){if(!await RequireInstalled())return;using(var picker=new System.Windows.Forms.FolderBrowserDialog {Description="选择导出位置（将新建「用户数据」文件夹）",ShowNewFolderButton=true}){
      if(picker.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
      await RunJob("export",new Dictionary<string,object>{{"target",picker.SelectedPath}},"正在导出个人数据…",true);
    }}
    private void RememberCustomColors(List<TextBox> fields){
      if(fields.Count!=3 || fields.Any(field=>!CustomColorMemory.IsHex(field.Text)) || String.IsNullOrWhiteSpace(rimeDir))return;
      try{CustomColorMemory.Save(rimeDir,fields.Select(field=>field.Text).ToArray());}catch(IOException){SetStatus("暂时无法记录颜色，请稍后再试。");}catch(UnauthorizedAccessException){SetStatus("暂时无法记录颜色，请稍后再试。");}
    }
    private async Task CustomColors(){if(Busy)return;string[] current=CustomColorMemory.Load(rimeDir,CandidateColors(EffectiveScheme()));string[] keys=CustomColorMemory.Keys;string[] labels={"候选窗底色","文字颜色","选中高亮"};var content=new StackPanel();var fields=new List<TextBox>();
      for(int i=0;i<3;i++){var row=new DockPanel {Margin=new Thickness(0,0,0,14)};var label=Text(labels[i],14,"text");label.Width=104;row.Children.Add(label);var chip=new Border {Width=30,Height=30,CornerRadius=new CornerRadius(8),Background=new SolidColorBrush(Parse("#"+current[i])),BorderBrush=BrushOf("line"),BorderThickness=new Thickness(1),Margin=new Thickness(0,0,12,0)};row.Children.Add(chip);
        var field=new Grid();field.ColumnDefinitions.Add(new ColumnDefinition {Width=GridLength.Auto});field.ColumnDefinitions.Add(new ColumnDefinition());
        var prefix=Text("#",14,"text");prefix.Margin=new Thickness(0,0,8,0);field.Children.Add(prefix);
        var input=new TextBox {Text=current[i],MaxLength=6,FontSize=14,Height=32,Padding=new Thickness(8,4,8,4),Foreground=BrushOf("text"),Background=Brushes.Transparent,BorderThickness=new Thickness(0),VerticalContentAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(input,labels[i]+"，6位十六进制颜色");InputMethod.SetIsInputMethodEnabled(input,false);
        var inputFrame=new Border {Height=34,CornerRadius=new CornerRadius(17),Background=BrushOf("surface"),BorderBrush=BrushOf("line"),BorderThickness=new Thickness(1),Child=input};Grid.SetColumn(inputFrame,1);field.Children.Add(inputFrame);fields.Add(input);
        input.PreviewTextInput+=delegate(object sender,TextCompositionEventArgs e){e.Handled=!System.Text.RegularExpressions.Regex.IsMatch(e.Text,@"\A[0-9A-Fa-f]+\z");};
        DataObject.AddPastingHandler(input,delegate(object sender,DataObjectPastingEventArgs e){string value=e.DataObject.GetDataPresent(DataFormats.UnicodeText)?Convert.ToString(e.DataObject.GetData(DataFormats.UnicodeText)):e.DataObject.GetDataPresent(DataFormats.Text)?Convert.ToString(e.DataObject.GetData(DataFormats.Text)):null;value=CustomColorMemory.Normalize(value);if(!System.Text.RegularExpressions.Regex.IsMatch(value,@"\A[0-9A-Fa-f]{1,6}\z") || input.Text.Length-input.SelectionLength+value.Length>6){e.CancelCommand();return;}e.DataObject=new DataObject(DataFormats.UnicodeText,value);});
        input.TextChanged+=delegate{if(CustomColorMemory.IsHex(input.Text))chip.Background=new SolidColorBrush(Parse("#"+input.Text));RememberCustomColors(fields);};row.Children.Add(field);content.Children.Add(row);
      }
      var hint=Text("输入6位十六进制颜色值，或选择下方常用颜色。",12,"muted");hint.Margin=new Thickness(0,0,0,12);content.Children.Add(hint);
      for(int i=0;i<fields.Count;i++){int fieldIndex=i;var picks=new WrapPanel {Margin=new Thickness(0,0,0,10)};var caption=Text(labels[i],12,"muted");caption.Width=104;picks.Children.Add(caption);
        foreach(string color in new[]{"#FFFFFF","#333333","#252525","#2563EB","#7958D6","#258267"}){string chosen=color;var swatch=Btn(null,delegate{fields[fieldIndex].Text=chosen.Substring(1);},26,"text",null,false,26);swatch.Padding=new Thickness(0);swatch.Content=new Ellipse {Width=22,Height=22,Fill=new SolidColorBrush(Parse(color)),Stroke=BrushOf("line"),StrokeThickness=1};AutomationProperties.SetName(swatch,"选择颜色 "+color);picks.Children.Add(swatch);}content.Children.Add(picks);}
      bool accepted=await ShowModal("自定义配色",content,true,delegate{return fields.All(field=>CustomColorMemory.IsHex(field.Text));});
      if(accepted){for(int i=0;i<keys.Length;i++)cfg[keys[i]]="#"+fields[i].Text.ToUpperInvariant();cfg["scheme"]="__custom__";RefreshPaletteSelection();DrawPreview(true);QueueSettingsApply();}
    }
    private void AddLearningAction(StackPanel content,string description,string title,string kind){
      var text=Text(description,14,"muted");
      text.Margin=new Thickness(0,0,0,SectionActionGap);
      content.Children.Add(text);
      var button=SectionAction("查看已学习",async delegate{await ShowLearnedWords(title,kind);});
      AutomationProperties.SetName(button,title+" · 查看已学习");
      content.Children.Add(button);
    }

    public sealed class LearnedMapping {
      public string Word {get;private set;}
      public string Display {get;private set;}
      public LearnedMapping(string code,string word) {Word=word;Display=String.IsNullOrEmpty(code)?word:code+" → "+word;}
    }

    private ListBox LearnedWordList() {
      var entries=new ListBox {
        Background=Brushes.Transparent, BorderThickness=new Thickness(0), Padding=new Thickness(0),
        Foreground=BrushOf("text"), BorderBrush=BrushOf("line"), Tag=BrushOf("selected")
      };
      ScrollViewer.SetHorizontalScrollBarVisibility(entries,ScrollBarVisibility.Disabled);
      ScrollViewer.SetVerticalScrollBarVisibility(entries,ScrollBarVisibility.Auto);
      VirtualizingPanel.SetVirtualizationMode(entries,VirtualizationMode.Recycling);
      entries.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)]=scroll.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)];
      entries.Resources["RimeScrollTrackMargin"]=new Thickness(0,3,0,3);
      entries.Resources["RimeScrollThumb"]=scroll.Resources["RimeScrollThumb"];
      entries.Resources["RimeScrollHover"]=scroll.Resources["RimeScrollHover"];
      entries.ItemContainerStyle=(Style)XamlReader.Parse(@"
        <Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ListBoxItem'>
          <Setter Property='Focusable' Value='False'/>
          <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
          <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>
            <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'/>
          </ControlTemplate></Setter.Value></Setter>
        </Style>");
      entries.ItemTemplate=(DataTemplate)XamlReader.Parse(@"
        <DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
          <Border BorderBrush='{Binding BorderBrush, RelativeSource={RelativeSource AncestorType=ListBox}}'
                  BorderThickness='0,0,0,1' MinHeight='44'>
            <DockPanel Margin='2,0,6,0'>
              <Button DockPanel.Dock='Right' Content='删除' Tag='{Binding Word}' Width='64' Height='32' Cursor='Hand'
                      Foreground='{Binding Foreground, RelativeSource={RelativeSource AncestorType=ListBox}}' Background='Transparent'
                      ToolTip='删除该词的全部拼音记录' AutomationProperties.Name='{Binding Word, StringFormat=删除 {0}}'>
                <Button.Template><ControlTemplate TargetType='Button'>
                  <Border x:Name='Pill' CornerRadius='16' Background='{TemplateBinding Background}'>
                    <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property='IsMouseOver' Value='True'>
                      <Setter TargetName='Pill' Property='Background' Value='{Binding Tag, RelativeSource={RelativeSource AncestorType=ListBox}}'/>
                    </Trigger>
                    <Trigger Property='IsKeyboardFocused' Value='True'>
                      <Setter TargetName='Pill' Property='Background' Value='{Binding Tag, RelativeSource={RelativeSource AncestorType=ListBox}}'/>
                    </Trigger>
                    <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate></Button.Template>
              </Button>
              <TextBlock Text='{Binding Display}' ToolTip='{Binding Display}'
                         FontSize='14' TextTrimming='CharacterEllipsis' VerticalAlignment='Center' Margin='0,0,8,0'/>
            </DockPanel>
          </Border>
        </DataTemplate>");
      return entries;
    }

    private async Task<LearnedMapping[]> ReadLearnedWords(string kind, string forget=null) {
      var payload=new Dictionary<string,object> { {"kind",kind} };
      if(forget!=null)payload.Add("word",forget);
      var reply=await backend.Run(forget==null?"learned_words":"forget_word",payload,null);
      if(!Convert.ToBoolean(reply["ok"]))throw new InvalidOperationException(Convert.ToString(reply["message"]));
      var data=(Dictionary<string,object>)reply["data"];
      object mappings;
      if(!data.TryGetValue("mappings",out mappings))
        return ((System.Collections.IEnumerable)data["words"]).Cast<string>().Select(word=>new LearnedMapping(null,word)).ToArray();
      return ((System.Collections.IEnumerable)mappings).Cast<Dictionary<string,object>>()
        .Select(entry=>new LearnedMapping(Convert.ToString(entry["code"]),Convert.ToString(entry["word"]))).ToArray();
    }

    private async Task ShowLearnedWords(string title, string kind) {
      if(!ready || modalResult!=null || !await RequireInstalled())return;

      var body=new StackPanel();
      var search=new TextBox {
        FontSize=14, Padding=new Thickness(13,0,13,0), Foreground=BrushOf("text"),
        Background=Brushes.Transparent, BorderThickness=new Thickness(0), CaretBrush=BrushOf("text"),
        VerticalContentAlignment=VerticalAlignment.Center
      };
      const string searchLabel="搜索拼音或词语";
      AutomationProperties.SetName(search,searchLabel);
      var hint=Text(searchLabel,14,"muted");
      hint.Margin=new Thickness(13,0,13,0);
      hint.IsHitTestVisible=false;
      var searchField=new Grid();
      searchField.Children.Add(search);
      searchField.Children.Add(hint);
      body.Children.Add(new Border {
        Height=40, CornerRadius=new CornerRadius(20), Background=BrushOf("surface"),
        BorderBrush=BrushOf("line"), BorderThickness=new Thickness(1), Child=searchField
      });

      var wordsList=LearnedWordList();
      AutomationProperties.SetName(wordsList,"已学习的词");
      var empty=Text("正在读取学习记录…",14,"muted");
      empty.HorizontalAlignment=HorizontalAlignment.Center;
      var listRegion=new Grid {Height=234,Margin=new Thickness(0,8,0,0)};
      listRegion.Children.Add(wordsList);
      listRegion.Children.Add(empty);
      body.Children.Add(listRegion);
      var notice=Text("",12,"muted");
      notice.Visibility=Visibility.Collapsed;
      body.Children.Add(notice);

      LearnedMapping[] words=null;
      Action filter=delegate {
        hint.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        if(words==null)return;
        string query=search.Text.Trim();
        var matches=query.Length==0?words:words.Where(entry=>entry.Display.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
        wordsList.ItemsSource=matches;
        empty.Text=words.Length==0?"暂无已学习的词":"没有匹配的词";
        empty.Visibility=matches.Length==0?Visibility.Visible:Visibility.Collapsed;
      };
      search.TextChanged+=delegate {filter();};

      var modal=ShowModal(title+"已学习",body,false,null,"关闭","text",64,420,search);
      bool deleting=false;
      wordsList.AddHandler(Button.ClickEvent,new RoutedEventHandler(async delegate(object sender,RoutedEventArgs e) {
        var button=e.OriginalSource as Button;
        var word=button==null?null:button.Tag as string;
        if(word==null || deleting || modalClosing || modal.IsCompleted)return;
        e.Handled=true;
        deleting=true;
        wordsList.IsEnabled=false;
        notice.Visibility=Visibility.Collapsed;
        try {
          words=await ReadLearnedWords(kind,word);
          if(!modal.IsCompleted && !modalClosing)filter();
        } catch(Exception error) {
          notice.Text="删除未完成。"+error.Message;
          notice.Visibility=Visibility.Visible;
        } finally {
          deleting=false;
          wordsList.IsEnabled=true;
        }
      }));

      try {
        words=await ReadLearnedWords(kind);
        if(!modal.IsCompleted && !modalClosing)filter();
      } catch(Exception error) {
        empty.Text="读取学习记录失败";
        notice.Text=error.Message;
        notice.Visibility=Visibility.Visible;
      }
      await modal;
    }

    public Task<bool> Info(string heading,string message){return ShowModal(heading,Text(message,14,"text"),false,null);}
    private Task<bool> Confirm(string heading,string message){return ShowModal(heading,Text(message,14,"text"),true,null);}
    private Task<bool> ShowModal(string heading,UIElement body,bool cancelable,Func<bool> validate,string confirmText="确定",string confirmKind="text",double confirmWidth=64,double width=348,IInputElement initialFocus=null,Action<StackPanel> configureActions=null,FrameworkElement headerAction=null){
      if(modalResult!=null)return modalResult.Task;
      focusBeforeModal=qaFolder==null?Keyboard.FocusedElement:null;
      modalResult=new TaskCompletionSource<bool>();overlay.Children.Clear();overlay.Visibility=Visibility.Visible;
      var veil=new Border {Background=new SolidColorBrush(Color.FromArgb(86,0,0,0)),Opacity=0};overlay.Children.Add(veil);
      modalCard=new Border {Width=width,MinHeight=172,CornerRadius=new CornerRadius(28),Background=BrushOf("dialog"),Padding=new Thickness(24,22,24,16),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,RenderTransformOrigin=new Point(.5,.5),Opacity=0};overlay.Children.Add(modalCard);
      var content=new StackPanel();modalCard.Child=content;
      var label=Text(heading,22,"text");
      if(headerAction==null){
        label.Margin=new Thickness(0,0,0,16);
        content.Children.Add(label);
      }else{
        var headingRow=new DockPanel {Margin=new Thickness(0,0,0,16)};
        DockPanel.SetDock(headerAction,Dock.Right);
        headingRow.Children.Add(headerAction);
        headingRow.Children.Add(label);
        content.Children.Add(headingRow);
      }
      content.Children.Add(body);
      var actions=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,20,0,0)};content.Children.Add(actions);
      if(cancelable){var cancel=Btn("取消",async delegate{await Dismiss(false);},64,"text",null,false,40);cancel.Background=Brushes.Transparent;actions.Children.Add(cancel);}
      SettingsButton confirm=null;if(confirmText!=null){confirm=Btn(confirmText,async delegate{if(validate!=null && !validate()){SetStatus("请输入6位十六进制颜色值。");return;}await Dismiss(true);},confirmWidth,confirmKind,null,false,40);if(confirmKind=="text")confirm.Background=Brushes.Transparent;actions.Children.Add(confirm);}
      if(configureActions!=null)configureActions(actions);
      modalScale=new ScaleTransform(1.2,1.2);modalCard.RenderTransform=modalScale;frame.Effect=blur;
      veil.BeginAnimation(OpacityProperty,Motion.Number(0,1,Motion.DialogMs,Motion.Alert));modalCard.BeginAnimation(OpacityProperty,Motion.Number(0,1,Motion.DialogMs,Motion.Alert));
      modalScale.BeginAnimation(ScaleTransform.ScaleXProperty,Motion.Number(1.2,1,Motion.DialogMs,Motion.Alert));modalScale.BeginAnimation(ScaleTransform.ScaleYProperty,Motion.Number(1.2,1,Motion.DialogMs,Motion.Alert));
      blur.BeginAnimation(BlurEffect.RadiusProperty,Motion.Number(0,6,Motion.DialogMs,Motion.Alert));
      var target=initialFocus??confirm??actions.Children.OfType<SettingsButton>().FirstOrDefault();if(qaFolder==null && target!=null)Keyboard.Focus(target);
      return modalResult.Task;
    }
    public async Task Dismiss(bool result){if(modalResult==null || modalClosing)return;modalClosing=true;var task=modalResult;
      if(!result && updateCancellation!=null)updateCancellation.Cancel();
      double sx=modalScale.ScaleX,sy=modalScale.ScaleY;modalScale.BeginAnimation(ScaleTransform.ScaleXProperty,null);modalScale.BeginAnimation(ScaleTransform.ScaleYProperty,null);modalScale.ScaleX=sx;modalScale.ScaleY=sy;
      modalCard.BeginAnimation(OpacityProperty,Motion.Number(modalCard.Opacity,0,Motion.DialogMs,Motion.Alert));var veil=overlay.Children[0] as Border;veil.BeginAnimation(OpacityProperty,Motion.Number(veil.Opacity,0,Motion.DialogMs,Motion.Alert));blur.BeginAnimation(BlurEffect.RadiusProperty,Motion.Number(blur.Radius,0,Motion.DialogMs,Motion.Alert));
      if(Motion.Enabled)await Task.Delay(Motion.DialogMs);overlay.Visibility=Visibility.Collapsed;overlay.Children.Clear();PruneButtons();frame.Effect=null;modalResult=null;modalClosing=false;
      if(focusBeforeModal!=null)Keyboard.Focus(focusBeforeModal);task.TrySetResult(result);
    }
    [DllImport("dwmapi.dll")]private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int length);
    private void SetNativeTheme(){try{IntPtr hwnd=new System.Windows.Interop.WindowInteropHelper(this).Handle;int value=IsDark?1:0;DwmSetWindowAttribute(hwnd,20,ref value,4);int corner=2;DwmSetWindowAttribute(hwnd,33,ref corner,4);}catch{}}
    private void Capture(string name){Capture(name,1);}
    private void Capture(string name,double scale){UpdateLayout();var bitmap=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*scale),(int)Math.Ceiling(root.ActualHeight*scale),96*scale,96*scale,PixelFormats.Pbgra32);bitmap.Render(root);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var file=File.Create(IOPath.Combine(qaFolder,name+".png")))encoder.Save(file);}
    private void WriteQaError(string error){Directory.CreateDirectory(qaFolder);File.WriteAllText(IOPath.Combine(qaFolder,"qa-error.txt"),error,Encoding.UTF8);}
    private async Task QualityCapture(){
      Directory.CreateDirectory(qaFolder);Theme("light");await Task.Delay(300);Capture("settings-light");Capture("settings-light-125",1.25);Capture("settings-light-150",1.5);Capture("settings-light-200",2);Theme("dark");await Task.Delay(350);Capture("settings-dark");
      Height=900;await Task.Delay(160);Capture("settings-full-dark");Theme("light");await Task.Delay(250);Capture("settings-full-light");Height=740;await Task.Delay(140);
      Theme("system");await Task.Delay(300);Capture("settings-follow-system");Theme("dark");await Task.Delay(300);
      cfg["fuzzy_enabled"]=false;BuildContent();Navigate("maintenance");await Task.Delay(ScrollMs+50);Capture("input-dark-disabled");
      cfg["fuzzy_enabled"]=true;cfg["fuzzy_nl"]=true;cfg["fuzzy_z_zh"]=true;cfg["fuzzy_an_ang"]=true;BuildContent();await Task.Delay(250);Capture("input-dark");
      Theme("light");await Task.Delay(250);Capture("input-light");cfg["fuzzy_enabled"]=false;BuildContent();await Task.Delay(250);Capture("input-light-disabled");
      LocateUpdateButton(true);await Task.Delay(ScrollMs+50);Capture("about-dictionary-light");
      Navigate("guide");await Task.Delay(ScrollMs+50);Capture("guide-light");scroll.ScrollToEnd();await Task.Delay(200);Capture("about-light");Theme("dark");await Task.Delay(250);Capture("about-dark");
      cfg["horizontal"]=true;cfg["fontsize"]=24;cfg["radius"]=20;BuildContent();Navigate("appearance");await Task.Delay(ScrollMs+50);Capture("candidate-max-font");
      Reset();Theme("light");await Task.Delay(250);var shown=Info("提示","界面提示测试。\n圆角与文字使用矢量抗锯齿绘制。");await Task.Delay(460);Capture("dialog-light");await Dismiss(true);await shown;
      Width=908;Height=640;await Task.Delay(180);scroll.ScrollToTop();Capture("settings-reference-size");
      scroll.ScrollToVerticalOffset(120);await Task.Delay(160);Capture("list-edge-fade");
      File.WriteAllText(IOPath.Combine(qaFolder,"qa-result.json"),json.Serialize(new{renderer="WPF vector",sections=3,light_dark=true,dialog_spring_ms=Motion.DialogMs,segment_ms=Motion.SegmentMs,check_ms=Motion.CheckMs,layout="continuous scroll",status="captured for inspection"}),Encoding.UTF8);
      Close();
    }
  }
  public static class Program {
    private static bool ReportError(string[] args,Exception error){
      for(int i=0;i<args.Length-1;i++)if(args[i]=="--qa"){
        Directory.CreateDirectory(args[i+1]);File.WriteAllText(IOPath.Combine(args[i+1],"qa-error.txt"),error.ToString(),Encoding.UTF8);return true;
      }
      MessageBox.Show(error.Message,"麻绳输入法 · 设置");return false;
    }
    [STAThread] public static void Main(string[] args){try{
      if(args.Contains("--stop-background-updates")){UpdateWatcher.Stop();return;}
      if(args.Contains("--background-updates")){string engine="";for(int i=0;i<args.Length-1;i++)if(args[i]=="--engine")engine=args[i+1];UpdateWatcher.Run(IOPath.GetFullPath(IOPath.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","scripts","settings_backend.py")),engine);return;}
      using(var instance=args.Contains("--qa")?null:new SettingsInstance()){
      if(instance!=null && !instance.TryOwn()){bool dictionary=args.Any(value=>value.Equals("mason-ime://dictionary",StringComparison.OrdinalIgnoreCase) || value.Equals("mason-ime://dictionary/",StringComparison.OrdinalIgnoreCase));instance.Send(args.Contains("--update-notification")?(dictionary?"dictionary_updates":"guide_updates"):args.Contains("--update-dictionary")?"update":args.Contains("--check-updates")?"check_updates":"activate");return;}
      var app=new Application();app.DispatcherUnhandledException+=delegate(object sender,DispatcherUnhandledExceptionEventArgs e){bool qa=ReportError(args,e.Exception);e.Handled=true;if(qa)app.Shutdown(1);};
      var window=new SettingsWindow(args);if(instance!=null)instance.Listen(command=>window.Dispatcher.BeginInvoke(new Action(delegate{window.ReceiveLaunch(command);})));
      app.Run(window);}
    }catch(Exception error){ReportError(args,error);}}
  }
}
