#define NOMINMAX
#include <windows.h>
#include <msctf.h>
#include <d2d1.h>
#include <fstream>
#include <iterator>
#include <string>
#include <stdexcept>
#include "MasonTestTextStore.h"
#pragma comment(lib,"user32.lib")
#pragma comment(lib,"gdi32.lib")
#pragma comment(lib,"ole32.lib")
#pragma comment(lib,"oleaut32.lib")
#pragma comment(lib,"uuid.lib")

struct UpdateData {DWORD size;LONG popupHooks,langBarHooks,iconBadges,iconRefreshes,menuBadges,menuReads;};
static void Require(bool value,const char* message){if(!value)throw std::runtime_error(message);}
static void Check(HRESULT result,const char* message){if(FAILED(result))throw std::runtime_error(std::string(message)+": "+std::to_string(static_cast<long>(result)));}
static void Pump(unsigned duration){ULONGLONG until=GetTickCount64()+duration;while(GetTickCount64()<until){MSG message{};while(PeekMessageW(&message,nullptr,0,0,PM_REMOVE)){TranslateMessage(&message);DispatchMessageW(&message);}Sleep(10);}}
static std::string Read(const std::wstring& path){
  std::ifstream input(path,std::ios::binary);
  return {std::istreambuf_iterator<char>(input),std::istreambuf_iterator<char>()};
}
static HWND TaskbarMenu(){
  HWND window=nullptr;
  EnumThreadWindows(GetCurrentThreadId(),[](HWND item,LPARAM result)->BOOL{
    wchar_t name[80]{};
    if(!GetClassNameW(item,name,80) || wcscmp(name,L"Mason.TaskbarMenu")!=0)return TRUE;
    *reinterpret_cast<HWND*>(result)=item;return FALSE;
  },reinterpret_cast<LPARAM>(&window));
  return window;
}
static void Click(HWND menu,int row){
  RECT client{};GetClientRect(menu,&client);
  const double scale=client.right/198.0;
  const LPARAM point=MAKELPARAM(static_cast<int>(50*scale),static_cast<int>((24+row*34+(row>=4?8:0))*scale));
  SendMessageW(menu,WM_MOUSEMOVE,0,point);
  SendMessageW(menu,WM_LBUTTONDOWN,MK_LBUTTON,point);
  SendMessageW(menu,WM_LBUTTONUP,0,point);
}
template<class Function> static Function ProofExport(HMODULE module,const char* name){
  auto value=GetProcAddress(module,name);
  if(!value)value=GetProcAddress(module,(std::string("_")+name).c_str());
  return reinterpret_cast<Function>(value);
}

class MenuCapture : public ITfMenu {
public:
  LONG references=1;unsigned entries=0,dots=0;bool app=false,dictionary=false;
  HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid,void** object) override {if(!object)return E_POINTER;*object=nullptr;if(iid==IID_IUnknown || iid==__uuidof(ITfMenu)){*object=this;AddRef();return S_OK;}return E_NOINTERFACE;}
  ULONG STDMETHODCALLTYPE AddRef() override {return InterlockedIncrement(&references);}
  ULONG STDMETHODCALLTYPE Release() override {return InterlockedDecrement(&references);}
  HRESULT STDMETHODCALLTYPE AddMenuItem(UINT id,DWORD,HBITMAP bitmap,HBITMAP,const WCHAR*,ULONG,ITfMenu**) override {++entries;if(bitmap){++dots;if(id==40003)app=true;if(id==40005)dictionary=true;}return S_OK;}
};

