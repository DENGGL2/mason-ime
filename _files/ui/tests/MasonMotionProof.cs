using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using Mason;

public static class MasonMotionProof {
  static readonly BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
  static object Read(SettingsWindow window,string name){return typeof(SettingsWindow).GetField(name,Hidden).GetValue(window);}
  static void Call(SettingsWindow window,string name,params object[] args){typeof(SettingsWindow).GetMethod(name,Hidden).Invoke(window,args);}
  static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
  static double Offset(FrameworkElement heading,StackPanel list){return heading.TranslatePoint(new Point(),list).Y;}
  [STAThread]public static int Main(string[] args){
    if(args.Length!=2)return 2;
    var result=new Dictionary<string,object>();int exit=1;
    var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
    var window=new SettingsWindow(new[]{"--backend",args[0]}) {WindowStartupLocation=WindowStartupLocation.Manual,Left=-16000,Top=-16000,ShowActivated=false,ShowInTaskbar=false};
    bool closed=false;window.Closed+=delegate{closed=true;};
    window.Loaded+=async delegate{
      try{
        for(int attempt=0;attempt<80 && !(bool)Read(window,"ready");attempt++)await Task.Delay(50);
        Require((bool)Read(window,"ready"),"Private settings backend did not initialize.");
        var root=(Grid)Read(window,"root");
        var scroll=(ScrollViewer)Read(window,"scroll");var list=(StackPanel)Read(window,"list");
        var headings=(Dictionary<string,TextBlock>)Read(window,"headings");
        var first=headings["appearance"];var input=headings["maintenance"];var guide=headings["guide"];
        var nav=(TranslateTransform)Read(window,"navPosition");
        window.UpdateLayout();
        Point position=first.TranslatePoint(new Point(),root);
        Require(WindowChrome.GetWindowChrome(window)!=null && root.RowDefinitions[0].ActualHeight==32,"The caption did not have its integrated 32 DIP area.");
        var rail=(Grid)((Grid)Read(window,"frame")).Children[0];
        var fadeTop=(Border)Read(window,"fadeTop");var fadeBottom=(Border)Read(window,"fadeBottom");
        Require(window.Title=="设置" && fadeTop.Opacity==0 && fadeBottom.Opacity==1,"Title or the initial edge fade was incorrect.");
        Require(((Grid)root.Children[0]).Background==rail.Background,"The caption and navigation rail used different surfaces.");
        Require(list.Children.Count==3 && first.Text=="外观" && input.Text=="输入" && guide.Text=="关于","The three headings did not share a scroll view.");
        Require(root.Opacity==1 && root.RenderTransform.Value.IsIdentity,"Settings opened at a displaced or translucent position.");
        double startPill=nav.Y,guideOffset=Offset(guide,list);
        Call(window,"Navigate","guide");
        await Task.Delay(85);
        if(Motion.Enabled){
          Require(scroll.VerticalOffset>1 && scroll.VerticalOffset<guideOffset-1,"Animated navigation did not move the actual scroll offset through an intermediate position.");
          Require(nav.Y>startPill && nav.Y<startPill+140,"The selection pill did not interpolate.");
        }
        Call(window,"Navigate","appearance");await Task.Delay(45);Call(window,"Navigate","maintenance");
        await Task.Delay(370);window.UpdateLayout();
        Require((string)Read(window,"page")=="maintenance" && ReferenceEquals(input,headings["maintenance"]),"Rapid navigation replaced the content or selected the wrong section.");
        Require(Math.Abs(input.TranslatePoint(new Point(),root).Y-position.Y)<=1,"Input did not settle at the shared heading position.");
        Require(root.Opacity==1 && root.RenderTransform.Value.IsIdentity,"Navigation moved or faded the whole window.");
        var inputCards=((StackPanel)list.Children[1]).Children.OfType<Border>().ToArray();
        var aboutCards=((StackPanel)list.Children[2]).Children.OfType<Border>().ToArray();
        var appearanceCards=((StackPanel)list.Children[0]).Children.OfType<Border>().ToArray();
        Require(appearanceCards.Length==1 && ((FrameworkElement)Read(window,"preview")).IsDescendantOf(appearanceCards[0]),"Appearance did not combine its settings in one card.");
        var palette=window.Buttons.Where(button=>button.Kind=="palette").ToArray();
        Require(palette.Length==4 && AutomationProperties.GetName(palette[0])=="石墨灰","Graphite was not the first palette.");
        var aboutLabels=((StackPanel)aboutCards[0].Child).Children.OfType<TextBlock>().Select(label=>label.Text).ToArray();
        Require(aboutLabels.Contains("词库") && aboutLabels.Contains("快捷键") && aboutLabels.Contains("Mason 2.4.12"),"About headings were missing.");
        Require(inputCards.Length==3 && inputCards[1].Margin.Top==10 && inputCards[2].Margin.Top==10,"The three input cards did not use compact spacing.");
        Require(aboutCards.Length==1 && ((FrameworkElement)Read(window,"updateButton")).IsDescendantOf(aboutCards[0]) &&
          ((FrameworkElement)Read(window,"checkUpdatesButton")).IsDescendantOf(aboutCards[0]),"About did not combine the dictionary, guide and update in one card.");
        var cards=appearanceCards.Concat(inputCards).Concat(aboutCards);
        foreach(Border card in cards)Require(card.BorderThickness==new Thickness(0) && card.CornerRadius==new CornerRadius(16) && card.Background==window.BrushOf("soft"),"A section card no longer matches the preview.");
        scroll.ScrollToVerticalOffset(guideOffset+10);await Task.Delay(80);
        Require((string)Read(window,"page")=="guide" && ((Grid)Read(window,"footerRegion")).Visibility==Visibility.Visible,"Manual scrolling did not select About or changed the footer.");
        Require(((Control)Read(window,"saveButton")).IsVisible && ((Control)Read(window,"resetButton")).IsVisible,"About hid a settings action.");
        Call(window,"LocateUpdateButton",true);await Task.Delay(400);
        var dictionary=(FrameworkElement)Read(window,"updateButton");
        double dictionaryY=dictionary.TranslatePoint(new Point(),root).Y;
        Require((string)Read(window,"page")=="guide" && dictionaryY>=root.RowDefinitions[0].ActualHeight+fadeTop.ActualHeight && dictionaryY+dictionary.ActualHeight<root.ActualHeight-60,"The dictionary update deep link missed About or its button.");
        Call(window,"LocateUpdateButton",false);await Task.Delay(400);
        var update=(FrameworkElement)Read(window,"checkUpdatesButton");
        var updateY=update.TranslatePoint(new Point(),root).Y;
        Require((string)Read(window,"page")=="guide" && updateY>=position.Y && updateY+update.ActualHeight<root.ActualHeight-60,"The application update deep link did not reveal its button.");
        scroll.ScrollToEnd();await Task.Delay(80);
        Require(fadeTop.Opacity==1 && fadeBottom.Opacity==0,"The bottom fade remained when the list reached its end.");
        if(Motion.Enabled && SystemParameters.WheelScrollLines!=0){
          double wheelStep=SystemParameters.WheelScrollLines<0?scroll.ViewportHeight:16.0*SystemParameters.WheelScrollLines;
          scroll.ScrollToVerticalOffset(guideOffset-8);await Task.Delay(80);
          double wheelFrom=scroll.VerticalOffset;
          double wheelTo=Math.Min(scroll.ScrollableHeight,wheelFrom+wheelStep);
          Rect originalSlot=LayoutInformation.GetLayoutSlot(list);
          var wheel=new MouseWheelEventArgs(Mouse.PrimaryDevice,0,-120) {RoutedEvent=UIElement.PreviewMouseWheelEvent};
          scroll.RaiseEvent(wheel);await Task.Delay(55);
          Require(wheel.Handled && scroll.VerticalOffset>wheelFrom && scroll.VerticalOffset<wheelTo,"The wheel did not ease through an intermediate offset.");
          Require(LayoutInformation.GetLayoutSlot(list)==originalSlot && list.RenderTransform.Value.OffsetY<0,"Wheel animation rearranged the list instead of translating it.");
          await Task.Delay(165);
          Require(Math.Abs(scroll.VerticalOffset-wheelTo)<=1 && (string)Read(window,"page")=="guide","Wheel easing lost its destination or active section.");
          scroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice,0,120){RoutedEvent=UIElement.PreviewMouseWheelEvent});
          await Task.Delay(35);
          Call(window,"Navigate","maintenance");await Task.Delay(390);
          Require(Math.Abs(scroll.VerticalOffset-Offset(input,list))<=1,"Tab navigation could not interrupt a wheel scroll.");
        }
        Call(window,"Navigate","appearance");await Task.Delay(400);
        Call(window,"SelectPalette",1);await Task.Delay(70);
        Require(!palette[0].Selected && palette[1].Selected && window.Buttons.Contains(palette[1]),"Palette switching replaced its controls or did not select the color.");
        Call(window,"Theme","dark");
        var popup=(Border)((Canvas)Read(window,"preview")).Children[0];
        Require(popup.Opacity==1 && popup.RenderTransform.Value.IsIdentity,"Switching the theme animated the preview.");
        await Task.Delay(230);
        Require(window.Buttons.Contains(palette[1]) && palette[1].Selected,"Theme switching rebuilt its controls or lost the palette.");
        var fade=(GradientStop)Read(window,"fadeSolid");
        Require(fade.Color==window.BrushOf("rail").Color,"Fades and navigation did not use the same gray.");
        var cfg=(Dictionary<string,object>)Read(window,"cfg");
        cfg["fuzzy_enabled"]=false;cfg["fuzzy_nl"]=true;
        Call(window,"BuildContent");
        var fuzzy=(List<SettingsButton>)Read(window,"fuzzyChoices");
        Require(fuzzy.Count==12 && fuzzy.All(item=>item.IsEnabled && !item.Selected),"Legacy disabled pairs were reactivated or locked.");
        fuzzy[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent,fuzzy[1]));
        Require((bool)cfg["fuzzy_enabled"] && (bool)cfg["fuzzy_lr"] && !(bool)cfg["fuzzy_nl"],"Selecting a pair did not activate fuzzy matching independently.");
        fuzzy[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent,fuzzy[0]));
        fuzzy[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent,fuzzy[1]));
        Require((bool)cfg["fuzzy_enabled"] && (bool)cfg["fuzzy_nl"] && !(bool)cfg["fuzzy_lr"],"Clearing one of two pairs disabled fuzzy matching.");
        fuzzy[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent,fuzzy[0]));
        Require(!(bool)cfg["fuzzy_enabled"],"Clearing the last pair did not disable fuzzy matching.");
        window.Busy=true;window.Close();Require(!closed,"Closing interrupted an active operation.");window.Busy=false;
        var notice=window.Info("提示","设置验证");await Task.Delay(300);await window.Dismiss(true);await notice;
        Require(((Grid)Read(window,"overlay")).Visibility==Visibility.Collapsed,"Dialog blocked controls after closing.");
        window.Close();Require(closed,"Stable settings did not close immediately.");
        result["status"]="passed";result["continuous_scroll"]=true;result["interrupted_navigation"]=true;result["animated_selection"]=Motion.Enabled;result["wheel_easing"]=Motion.Enabled && SystemParameters.WheelScrollLines!=0;result["stable_list_layout"]=true;result["persistent_footer"]=true;result["merged_about"]=true;result["fuzzy_pair_toggles"]=true;result["deep_links"]=true;result["busy_close"]=true;exit=0;
      }catch(Exception error){result["status"]="failed";result["error"]=error.ToString();}
      finally{File.WriteAllText(args[1],new JavaScriptSerializer().Serialize(result),new UTF8Encoding(false));if(!closed)window.Close();app.Shutdown(exit);}
    };
    window.Show();app.Run();return exit;
  }
}
