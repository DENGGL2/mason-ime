#pragma once
#include <msctf.h>
#include "MasonLangBarUpdates.h"
#include "MasonCloudWorkerStart.h"

struct MasonCloudDiagnosticData {
  DWORD size;
  volatile LONG polls, matched, delivered, badgeLayouts, badgeDraws;
};
extern "C" { MasonCloudDiagnosticData MasonCloudDiagnostics={sizeof(MasonCloudDiagnosticData)}; }

namespace MasonCloudRefresh {
inline thread_local UINT_PTR timer=0;
inline thread_local bool enabled=false;
inline thread_local ULONGLONG flagTime=0;
inline thread_local std::wstring lastRevision;
inline thread_local std::wstring runtimeFile,readyFile;

inline void Paths() {
  if(!runtimeFile.empty())return;
  const auto root=MasonUpdateIndicators::UserRoot();if(root.empty())return;
  runtimeFile=root+L"\\mason-cloud-runtime.ini";
  const auto split=root.find_last_of(L"\\/");
  if(split!=std::wstring::npos)readyFile=root.substr(0,split)+L"\\日志\\云候选\\ready.ini";
}
inline bool Enabled() noexcept {return enabled;}
inline bool MatchingRequest(const std::wstring& file,const std::wstring& revision) {
  HANDLE input=CreateFileW(file.c_str(),GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_WRITE|FILE_SHARE_DELETE,
                          nullptr,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,nullptr);
  if(input==INVALID_HANDLE_VALUE)return false;
  char buffer[4097]{};DWORD count=0;const BOOL read=ReadFile(input,buffer,4096,&count,nullptr);CloseHandle(input);
  if(!read || !count || count>=4096)return false;
  const std::string text(buffer,count);
  auto value=[&text](const char* key)->size_t {
    size_t found=text.find(key);if(found==std::string::npos)return found;
    found=text.find(':',found);if(found==std::string::npos)return found;
    do{++found;}while(found<text.size() && (text[found]==' ' || text[found]=='\r' || text[found]=='\n' || text[found]=='\t'));
    return found;
  };
  const auto cancelled=value("\"cancel\"");
  if(cancelled==std::string::npos || text.compare(cancelled,5,"false")!=0)return false;
  const auto token=value("\"token\"");
  if(token==std::string::npos || token>=text.size() || text[token]!='"')return false;
  const auto end=text.find('"',token+1);
  if(end==std::string::npos || end-token>81 || revision.size()!=end-token-1)return false;
  for(size_t i=0;i<revision.size();++i)if(revision[i]!=static_cast<unsigned char>(text[token+1+i]))return false;
  return true;
}
inline bool ActiveMason() {
  ITfInputProcessorProfileMgr* profiles=nullptr;
  if(FAILED(CoCreateInstance(CLSID_TF_InputProcessorProfiles,nullptr,CLSCTX_INPROC_SERVER,
      __uuidof(ITfInputProcessorProfileMgr),reinterpret_cast<void**>(&profiles))) || !profiles)return false;
  TF_INPUTPROCESSORPROFILE value{};
  const HRESULT result=profiles->GetActiveProfile(GUID_TFCAT_TIP_KEYBOARD,&value);profiles->Release();
  const GUID mason={0xa3f4cded,0xb1e9,0x41ee,{0x9c,0xa6,0x7b,0x4d,0x0d,0xe6,0xcb,0x0a}};
  return SUCCEEDED(result) && value.dwProfileType==TF_PROFILETYPE_INPUTPROCESSOR && value.clsid==mason;
}
inline ITfKeyEventSink* QuerySink(void* button) noexcept {
  MasonLangBarUpdates::WeaselPrefix prefix{};
  if(!MasonLangBarUpdates::Prefix(button,&prefix) || !prefix.textService)return nullptr;
  ITfKeyEventSink* sink=nullptr;
  __try {
    auto* service=reinterpret_cast<IUnknown*>(prefix.textService);
    if(FAILED(service->QueryInterface(__uuidof(ITfKeyEventSink),reinterpret_cast<void**>(&sink))))return nullptr;
    return sink;
  } __except(EXCEPTION_EXECUTE_HANDLER) {return nullptr;}
}
inline ITfKeyEventSink* CurrentSink() {
  ITfKeyEventSink* sink=nullptr;const DWORD thread=GetCurrentThreadId();
  AcquireSRWLockShared(&MasonLangBarUpdates::bindingsLock);
  for(const auto& row:MasonLangBarUpdates::bindings) {
    const auto* item=row.second;
    if(row.first==item->button && item->thread==thread && !item->releasing) {
      sink=QuerySink(item->button);if(sink)break;
    }
  }
  ReleaseSRWLockShared(&MasonLangBarUpdates::bindingsLock);return sink;
}
inline bool FocusOwnerMatches(HWND foreground,HWND focus,HWND view) {
  if(!foreground || !IsWindow(foreground))return false;
  const HWND owner=GetAncestor(foreground,GA_ROOTOWNER);
  const DWORD thread=GetCurrentThreadId();
  auto matches=[owner,thread](HWND window) {
    return window && IsWindow(window) && GetWindowThreadProcessId(window,nullptr)==thread
        && GetAncestor(window,GA_ROOTOWNER)==owner;
  };
  if(matches(focus) || matches(view))return true;
  // HWND-less text controls can expose neither a Win32 focus child nor a
  // context-view HWND. The focused TSF document must still belong to the
  // foreground UI thread; a background document is never refreshed.
  return !focus && !view && GetWindowThreadProcessId(foreground,nullptr)==thread;
}
inline ITfContext* FocusedContext() {
  HWND foreground=GetForegroundWindow(),focus=GetFocus();
  if(!foreground)return nullptr;
  using GetManager=HRESULT(WINAPI*)(ITfThreadMgr**);
  auto get=reinterpret_cast<GetManager>(GetProcAddress(GetModuleHandleW(L"msctf.dll"),"TF_GetThreadMgr"));
  if(!get)return nullptr;
  ITfThreadMgr* manager=nullptr;if(FAILED(get(&manager)) || !manager)return nullptr;
  ITfDocumentMgr* document=nullptr;HRESULT result=manager->GetFocus(&document);manager->Release();
  if(FAILED(result) || !document)return nullptr;
  ITfContext* context=nullptr;result=document->GetTop(&context);document->Release();
  if(FAILED(result) || !context)return nullptr;
  HWND window=nullptr;ITfContextView* view=nullptr;
  if(SUCCEEDED(context->GetActiveView(&view)) && view){view->GetWnd(&window);view->Release();}
  if(FocusOwnerMatches(foreground,focus,window))return context;
  context->Release();return nullptr;
}
inline bool Deliver(ITfKeyEventSink* sink,ITfContext* context) noexcept {
  // This invokes only Mason's own sink. There is no SendInput, application key
  // injection, text-store read, or change to the active/default input method.
  __try {
    BOOL eaten=FALSE;
    const LPARAM down=1|(static_cast<LPARAM>(MapVirtualKeyW(VK_F24,MAPVK_VK_TO_VSC))<<16);
    if(SUCCEEDED(sink->OnTestKeyDown(context,VK_F24,down,&eaten)) && eaten) {
      eaten=FALSE;
      const bool accepted=SUCCEEDED(sink->OnKeyDown(context,VK_F24,down,&eaten)) && eaten!=FALSE;
      const LPARAM up=down|static_cast<LPARAM>(0xC0000000u);
      sink->OnTestKeyUp(context,VK_F24,up,&eaten);
      sink->OnKeyUp(context,VK_F24,up,&eaten);
      return accepted;
    }
  } __except(EXCEPTION_EXECUTE_HANDLER) {}
  return false;
}
inline std::wstring PendingRevision() {
  if(!enabled || readyFile.empty())return L"";
  const auto revision=MasonUpdateIndicators::Ini(readyFile,L"result",L"revision");
  if(revision.empty() || revision==lastRevision)return L"";
  const auto split=runtimeFile.find_last_of(L"\\/");
  if(split==std::wstring::npos || !MatchingRequest(runtimeFile.substr(0,split)+L"\\..\\日志\\云候选\\request.json",revision))return L"";
  if(GetQueueStatus(QS_KEY)&(static_cast<DWORD>(QS_KEY)<<16))return L"";
  return revision;
}
inline bool PollReady(ITfContext* context,const std::wstring& revision) {
  InterlockedIncrement(&MasonCloudDiagnostics.polls);
  if(!context || revision.empty())return false;
  InterlockedIncrement(&MasonCloudDiagnostics.matched);
  if(!ActiveMason())return false;
  auto* sink=CurrentSink();
  if(!sink){MasonLangBarUpdates::FindItems();sink=CurrentSink();}
  if(!sink)return false;
  const bool delivered=Deliver(sink,context);sink->Release();
  if(delivered){lastRevision=revision;InterlockedIncrement(&MasonCloudDiagnostics.delivered);}
  return delivered;
}
inline bool Poll(ITfContext* context) {return PollReady(context,PendingRevision());}
inline void CALLBACK Tick(HWND,UINT,UINT_PTR,DWORD) {
  try {
    Paths();const auto now=GetTickCount64();
    if(now-flagTime>=1000) {
      flagTime=now;
      const bool value=!runtimeFile.empty() && MasonUpdateIndicators::Ini(runtimeFile,L"cloud",L"enabled")==L"1";
      if(value!=enabled) {enabled=value;SetTimer(nullptr,timer,enabled?120:1500,&Tick);}
    }
    if(!enabled || readyFile.empty())return;
    MasonCloudWorkerStart::Schedule();
    // Do not query TSF or COM on idle ticks with no matching cloud response.
    const auto revision=PendingRevision();if(revision.empty())return;
    auto* context=FocusedContext();if(!context)return;
    PollReady(context,revision);context->Release();
  }catch(...) {}
}
inline void InstallOnThread() {
  // Defer all TSF calls until the importing factory has returned.
  if(timer)return;
  try {Paths();enabled=!runtimeFile.empty() && MasonUpdateIndicators::Ini(runtimeFile,L"cloud",L"enabled")==L"1";
    flagTime=GetTickCount64();timer=SetTimer(nullptr,0,enabled?120:1500,&Tick);}catch(...) {}
  MasonCloudWorkerStart::Schedule();
}
}