int wmain(int argc,wchar_t** args){
  wchar_t executable[MAX_PATH]{};
  GetModuleFileNameW(nullptr,executable,MAX_PATH);
  std::wstring directory=executable;
  directory=directory.substr(0,directory.find_last_of(L'\\')+1);
  auto actions=directory+L"proof-actions.log";
  std::string action;
  if(argc==2 && wcscmp(args[1],L"/settings")==0)action="settings";
  if(argc==2 && wcscmp(args[1],L"/updates")==0)action="updates";
  if(argc==3 && wcscmp(args[1],L"--menu")==0 && wcscmp(args[2],L"mason:dict")==0)action="dictionary";
  if(!action.empty()){
    std::ofstream output(actions,std::ios::app);
    output<<action<<'\n';
    return output?0:1;
  }
  if(argc!=3)return 2;std::wstring root=args[1],report=args[2];int exit=1;std::string error;
  ITfThreadMgrEx* manager=nullptr;ITfDocumentMgr* document=nullptr;ITfContext* context=nullptr;MasonTestTextStore* store=nullptr;
  ITfInputProcessorProfiles* profiles=nullptr;ITfInputProcessorProfileMgr* profileManager=nullptr;TF_INPUTPROCESSORPROFILE previous{};bool previousKnown=false,activated=false;HWND window=nullptr;UpdateData* diagnostic=nullptr;
  CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED);
  try{
    const wchar_t* adapter=sizeof(void*)==8?L"Mason64.dll":L"Mason32.dll";HMODULE module=LoadLibraryW((directory+adapter).c_str());Require(module!=nullptr,"Private update adapter could not be loaded");
    using SetRoot=void(__cdecl*)(const wchar_t*);auto setRoot=reinterpret_cast<SetRoot>(GetProcAddress(module,"MasonProofSetUpdateRoot"));if(!setRoot)setRoot=reinterpret_cast<SetRoot>(GetProcAddress(module,"_MasonProofSetUpdateRoot"));Require(setRoot!=nullptr,"Proof root setter is unavailable");setRoot(root.c_str());
    diagnostic=reinterpret_cast<UpdateData*>(GetProcAddress(module,"MasonUpdateDiagnostics"));Require(diagnostic && diagnostic->size==sizeof(UpdateData),"Update diagnostic ABI mismatch");
    window=CreateWindowExW(WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE,L"STATIC",L"",WS_POPUP,-16000,-16000,300,120,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);Require(window!=nullptr,"Private test window could not be created");
    Check(CoCreateInstance(CLSID_TF_ThreadMgr,nullptr,CLSCTX_INPROC_SERVER,IID_ITfThreadMgrEx,reinterpret_cast<void**>(&manager)),"Thread manager creation failed");TfClientId id=0;Check(manager->ActivateEx(&id,TF_TMAE_NOACTIVATEKEYBOARDLAYOUT),"Private thread activation failed");
    Check(manager->CreateDocumentMgr(&document),"Document creation failed");store=new MasonTestTextStore(window);TfEditCookie cookie=0;Check(document->CreateContext(id,0,static_cast<ITextStoreACP*>(store),&context,&cookie),"Context creation failed");Check(document->Push(context),"Context push failed");Check(manager->SetFocus(document),"Document focus failed");
    Check(CoCreateInstance(CLSID_TF_InputProcessorProfiles,nullptr,CLSCTX_INPROC_SERVER,IID_ITfInputProcessorProfiles,reinterpret_cast<void**>(&profiles)),"Profile reader unavailable");Check(profiles->QueryInterface(IID_ITfInputProcessorProfileMgr,reinterpret_cast<void**>(&profileManager)),"Profile manager unavailable");
    CLSID mason{};CLSIDFromString(L"{A3F4CDED-B1E9-41EE-9CA6-7B4D0DE6CB0A}",&mason);TF_INPUTPROCESSORPROFILE selected{};bool found=false;
    for(LANGID language:{static_cast<LANGID>(0x0804),static_cast<LANGID>(0x0404)}){IEnumTfInputProcessorProfiles* enumeration=nullptr;if(FAILED(profileManager->EnumProfiles(language,&enumeration)))continue;TF_INPUTPROCESSORPROFILE item{};ULONG fetched=0;while(enumeration->Next(1,&item,&fetched)==S_OK && fetched){if(item.dwProfileType==TF_PROFILETYPE_INPUTPROCESSOR && item.clsid==mason){selected=item;found=true;break;}}enumeration->Release();if(found)break;}
    Require(found,"Installed Mason profile was not found");previousKnown=SUCCEEDED(profileManager->GetActiveProfile(GUID_TFCAT_TIP_KEYBOARD,&previous));Check(profileManager->ActivateProfile(selected.dwProfileType,selected.langid,selected.clsid,selected.guidProfile,selected.hkl,0),"Private-thread profile activation failed");activated=true;
    using Factory=HRESULT(WINAPI*)(D2D1_FACTORY_TYPE,REFIID,const D2D1_FACTORY_OPTIONS*,void**);auto create=reinterpret_cast<Factory>(GetProcAddress(module,"D2D1CreateFactory"));ID2D1Factory* factory=nullptr;Check(create(D2D1_FACTORY_TYPE_SINGLE_THREADED,__uuidof(ID2D1Factory),nullptr,reinterpret_cast<void**>(&factory)),"Private factory initialization failed");factory->Release();Pump(650);
    ITfLangBarItemMgr* itemManager=nullptr;Check(manager->QueryInterface(IID_ITfLangBarItemMgr,reinterpret_cast<void**>(&itemManager)),"Language bar manager unavailable");IEnumTfLangBarItems* enumeration=nullptr;Check(itemManager->EnumItems(&enumeration),"Language bar enumeration failed");itemManager->Release();
    ITfLangBarItem* item=nullptr;ULONG fetched=0;ITfLangBarItemButton* button=nullptr;
    while(enumeration->Next(1,&item,&fetched)==S_OK && fetched){TF_LANGBARITEMINFO info{};item->GetInfo(&info);if(info.clsidService==mason)item->QueryInterface(IID_ITfLangBarItemButton,reinterpret_cast<void**>(&button));item->Release();if(button)break;}enumeration->Release();Require(button!=nullptr,"Real Mason language bar item unavailable");
    Require(diagnostic->langBarHooks>0,"Real language bar object did not match the verified layout");HICON icon=nullptr;Check(button->GetIcon(&icon),"Real language bar icon unavailable");Require(icon!=nullptr && diagnostic->iconBadges>0,"Real language bar icon was not badged");DestroyIcon(icon);
    MenuCapture menu;Check(button->InitMenu(&menu),"Real menu initialization failed");Require(menu.app && menu.dictionary && menu.dots==2,"Both real update menu items must have dots");Require(diagnostic->menuReads>0,"Opening the real menu did not mark updates read");
    LONG badges=diagnostic->iconBadges;icon=nullptr;Check(button->GetIcon(&icon),"Read-state icon unavailable");Require(diagnostic->iconBadges==badges,"Read-state icon still received a dot");
    std::wstring status=root+L"\\mason-update-status.ini";WritePrivateProfileStringW(L"updates",L"dictionary_version",L"1.0.7",status.c_str());Pump(1800);badges=diagnostic->iconBadges;icon=nullptr;Check(button->GetIcon(&icon),"Next-version icon unavailable");Require(diagnostic->iconBadges>badges,"A new dictionary version did not restore the icon dot");DestroyIcon(icon);
    auto configure=ProofExport<void(__cdecl*)(const wchar_t*,const wchar_t*)>(module,"MasonProofSetTaskbarMenu");
    auto capture=ProofExport<BOOL(__cdecl*)(const wchar_t*)>(module,"MasonProofCaptureTaskbarMenu");
    Require(configure && capture,"The private flyout verification exports are missing");
    configure(root.c_str(),executable);
    {std::ofstream log(actions,std::ios::trunc);}
    auto appearance=root+L"\\weasel.custom.yaml";
    {std::ofstream theme(appearance);
      theme<<"# rime-mini-ui: light\npatch:\n  style/color_scheme: custom\n"
             "  preset_color_schemes/custom:\n    back_color: 0xf8f3eb\n    candidate_text_color: 0x472e23\n"
             "    hilited_candidate_back_color: 0x896453\n    hilited_candidate_text_color: 0xffffff\n"
             "    border_color: 0xded5c8\n";}
    MenuCapture suppressed;
    Check(button->InitMenu(&suppressed),"Taskbar menu initialization failed");
    Require(suppressed.entries==0,"The native system menu was populated alongside the new flyout");
    Pump(120);HWND menuWindow=TaskbarMenu();
    Require(menuWindow && !IsWindowVisible(menuWindow),"The actual TSF menu callback did not create an isolated flyout");
    const auto command=root+L"\\.mason-modes-command.ini";
    for(int index=0;index<4;index++){
      Click(menuWindow,index);Pump(42);
      Require(TaskbarMenu()==menuWindow,"A mode toggle closed the flyout");
    }
    auto modes=Read(command);
    for(auto name:{"ascii_mode","traditionalization","full_shape","chinese_english"})
      Require(modes.find(std::string(name)+"=1")!=std::string::npos,"A switch failed to write its existing Rime option");
    Click(menuWindow,2);Pump(240);
    Require(TaskbarMenu()==menuWindow && Read(command).find("full_shape=0")!=std::string::npos,"The same switch could not turn off");
    Require(capture((directory+L"menu-light.png").c_str()),"The light flyout could not be rendered");
    Click(menuWindow,4);Pump(80);
    Require(!TaskbarMenu(),"Settings did not close the flyout");
    {std::ofstream theme(appearance);
      theme<<"# rime-mini-ui: dark\npatch:\n  style/color_scheme: custom\n"
             "  preset_color_schemes/custom:\n    back_color: 0x393127\n    candidate_text_color: 0xfef1e8\n"
             "    hilited_candidate_back_color: 0xefb289\n    hilited_candidate_text_color: 0x23140e\n"
             "    border_color: 0x594739\n";}
    for(int row=5;row<=6;row++){
      const POINT anchor{-16000,-16000};
      Check(button->OnClick(TF_LBI_CLK_RIGHT,anchor,nullptr),"Right-click dispatch failed");
      Pump(110);menuWindow=TaskbarMenu();Require(menuWindow!=nullptr,"The actual TSF right-click did not reopen the flyout");
      if(row==5)Require(capture((directory+L"menu-dark.png").c_str()),"The dark flyout could not be rendered");
      Click(menuWindow,row);Pump(100);
      Require(!TaskbarMenu(),"An update action did not close the flyout");
    }
    for(int attempt=0;attempt<15 && Read(actions).find("updates")==std::string::npos;attempt++)Pump(50);
    const auto launched=Read(actions);
    Require(launched.find("settings")!=std::string::npos && launched.find("dictionary")!=std::string::npos
         && launched.find("updates")!=std::string::npos,"An action was not routed to its existing launcher argument");
    button->Release();exit=0;
  }catch(const std::exception& failure){error=failure.what();}
  if(activated && previousKnown)profileManager->ActivateProfile(previous.dwProfileType,previous.langid,previous.clsid,previous.guidProfile,previous.hkl,0);
  if(profileManager)profileManager->Release();if(profiles)profiles->Release();if(document){document->Pop(TF_POPF_ALL);document->Release();}if(context)context->Release();if(store)store->Release();if(manager){manager->Deactivate();manager->Release();}if(window)DestroyWindow(window);
  std::ofstream output(report,std::ios::binary);output<<"{\"status\":\""<<(exit?"failed":"passed")<<"\",\"architecture\":\""<<(sizeof(void*)==8?"x64":"x86")<<"\",\"typing_performed\":false,\"registry_changed\":false,\"taskbar_flyout\":"<<(exit?"false":"true")<<",\"error\":\"";for(char c:error){if(c=='"' || c=='\\')output<<'\\';output<<c;}output<<"\"";if(diagnostic)output<<",\"language_bar_bindings\":"<<diagnostic->langBarHooks<<",\"badged_icons\":"<<diagnostic->iconBadges<<",\"menu_dots\":"<<diagnostic->menuBadges<<",\"read_events\":"<<diagnostic->menuReads;output<<"}\n";
  CoUninitialize();return exit;
}
