#define NOMINMAX
#include <windows.h>
#include <fstream>
#include <string>
#include <stdexcept>

// All windows remain hidden. No application focus or keyboard profile changes.
namespace {
using Match=BOOL(*)(HWND,HWND,HWND);
void Require(bool value,const char* message){if(!value)throw std::runtime_error(message);}
struct OtherThread {HANDLE ready,stop;HWND window=nullptr;};
DWORD WINAPI MakeWindow(void* data){
  auto& state=*static_cast<OtherThread*>(data);
  state.window=CreateWindowExW(0,L"STATIC",L"",WS_POPUP,0,0,20,20,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
  SetEvent(state.ready);WaitForSingleObject(state.stop,10000);
  if(state.window)DestroyWindow(state.window);return 0;
}
}
int wmain(int argc,wchar_t** args){
  if(argc!=3)return 2;
  HWND owner=nullptr,child=nullptr,unrelated=nullptr;HANDLE thread=nullptr;
  OtherThread other{CreateEventW(nullptr,TRUE,FALSE,nullptr),CreateEventW(nullptr,TRUE,FALSE,nullptr)};
  bool passed=false;std::string error;
  try {
    const auto library=LoadLibraryW(args[1]);Require(library!=nullptr,"proof adapter load failed");
    auto match=reinterpret_cast<Match>(GetProcAddress(library,"MasonProofFocusOwnerMatches"));
    if(!match)match=reinterpret_cast<Match>(GetProcAddress(library,"_MasonProofFocusOwnerMatches"));
    Require(match!=nullptr,"focus proof export missing");
    owner=CreateWindowExW(0,L"STATIC",L"",WS_POPUP,0,0,40,40,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
    child=CreateWindowExW(0,L"STATIC",L"",WS_CHILD,0,0,20,20,owner,nullptr,GetModuleHandleW(nullptr),nullptr);
    unrelated=CreateWindowExW(0,L"STATIC",L"",WS_POPUP,0,0,40,40,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
    Require(owner && child && unrelated,"hidden focus fixtures failed");
    Require(match(owner,child,child),"ordinary Win32 focus rejected");
    Require(match(owner,nullptr,child),"TSF view fallback rejected");
    Require(match(owner,nullptr,nullptr),"HWND-less current-thread context rejected");
    Require(!match(owner,unrelated,unrelated),"background document accepted");
    Require(!match(owner,unrelated,nullptr),"unrelated focus accepted");
    Require(!match(nullptr,child,child),"missing foreground accepted");
    thread=CreateThread(nullptr,0,&MakeWindow,&other,0,nullptr);Require(thread!=nullptr,"other thread fixture failed");
    Require(WaitForSingleObject(other.ready,3000)==WAIT_OBJECT_0 && other.window,"other thread window failed");
    Require(!match(other.window,nullptr,nullptr),"HWND-less context on another UI thread accepted");
    Require(!match(other.window,other.window,other.window),"other UI thread context accepted");
    Require(!IsWindowVisible(owner) && !IsWindowVisible(unrelated) && !IsWindowVisible(other.window),"fixture window became visible");
    passed=true;
  }catch(const std::exception& failure){error=failure.what();}
  SetEvent(other.stop);if(thread){WaitForSingleObject(thread,3000);CloseHandle(thread);}
  CloseHandle(other.ready);CloseHandle(other.stop);
  if(child)DestroyWindow(child);if(owner)DestroyWindow(owner);if(unrelated)DestroyWindow(unrelated);
  std::ofstream report(args[2]);report<<"{\"status\":\""<<(passed?"passed":"failed")<<"\",\"win32_focus\":true,\"tsf_view_fallback\":true,\"hwndless_fallback\":true,\"background_rejected\":true,\"other_thread_rejected\":true,\"windows_shown\":false,\"error\":\""<<error<<"\"}";
  return passed?0:1;
}
