#pragma once
#include <objidl.h>
#include <gdiplus.h>
#include <array>
#include <memory>
#include <sstream>
#include "MasonUpdateIndicators.h"
#pragma comment(lib,"gdiplus.lib")

namespace MasonTaskbarMenu {
using namespace Gdiplus;
constexpr wchar_t ClassName[]=L"Mason.TaskbarMenu";
constexpr wchar_t ModeMutex[]=L"Local\\Mason.ModeStore";
constexpr int Width=198,Padding=7,RowHeight=34,Gap=8,Height=Padding*2+RowHeight*7+Gap;
constexpr const char* ModeNames[]={"ascii_mode","traditionalization","full_shape","chinese_english"};
constexpr const wchar_t* Labels[]={L"中英切换",L"简繁切换",L"半全角切换",L"翻译切换",L"设置",L"更新词库",L"检查更新"};
constexpr const wchar_t* Actions[]={L"/settings",L"--menu mason:dict",L"/updates"};

struct Installation {
  std::wstring user,launcher;
  explicit operator bool() const {return !user.empty() && !launcher.empty();}
};
#ifdef MASON_UPDATE_PROOF
inline Installation proofInstallation;
#endif
inline std::wstring Registry(const wchar_t* subkey,const wchar_t* name) {
  wchar_t value[1024]{};DWORD size=sizeof(value);
  return RegGetValueW(HKEY_CURRENT_USER,subkey,name,RRF_RT_REG_SZ,nullptr,value,&size)==ERROR_SUCCESS?value:L"";
}
inline Installation Installed() {
#ifdef MASON_UPDATE_PROOF
  if(proofInstallation)return proofInstallation;
#endif
  const wchar_t* key=L"Software\\Classes\\mason";
  if(Registry(key,L"Mason.MenuOwner")!=L"Mason")return {};
  auto folder=Registry(key,L"Mason.InstallDir");
  auto user=MasonUpdateIndicators::UserRoot();
  while(!folder.empty() && folder.back()==L'\\')folder.pop_back();
  while(!user.empty() && user.back()==L'\\')user.pop_back();
  if(folder.empty() || _wcsicmp(user.c_str(),(folder+L"\\用户数据").c_str())!=0)return {};
  const auto launcher=folder+L"\\程序\\Mason.Deployer.exe";
  const DWORD attributes=GetFileAttributesW(launcher.c_str());
  if(attributes==INVALID_FILE_ATTRIBUTES || (attributes&FILE_ATTRIBUTE_DIRECTORY))return {};
  return {std::move(user),launcher};
}

inline std::string ReadFileText(const std::wstring& path,DWORD limit) {
  HANDLE file=CreateFileW(path.c_str(),GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_WRITE|FILE_SHARE_DELETE,
                          nullptr,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,nullptr);
  if(file==INVALID_HANDLE_VALUE)return {};
  std::string value(limit+1,'\0');DWORD size=0;
  BOOL read=ReadFile(file,value.data(),limit+1,&size,nullptr);CloseHandle(file);
  if(!read || size>limit)return {};
  value.resize(size);
  if(value.compare(0,3,"\xef\xbb\xbf")==0)value.erase(0,3);
  return value;
}

struct Modes {
  std::array<bool,4> enabled{};
  std::string revision;
};
inline Modes ReadModes(const std::wstring& path) {
  std::istringstream rows(ReadFileText(path,2048));std::string line,end;
  Modes mode;unsigned seen=0;
  while(std::getline(rows,line)){
    if(!line.empty() && line.back()=='\r')line.pop_back();
    if(line.empty())continue;
    const auto equal=line.find('=');
    if(equal==std::string::npos)return {};
    const auto key=line.substr(0,equal),value=line.substr(equal+1);
    if(key=="revision"){if(!mode.revision.empty())return {};mode.revision=value;}
    else if(key=="end"){if(!end.empty())return {};end=value;}
    else for(unsigned i=0;i<mode.enabled.size();i++){
      if(key!=ModeNames[i])continue;
      const unsigned bit=1u<<i;
      if((seen&bit) || (value!="1" && value!="0"))return {};
      seen|=bit;mode.enabled[i]=value=="1";break;
    }
  }
  if(seen!=15 || mode.revision.empty() || mode.revision.size()>80 || mode.revision!=end
      || mode.revision.find_first_not_of("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_")!=std::string::npos)return {};
  return mode;
}
inline Modes CurrentModes(const std::wstring& user) {
  auto command=ReadModes(user+L"\\.mason-modes-command.ini");
  auto observed=ReadModes(user+L"\\.mason-modes-state.ini");
  return !command.revision.empty() && command.revision!=observed.revision?command:observed;
}
struct ModeWriteLock {
  HANDLE handle=CreateMutexW(nullptr,FALSE,ModeMutex);
  bool owned=false;
  ModeWriteLock(){if(handle){const DWORD result=WaitForSingleObject(handle,100);owned=result==WAIT_OBJECT_0 || result==WAIT_ABANDONED;}}
  ~ModeWriteLock(){if(owned)ReleaseMutex(handle);if(handle)CloseHandle(handle);}
};
inline bool SetMode(const std::wstring& user,unsigned index,bool enabled,Modes& result) {
  ModeWriteLock lock;
  if(!lock.owned || index>=result.enabled.size())return false;
  auto mode=CurrentModes(user);
  mode.enabled[index]=enabled;
  GUID unique{};
  wchar_t guid[39]{};
  if(FAILED(CoCreateGuid(&unique)) || !StringFromGUID2(unique,guid,39))return false;
  mode.revision.clear();
  for(const wchar_t ch:guid)if(ch && ch!=L'{' && ch!=L'}' && ch!=L'-')mode.revision+=static_cast<char>(ch);
  std::string text="revision="+mode.revision+'\n';
  for(unsigned i=0;i<mode.enabled.size();i++)text+=std::string(ModeNames[i])+(mode.enabled[i]?"=1\n":"=0\n");
  text+="end="+mode.revision+'\n';
  const auto temporary=user+L"\\.mason-modes-new-"+std::wstring(mode.revision.begin(),mode.revision.end())+L".ini";
  const auto target=user+L"\\.mason-modes-command.ini";
  HANDLE file=CreateFileW(temporary.c_str(),GENERIC_WRITE,0,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr);
  if(file==INVALID_HANDLE_VALUE)return false;
  DWORD written=0;
  const bool saved=WriteFile(file,text.data(),static_cast<DWORD>(text.size()),&written,nullptr) && written==text.size();
  CloseHandle(file);
  if(!saved || !MoveFileExW(temporary.c_str(),target.c_str(),MOVEFILE_REPLACE_EXISTING|MOVEFILE_WRITE_THROUGH)){
    DeleteFileW(temporary.c_str());return false;
  }
  result=std::move(mode);
  return true;
}

inline std::string Trim(const std::string& line) {
  auto start=line.find_first_not_of(" \t\r");
  return start==std::string::npos?std::string():line.substr(start,line.find_last_not_of(" \t\r")-start+1);
}
inline std::string Value(const std::string& text,const std::string& wanted) {
  std::istringstream rows(text);std::string line;
  while(std::getline(rows,line)){
    const auto colon=line.find(':');
    if(colon==std::string::npos)continue;
    auto key=Trim(line.substr(0,colon));
    if(key.size()>1 && (key.front()=='"' || key.front()=='\'') && key.front()==key.back())key=key.substr(1,key.size()-2);
    if(key!=wanted)continue;
    auto value=Trim(line.substr(colon+1,line.find('#',colon+1)-colon-1));
    if(value.size()>1 && (value.front()=='"' || value.front()=='\'') && value.front()==value.back())return value.substr(1,value.size()-2);
    return value;
  }
  return {};
}
inline std::string Block(const std::string& text,const std::string& key) {
  std::istringstream rows(text);std::string line,result;size_t indent=std::string::npos;
  while(std::getline(rows,line)){
    const auto content=Trim(line);
    if(content.empty() || content.front()=='#')continue;
    const auto left=line.find_first_not_of(" \t");
    if(indent!=std::string::npos){
      if(left<=indent)break;
      result+=line+'\n';
    }else if(content==key+":" || content=="\""+key+"\":"
             || content=="'"+key+"':")indent=left;
  }
  return result;
}
inline Color SchemeColor(const std::string& block,const char* key,Color fallback) {
  const auto hex=Value(block,key);
  if((hex.size()!=8 && hex.size()!=10) || hex.rfind("0x",0)!=0 || hex.find_first_not_of("0123456789abcdefABCDEF",2)!=std::string::npos)return fallback;
  const auto abgr=std::stoul(hex.substr(2),nullptr,16);
  return Color(static_cast<BYTE>(abgr),static_cast<BYTE>(abgr>>8),static_cast<BYTE>(abgr>>16));
}
struct Palette {Color background,text,selected,selectedText,line;};
inline Palette ReadPalette(const std::wstring& user) {
  auto custom=ReadFileText(user+L"\\weasel.custom.yaml",131072);
  const auto mode=Value(custom,"# rime-mini-ui");
  DWORD light=1,size=sizeof(light);
  RegGetValueW(HKEY_CURRENT_USER,L"Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize",
               L"AppsUseLightTheme",RRF_RT_REG_DWORD,nullptr,&light,&size);
  auto scheme=Value(custom,"style/color_scheme");
  const bool dark=mode=="dark" || (mode=="system" && !light)
    || (mode.empty() && (scheme.empty()?!light:scheme.size()>5 && scheme.compare(scheme.size()-5,5,"_dark")==0));
  if(mode=="system" && dark){
    const auto alternative=Value(custom,"style/color_scheme_dark");
    if(!alternative.empty())scheme=alternative;
  }
  if(scheme.empty())scheme=dark?"mini_graphite_dark":"mini_graphite_light";
  auto block=Block(custom,"preset_color_schemes/"+scheme);
  if(block.empty())block=Block(Block(ReadFileText(user+L"\\build\\weasel.yaml",262144),"preset_color_schemes"),scheme);
  const Color bg=dark?Color(51,51,51):Color(255,255,255);
  const Color fg=dark?Color(237,241,250):Color(36,48,71);
  return {SchemeColor(block,"back_color",bg),SchemeColor(block,"candidate_text_color",fg),
    SchemeColor(block,"hilited_candidate_back_color",dark?Color(208,208,208):Color(37,37,37)),
    SchemeColor(block,"hilited_candidate_text_color",dark?Color(17,24,39):Color(255,255,255)),
    SchemeColor(block,"border_color",dark?Color(85,85,85):Color(223,229,239))};
}

inline float RowTop(int index){return static_cast<float>(Padding+index*RowHeight+(index>=4?Gap:0));}
inline void Round(Graphics& draw,const RectF& bounds,float radius,Color fill,const Color* border=nullptr) {
  GraphicsPath path;const float d=radius*2,x=bounds.X,y=bounds.Y,r=bounds.GetRight(),b=bounds.GetBottom();
  path.AddArc(x,y,d,d,180,90);path.AddArc(r-d,y,d,d,270,90);
  path.AddArc(r-d,b-d,d,d,0,90);path.AddArc(x,b-d,d,d,90,90);path.CloseFigure();
  SolidBrush brush(fill);draw.FillPath(&brush,&path);
  if(border){Pen line(*border,1);draw.DrawPath(&line,&path);}
}
inline Color Mix(Color from,Color to,float t) {
  const auto channel=[t](BYTE a,BYTE b){return static_cast<BYTE>(std::lround(a+(b-a)*t));};
  return Color(channel(from.GetR(),to.GetR()),channel(from.GetG(),to.GetG()),channel(from.GetB(),to.GetB()));
}
inline void Draw(Graphics& graphics,const Palette& palette,const std::array<float,4>& switches,int hover,
    const MasonUpdateIndicators::Snapshot& updates) {
  graphics.SetSmoothingMode(SmoothingModeAntiAlias);
  graphics.SetTextRenderingHint(TextRenderingHintAntiAliasGridFit);
  Round(graphics,RectF(.5f,.5f,Width-1.f,Height-1.f),10,palette.background,&palette.line);
  Font font(L"Microsoft YaHei UI",13,FontStyleRegular,UnitPixel);
  StringFormat format;format.SetLineAlignment(StringAlignmentCenter);format.SetFormatFlags(StringFormatFlagsNoWrap);
  Pen divider(palette.line,1);
  graphics.DrawLine(&divider,15.f,RowTop(4)-Gap/2.f,Width-15.f,RowTop(4)-Gap/2.f);
  for(int row=0;row<7;row++){
    const float top=RowTop(row);
    const bool selected=hover==row;
    const Color background=selected?palette.selected:palette.background;
    const Color ink=selected?palette.selectedText:palette.text;
    if(selected)Round(graphics,RectF(Padding,top+1,Width-Padding*2,RowHeight-2),7,background);
    SolidBrush text(ink);
    graphics.DrawString(Labels[row],-1,&font,RectF(17,top,125,RowHeight),&format,&text);
    if(row<4){
      const float t=switches[row],x=Width-52.f,y=top+7.f;
      Color track=Mix(background,ink,.12f),outline=Mix(background,ink,.58f);
      Color fill=Mix(track,ink,t),edge=Mix(outline,ink,t);
      Round(graphics,RectF(x,y,34,20),10,fill,&edge);
      const float radius=5.2f+2.3f*t,center=x+10.f+14.f*t;
      SolidBrush thumb(Mix(outline,background,t));
      graphics.FillEllipse(&thumb,center-radius,y+10.f-radius,radius*2,radius*2);
    }else if((row==5 && updates.dictionary) || (row==6 && updates.application)){
      SolidBrush dot(Color(0xDD,0x78,0x82));graphics.FillEllipse(&dot,Width-27.f,top+13.f,8.f,8.f);
    }
  }
}

struct Flyout {
  Installation installation;
  Palette palette;
  Modes modes;
  MasonUpdateIndicators::Snapshot updates;
  std::array<float,4> origin{},position{};
  ULONGLONG changed=0;
  float scale=1;
  int hover=-1,pressed=-1;
  HWND foreground=nullptr;
  unsigned buttons=0;
  ULONG_PTR graphicsToken=0;
  HDC dc=nullptr;
  HBITMAP bitmap=nullptr;
  HGDIOBJ old=nullptr;
  void* bits=nullptr;
  int width=0,height=0;
  ~Flyout(){if(dc && old)SelectObject(dc,old);if(bitmap)DeleteObject(bitmap);if(dc)DeleteDC(dc);if(graphicsToken)GdiplusShutdown(graphicsToken);}
};
inline thread_local HWND visible=nullptr;
inline thread_local UINT_PTR pending=0;
inline thread_local POINT scheduledPoint{};
inline thread_local Installation scheduledInstall;

inline bool Present(HWND window,Flyout& flyout,POINT* location=nullptr) {
  Bitmap bitmap(flyout.width,flyout.height,flyout.width*4,PixelFormat32bppPARGB,static_cast<BYTE*>(flyout.bits));
  {
    Graphics draw(&bitmap);
    if(draw.GetLastStatus()!=Ok)return false;
    draw.Clear(Color(0,0,0,0));
    draw.ScaleTransform(flyout.scale,flyout.scale);
    Draw(draw,flyout.palette,flyout.position,flyout.hover,flyout.updates);
  }
  POINT source{};SIZE size{flyout.width,flyout.height};
  BLENDFUNCTION alpha{AC_SRC_OVER,0,255,AC_SRC_ALPHA};
  return UpdateLayeredWindow(window,nullptr,location,&size,flyout.dc,&source,0,&alpha,ULW_ALPHA)!=FALSE;
}
inline bool OpenAction(const Installation& installation,int row) {
  if(row<4 || row>6)return false;
  auto command=L"\""+installation.launcher+L"\" "+Actions[row-4];
  STARTUPINFOW startup{sizeof(startup)};PROCESS_INFORMATION child{};
  if(!CreateProcessW(installation.launcher.c_str(),command.data(),nullptr,nullptr,FALSE,CREATE_NO_WINDOW,nullptr,nullptr,&startup,&child))return false;
  CloseHandle(child.hThread);CloseHandle(child.hProcess);
  return true;
}
inline int Hit(Flyout& flyout,LPARAM lparam) {
  const float x=static_cast<short>(LOWORD(lparam))/flyout.scale,y=static_cast<short>(HIWORD(lparam))/flyout.scale;
  if(x<Padding || x>=Width-Padding)return -1;
  for(int i=0;i<7;i++)if(y>=RowTop(i) && y<RowTop(i)+RowHeight)return i;
  return -1;
}
inline bool Click(Flyout& flyout,int row) {
  if(row<0 || row>=4)return false;
  if(!SetMode(flyout.installation.user,row,!flyout.modes.enabled[row],flyout.modes))return false;
  flyout.origin=flyout.position;flyout.changed=GetTickCount64();
  return true;
}
inline bool Animate(Flyout& flyout,ULONGLONG now) {
  if(!flyout.changed)return false;
  const float remaining=(std::max)(0.f,1.f-(now-flyout.changed)/180.f);
  const float p=1.f-remaining*remaining*remaining;
  for(unsigned i=0;i<flyout.position.size();i++)
    flyout.position[i]=flyout.origin[i]+((flyout.modes.enabled[i]?1.f:0.f)-flyout.origin[i])*p;
  if(remaining==0)flyout.changed=0;
  return true;
}
inline unsigned PressedButtons() {
  return ((GetAsyncKeyState(VK_LBUTTON)&0x8000)?1:0) | ((GetAsyncKeyState(VK_RBUTTON)&0x8000)?2:0);
}
inline UINT FindDpi(HWND window) {
  using Query=UINT(WINAPI*)(HWND);
  auto get=reinterpret_cast<Query>(GetProcAddress(GetModuleHandleW(L"user32.dll"),"GetDpiForWindow"));
  if(get && window){const UINT dpi=get(window);if(dpi)return dpi;}
  HDC screen=GetDC(nullptr);
  if(!screen)return 96;
  const int dpi=GetDeviceCaps(screen,LOGPIXELSX);
  ReleaseDC(nullptr,screen);
  return dpi>0?static_cast<UINT>(dpi):96;
}
inline LRESULT CALLBACK Procedure(HWND window,UINT message,WPARAM wparam,LPARAM lparam) noexcept {
  auto* flyout=reinterpret_cast<Flyout*>(GetWindowLongPtrW(window,GWLP_USERDATA));
  if(message==WM_NCCREATE){
    auto* owner=static_cast<std::unique_ptr<Flyout>*>(reinterpret_cast<CREATESTRUCTW*>(lparam)->lpCreateParams);
    SetWindowLongPtrW(window,GWLP_USERDATA,reinterpret_cast<LONG_PTR>(owner->release()));return TRUE;
  }
  if(message==WM_MOUSEACTIVATE)return MA_NOACTIVATE;
  if(message==WM_NCHITTEST)return HTCLIENT;
  if(message==WM_ERASEBKGND)return 1;
  if(!flyout)return DefWindowProcW(window,message,wparam,lparam);
  try {
    if(message==WM_MOUSEMOVE){
      const int row=Hit(*flyout,lparam);
      if(row!=flyout->hover){flyout->hover=row;Present(window,*flyout);}
      TRACKMOUSEEVENT track{sizeof(track),TME_LEAVE,window,0};TrackMouseEvent(&track);return 0;
    }
    if(message==WM_MOUSELEAVE){flyout->hover=flyout->pressed=-1;Present(window,*flyout);return 0;}
    if(message==WM_LBUTTONDOWN){flyout->pressed=Hit(*flyout,lparam);return 0;}
    if(message==WM_LBUTTONUP){
      const int row=Hit(*flyout,lparam),armed=flyout->pressed;flyout->pressed=-1;
      if(row>=0 && row==armed){
        if(row<4){if(!Click(*flyout,row))MessageBeep(MB_ICONWARNING);}
        else if(OpenAction(flyout->installation,row))DestroyWindow(window);
      }
      return 0;
    }
    if(message==WM_TIMER){
      POINT cursor{};GetCursorPos(&cursor);RECT bounds{};GetWindowRect(window,&bounds);
      const bool outside=!PtInRect(&bounds,cursor);
      const unsigned held=PressedButtons(),pressed=held&~flyout->buttons;flyout->buttons=held;
      bool dismiss=(outside && pressed) || (GetAsyncKeyState(VK_ESCAPE)&0x8000)
          || (flyout->foreground && flyout->foreground!=GetForegroundWindow());
#ifdef MASON_UPDATE_PROOF
      if(proofInstallation)dismiss=false;
#endif
      if(dismiss){
        DestroyWindow(window);return 0;
      }
      if(Animate(*flyout,GetTickCount64()))Present(window,*flyout);
      return 0;
    }
    if(message==WM_NCDESTROY){
      KillTimer(window,1);if(visible==window)visible=nullptr;
      SetWindowLongPtrW(window,GWLP_USERDATA,0);delete flyout;
    }
  }catch(...){}
  return DefWindowProcW(window,message,wparam,lparam);
}

inline bool Show(Installation installation,POINT anchor) {
  if(visible && IsWindow(visible))DestroyWindow(visible);
  auto flyout=std::make_unique<Flyout>();
  flyout->installation=std::move(installation);
  flyout->palette=ReadPalette(flyout->installation.user);
  flyout->modes=CurrentModes(flyout->installation.user);
  for(unsigned i=0;i<flyout->position.size();i++)flyout->position[i]=flyout->modes.enabled[i]?1.f:0.f;
  flyout->updates=MasonUpdateIndicators::Read();
  GdiplusStartupInput options;
  if(GdiplusStartup(&flyout->graphicsToken,&options,nullptr)!=Ok)return false;
  HWND anchorWindow=WindowFromPoint(anchor);
  flyout->scale=FindDpi(anchorWindow)/96.f;
  flyout->width=static_cast<int>(std::ceil(Width*flyout->scale));
  flyout->height=static_cast<int>(std::ceil(Height*flyout->scale));
  flyout->dc=CreateCompatibleDC(nullptr);
  flyout->bitmap=MasonUpdateIndicators::Bitmap(flyout->width,flyout->height,&flyout->bits);
  if(!flyout->dc || !flyout->bitmap || !flyout->bits)return false;
  flyout->old=SelectObject(flyout->dc,flyout->bitmap);
  HMODULE module=nullptr;GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                                           reinterpret_cast<LPCWSTR>(&Procedure),&module);
  WNDCLASSW cls{};cls.hInstance=module;cls.lpfnWndProc=&Procedure;cls.lpszClassName=ClassName;cls.hCursor=LoadCursorW(nullptr,IDC_ARROW);
  if(!RegisterClassW(&cls) && GetLastError()!=ERROR_CLASS_ALREADY_EXISTS)return false;
  MONITORINFO screen{sizeof(screen)};
  if(!GetMonitorInfoW(MonitorFromPoint(anchor,MONITOR_DEFAULTTONEAREST),&screen))return false;
  const RECT work=screen.rcWork;
  POINT location{
    (std::max)(work.left,(std::min)(anchor.x,work.right-flyout->width)),
    (std::max)(work.top,anchor.y+flyout->height<=work.bottom?anchor.y:(std::min)(anchor.y,work.bottom)-flyout->height)
  };
  flyout->foreground=GetForegroundWindow();
  flyout->buttons=PressedButtons();
  HWND window=CreateWindowExW(WS_EX_LAYERED|WS_EX_TOOLWINDOW|WS_EX_TOPMOST|WS_EX_NOACTIVATE,ClassName,L"麻绳输入法",
      WS_POPUP,location.x,location.y,flyout->width,flyout->height,nullptr,nullptr,module,&flyout);
  if(!window)return false;
  auto* frame=reinterpret_cast<Flyout*>(GetWindowLongPtrW(window,GWLP_USERDATA));
  if(!frame){DestroyWindow(window);return false;}
  if(!Present(window,*frame,&location) || !SetTimer(window,1,25,nullptr)){DestroyWindow(window);return false;}
  visible=window;
#ifdef MASON_UPDATE_PROOF
  if(!proofInstallation)
#endif
    ShowWindow(window,SW_SHOWNOACTIVATE);
  if(frame->updates.application)InterlockedIncrement(&MasonUpdateDiagnostics.menuBadges);
  if(frame->updates.dictionary)InterlockedIncrement(&MasonUpdateDiagnostics.menuBadges);
  MasonUpdateIndicators::Seen(frame->updates);
  return true;
}
inline void CALLBACK OpenPending(HWND,UINT,UINT_PTR id,DWORD) {
  KillTimer(nullptr,id);pending=0;
  try{Show(std::move(scheduledInstall),scheduledPoint);}catch(...){}
}
inline bool Schedule(POINT point) {
  try{
    auto installation=Installed();
    if(!installation)return false;
    scheduledPoint=point;scheduledInstall=std::move(installation);
    if(!pending)pending=SetTimer(nullptr,0,1,&OpenPending);
    return pending!=0;
  }catch(...){return false;}
}
inline bool CursorOnTaskbar(POINT& point) {
#ifdef MASON_UPDATE_PROOF
  if(proofInstallation){point={-16000,-16000};return true;}
#endif
  if(!GetCursorPos(&point))return false;
  for(HWND window=WindowFromPoint(point);window;window=GetParent(window)){
    wchar_t name[96]{};
    if(!GetClassNameW(window,name,96))continue;
    if(wcscmp(name,L"Shell_TrayWnd")==0 || wcscmp(name,L"Shell_SecondaryTrayWnd")==0
        || wcscmp(name,L"NotifyIconOverflowWindow")==0 || wcscmp(name,L"TopLevelWindowForOverflowXamlIsland")==0)return true;
  }
  return false;
}
}
