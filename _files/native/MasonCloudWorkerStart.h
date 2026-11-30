#pragma once
#include <cwctype>
#include <memory>
#include <string>
#include "MasonUpdateIndicators.h"

namespace MasonCloudWorkerStart {
inline volatile LONG queued=0;
inline ULONGLONG checkedAt=0;
inline SRWLOCK checkLock=SRWLOCK_INIT;
inline std::wstring Parent(const std::wstring& value){const auto at=value.find_last_of(L"\\/");return at==std::wstring::npos?L"":value.substr(0,at);}
inline bool File(const std::wstring& value){const auto flags=GetFileAttributesW(value.c_str());return flags!=INVALID_FILE_ATTRIBUTES && !(flags&FILE_ATTRIBUTE_DIRECTORY);}
inline std::wstring Quote(const std::wstring& value) {
  std::wstring text=L"\"";unsigned slashes=0;
  for(wchar_t c:value){if(c==L'\\'){++slashes;continue;}if(c==L'"')text.append(slashes*2+1,L'\\');else text.append(slashes,L'\\');text+=c;slashes=0;}
  text.append(slashes*2,L'\\');return text+L"\"";
}
inline std::wstring Python() {
  wchar_t local[32768]{};if(GetEnvironmentVariableW(L"LOCALAPPDATA",local,32768))
    for(const auto* version:{L"314",L"313",L"312",L"311",L"310"}) {
      const auto path=std::wstring(local)+L"\\Programs\\Python\\Python"+version+L"\\python.exe";if(File(path))return path;
    }
  for(HKEY hive:{HKEY_CURRENT_USER,HKEY_LOCAL_MACHINE})for(REGSAM view:{KEY_WOW64_64KEY,KEY_WOW64_32KEY}) {
    HKEY core=nullptr;if(RegOpenKeyExW(hive,L"SOFTWARE\\Python\\PythonCore",0,KEY_READ|view,&core)!=ERROR_SUCCESS)continue;
    std::wstring result;
    for(DWORD index=0;index<64;++index) {
      wchar_t version[128]{};DWORD length=128;if(RegEnumKeyExW(core,index,version,&length,nullptr,nullptr,nullptr,nullptr)!=ERROR_SUCCESS)break;
      const auto key=std::wstring(version)+L"\\InstallPath";wchar_t path[32768]{};DWORD bytes=sizeof(path);
      if(RegGetValueW(core,key.c_str(),L"ExecutablePath",RRF_RT_REG_SZ,nullptr,path,&bytes)==ERROR_SUCCESS && File(path)){result=path;break;}
      bytes=sizeof(path);
      if(RegGetValueW(core,key.c_str(),nullptr,RRF_RT_REG_SZ,nullptr,path,&bytes)==ERROR_SUCCESS) {
        const auto candidate=std::wstring(path)+L"\\python.exe";if(File(candidate)){result=candidate;break;}
      }
    }
    RegCloseKey(core);if(!result.empty())return result;
  }
  wchar_t search[32768]{};
  const DWORD length=SearchPathW(nullptr,L"python.exe",nullptr,32768,search,nullptr);
  if(length && length<32768 && File(search)) {
    std::wstring lowered=search;for(auto& c:lowered)c=static_cast<wchar_t>(towlower(c));
    // A Windows Store execution alias is not an installed Python runtime.
    if(lowered.find(L"\\microsoft\\windowsapps\\")==std::wstring::npos)return search;
  }
  return L"";
}
inline bool Alive(const std::wstring& user) {
  const auto status=Parent(user)+L"\\日志\\云候选\\worker.ini";
  const auto pidText=MasonUpdateIndicators::Ini(status,L"worker",L"pid");
  const auto startedText=MasonUpdateIndicators::Ini(status,L"worker",L"started");
  if(pidText.empty() || startedText.empty())return false;
  const DWORD pid=static_cast<DWORD>(_wcstoui64(pidText.c_str(),nullptr,10));
  const auto started=_wcstoui64(startedText.c_str(),nullptr,10);if(!pid || !started)return false;
  HANDLE process=OpenProcess(SYNCHRONIZE|PROCESS_QUERY_LIMITED_INFORMATION,FALSE,pid);if(!process)return false;
  FILETIME creation{},exit{},kernel{},cpu{};
  const bool alive=WaitForSingleObject(process,0)==WAIT_TIMEOUT && GetProcessTimes(process,&creation,&exit,&kernel,&cpu)
      && ((static_cast<ULONGLONG>(creation.dwHighDateTime)<<32)|creation.dwLowDateTime)==started;
  CloseHandle(process);return alive;
}
struct Ticket {std::wstring user;};
inline DWORD WINAPI Run(void* value) {
  std::unique_ptr<Ticket> ticket(static_cast<Ticket*>(value));HANDLE mutex=nullptr;bool acquired=false;
  try {
    if(MasonUpdateIndicators::Ini(ticket->user+L"\\mason-cloud-runtime.ini",L"cloud",L"enabled")!=L"1" || Alive(ticket->user)) {
      InterlockedExchange(&queued,0);return 0;
    }
    const auto script=Parent(ticket->user)+L"\\程序\\资源\\scripts\\cloud_controller.py";
    if(!File(script)){InterlockedExchange(&queued,0);return 0;}
    const auto python=Python();if(python.empty()){InterlockedExchange(&queued,0);return 0;}
    ULONGLONG hash=14695981039346656037ULL;for(wchar_t c:ticket->user){hash^=static_cast<unsigned>(towlower(c));hash*=1099511628211ULL;}
    const auto name=L"Local\\MasonCloudStart-"+std::to_wstring(hash);
    mutex=CreateMutexW(nullptr,FALSE,name.c_str());
    const DWORD wait=mutex?WaitForSingleObject(mutex,0):WAIT_FAILED;
    if(wait==WAIT_OBJECT_0 || wait==WAIT_ABANDONED) {
      acquired=true;
      if(!Alive(ticket->user)) {
        auto command=Quote(python)+L" -X utf8 -B "+Quote(script)+L" --ensure --user "+Quote(ticket->user);
        STARTUPINFOW startup{};startup.cb=sizeof(startup);startup.dwFlags=STARTF_USESHOWWINDOW;startup.wShowWindow=SW_HIDE;PROCESS_INFORMATION process{};
        if(CreateProcessW(python.c_str(),command.data(),nullptr,nullptr,FALSE,CREATE_NO_WINDOW,nullptr,nullptr,&startup,&process)) {
          WaitForSingleObject(process.hProcess,8000);CloseHandle(process.hThread);CloseHandle(process.hProcess);
          const auto until=GetTickCount64()+2000;while(!Alive(ticket->user) && GetTickCount64()<until)Sleep(50);
        }
      }
    }
  }catch(...) {}
  if(acquired)ReleaseMutex(mutex);if(mutex)CloseHandle(mutex);InterlockedExchange(&queued,0);return 0;
}
inline void Schedule() {
  const auto now=GetTickCount64();
  AcquireSRWLockExclusive(&checkLock);const bool check=now-checkedAt>=5000;if(check)checkedAt=now;ReleaseSRWLockExclusive(&checkLock);
  if(!check)return;
  const auto user=MasonUpdateIndicators::UserRoot();if(user.empty())return;
  if(InterlockedCompareExchange(&queued,1,0)!=0)return;
  try {
    // Runtime lookup, liveness checks and process creation stay off the input
    // thread, including the first key after application startup.
    auto ticket=std::make_unique<Ticket>();ticket->user=user;
    Ticket* job=ticket.release();
    if(!QueueUserWorkItem(&Run,job,WT_EXECUTEDEFAULT)){delete job;InterlockedExchange(&queued,0);}
  }catch(...) {InterlockedExchange(&queued,0);}
}
}
