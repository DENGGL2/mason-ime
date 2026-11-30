#define NOMINMAX
#include <windows.h>
#include <wincodec.h>
#include <d2d1.h>
#include <dwrite.h>
#include <filesystem>
#include <fstream>
#include <stdexcept>
#include <string>
#include "../MasonCorrectionText.h"
#include "../MasonCloudBadge.h"
#include "../MasonCloudRefresh.h"
#pragma comment(lib,"ole32.lib")
#pragma comment(lib,"user32.lib")
#pragma comment(lib,"gdi32.lib")
#pragma comment(lib,"advapi32.lib")
#pragma comment(lib,"uuid.lib")
#pragma comment(lib,"windowscodecs.lib")

using WriteFactory=HRESULT(WINAPI*)(DWRITE_FACTORY_TYPE,REFIID,IUnknown**);
using D2DFactory=HRESULT(WINAPI*)(D2D1_FACTORY_TYPE,REFIID,const D2D1_FACTORY_OPTIONS*,void**);
static void Check(HRESULT value,const char* message){if(FAILED(value))throw std::runtime_error(message);}
static void Require(bool value,const char* message){if(!value)throw std::runtime_error(message);}
struct Sink : ITfKeyEventSink {
  ULONG refs=1;unsigned tested=0,down=0,up=0;
  HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id,void** out) override{if(!out)return E_POINTER;*out=nullptr;if(id==__uuidof(IUnknown) || id==__uuidof(ITfKeyEventSink)){*out=this;AddRef();return S_OK;}return E_NOINTERFACE;}
  ULONG STDMETHODCALLTYPE AddRef() override{return ++refs;}
  ULONG STDMETHODCALLTYPE Release() override{return --refs;}
  HRESULT STDMETHODCALLTYPE OnSetFocus(BOOL) override{return S_OK;}
  HRESULT STDMETHODCALLTYPE OnTestKeyDown(ITfContext*,WPARAM key,LPARAM,BOOL* eaten) override{Require(key==VK_F24,"Refresh used an application key.");++tested;*eaten=TRUE;return S_OK;}
  HRESULT STDMETHODCALLTYPE OnTestKeyUp(ITfContext*,WPARAM,LPARAM,BOOL* eaten) override{*eaten=TRUE;return S_OK;}
  HRESULT STDMETHODCALLTYPE OnKeyDown(ITfContext*,WPARAM key,LPARAM,BOOL* eaten) override{Require(key==VK_F24,"Wrong private refresh key.");++down;*eaten=TRUE;return S_OK;}
  HRESULT STDMETHODCALLTYPE OnKeyUp(ITfContext*,WPARAM,LPARAM,BOOL* eaten) override{++up;*eaten=TRUE;return S_OK;}
  HRESULT STDMETHODCALLTYPE OnPreservedKey(ITfContext*,REFGUID,BOOL* eaten) override{*eaten=FALSE;return S_OK;}
};
struct Painter {
  IWICImagingFactory* wic=nullptr;IWICBitmap* bitmap=nullptr;
  ID2D1Factory* d2d=nullptr;IDWriteFactory* write=nullptr;ID2D1RenderTarget* target=nullptr;
  IDWriteTextFormat* word=nullptr;IDWriteTextFormat* comment=nullptr;
  ID2D1SolidColorBrush* ink=nullptr;ID2D1SolidColorBrush* line=nullptr;
  Painter(WriteFactory makeWrite,D2DFactory makeD2D,bool dark){
    Check(CoCreateInstance(CLSID_WICImagingFactory,nullptr,CLSCTX_INPROC_SERVER,__uuidof(IWICImagingFactory),reinterpret_cast<void**>(&wic)),"WIC creation failed.");
    Check(wic->CreateBitmap(400,156,GUID_WICPixelFormat32bppPBGRA,WICBitmapCacheOnLoad,&bitmap),"Bitmap creation failed.");
    Check(makeWrite(DWRITE_FACTORY_TYPE_ISOLATED,__uuidof(IDWriteFactory),reinterpret_cast<IUnknown**>(&write)),"DWrite adapter failed.");
    Check(makeD2D(D2D1_FACTORY_TYPE_SINGLE_THREADED,__uuidof(ID2D1Factory),nullptr,reinterpret_cast<void**>(&d2d)),"D2D adapter failed.");
    auto props=D2D1::RenderTargetProperties(D2D1_RENDER_TARGET_TYPE_SOFTWARE,D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM,D2D1_ALPHA_MODE_PREMULTIPLIED));
    Check(d2d->CreateWicBitmapRenderTarget(bitmap,&props,&target),"Native bitmap target failed.");
    Check(write->CreateTextFormat(L"Microsoft YaHei UI",nullptr,DWRITE_FONT_WEIGHT_NORMAL,DWRITE_FONT_STYLE_NORMAL,DWRITE_FONT_STRETCH_NORMAL,20,L"zh-CN",&word),"Word format failed.");
    Check(write->CreateTextFormat(L"Microsoft YaHei UI",nullptr,DWRITE_FONT_WEIGHT_NORMAL,DWRITE_FONT_STYLE_NORMAL,DWRITE_FONT_STRETCH_NORMAL,16,L"zh-CN",&comment),"Comment format failed.");
    Check(target->CreateSolidColorBrush(D2D1::ColorF(dark?0xEDF1FA:0x243047),&ink),"Ink failed.");
    Check(target->CreateSolidColorBrush(D2D1::ColorF(dark?0x555555:0xE0E0E0),&line),"Line failed.");
    target->BeginDraw();target->Clear(D2D1::ColorF(dark?0x333333:0xFFFFFF));
    target->DrawRoundedRectangle(D2D1::RoundedRect(D2D1::RectF(.5f,.5f,399.5f,155.5f),10,10),line,1);
  }
  IDWriteTextLayout* Layout(const wchar_t* text,IDWriteTextFormat* format) {
    IDWriteTextLayout* layout=nullptr;Check(write->CreateTextLayout(text,static_cast<UINT32>(wcslen(text)),format,350,36,&layout),"Layout creation failed.");return layout;
  }
  void Row(const wchar_t* text,float y,bool direct){
    auto* layout=Layout(text,word);DWRITE_TEXT_METRICS metrics{};Check(layout->GetMetrics(&metrics),"Word metrics failed.");
    if(direct)target->DrawText(text,static_cast<UINT32>(wcslen(text)),word,D2D1::RectF(16,y,380,y+36),ink);
    else target->DrawTextLayout(D2D1::Point2F(16,y),layout,ink);
    auto* badge=Layout(L"\u2601\u2062",comment);float size=0;Check(badge->GetFontSize(0,&size),"Cloud size failed.");
    Require(size>=8 && size<=12,"Cloud glyph was not reduced.");
    wchar_t family[64]{};Check(badge->GetFontFamilyName(0,family,64),"Cloud family failed.");
    Require(wcscmp(family,L"Segoe UI Symbol")==0,"Cloud became a large colour emoji.");
    MasonCloudBadge::Anchor anchor;anchor.origin=D2D1::Point2F(16,y);anchor.metrics=metrics;anchor.font=20;anchor.valid=true;
    const auto position=MasonCloudBadge::Position(anchor,D2D1::Point2F(18+metrics.widthIncludingTrailingWhitespace,y+5),badge);
    Require(std::abs(position.x-(18+metrics.widthIncludingTrailingWhitespace))<.1f,"Cloud spacing changed.");
    Require(position.y<=y+2,"Cloud was not placed at the upper right.");
    if(direct)target->DrawText(L"\u2601\u2062",2,comment,D2D1::RectF(18+metrics.widthIncludingTrailingWhitespace,y+5,380,y+36),ink);
    else target->DrawTextLayout(D2D1::Point2F(18+metrics.widthIncludingTrailingWhitespace,y+5),badge,ink);
    badge->Release();layout->Release();
  }
  void Save(const std::wstring& path){
    Check(target->EndDraw(),"Offscreen draw failed.");
    IWICStream* stream=nullptr;IWICBitmapEncoder* encoder=nullptr;IWICBitmapFrameEncode* frame=nullptr;
    Check(wic->CreateStream(&stream),"Stream failed.");Check(stream->InitializeFromFilename(path.c_str(),GENERIC_WRITE),"Image path failed.");
    Check(wic->CreateEncoder(GUID_ContainerFormatPng,nullptr,&encoder),"PNG encoder failed.");Check(encoder->Initialize(stream,WICBitmapEncoderNoCache),"PNG init failed.");
    Check(encoder->CreateNewFrame(&frame,nullptr),"PNG frame failed.");Check(frame->Initialize(nullptr),"Frame init failed.");Check(frame->SetSize(400,156),"Frame dimensions failed.");
    WICPixelFormatGUID format=GUID_WICPixelFormat32bppBGRA;Check(frame->SetPixelFormat(&format),"Frame format failed.");Check(frame->WriteSource(bitmap,nullptr),"PNG pixels failed.");Check(frame->Commit(),"Frame commit failed.");Check(encoder->Commit(),"PNG commit failed.");
    frame->Release();encoder->Release();stream->Release();
  }
  ~Painter(){if(ink)ink->Release();if(line)line->Release();if(comment)comment->Release();if(word)word->Release();if(target)target->Release();if(write)write->Release();if(d2d)d2d->Release();if(bitmap)bitmap->Release();if(wic)wic->Release();}
};
int wmain(int argc,wchar_t** argv){
  if(argc!=4)return 2;std::string error;bool passed=false;
  const auto directory=std::filesystem::path(argv[3]);
  CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED);
  try{
    auto marked=MasonCorrectionText::Parse(L"\u2601\u2062",2);Require(marked.cloudBadge && marked.text[1]==0x200B,"Cloud marker was not isolated.");
    Require(!MasonCorrectionText::Parse(L"\u2601",1).cloudBadge,"A normal cloud emoji was mistaken for a marker.");
    auto red=MasonCorrectionText::Parse(L"nigap\u2063suwo",10);Require(red.errors.size()==1 && !red.cloudBadge,"Red correction changed.");
    Sink fake;MasonLangBarUpdates::WeaselPrefix prefix{};prefix.textService=static_cast<ITfKeyEventSink*>(&fake);
    auto* sink=MasonCloudRefresh::QuerySink(&prefix);Require(sink!=nullptr,"Private text-service prefix failed.");
    MasonCloudRefresh::Deliver(sink,nullptr);sink->Release();Require(fake.tested==1 && fake.down==1 && fake.up==1 && fake.refs==1,"Private refresh lifecycle failed.");
    const auto requestPath=directory/"request-test.json";
    {std::ofstream request(requestPath);request<<"{\"token\":\"current-1\",\"cancel\":false}";}
    Require(MasonCloudRefresh::MatchingRequest(requestPath.wstring(),L"current-1"),"A current request was rejected.");
    Require(!MasonCloudRefresh::MatchingRequest(requestPath.wstring(),L"old-1"),"A stale request passed the refresh gate.");
    {std::ofstream request(requestPath);request<<"{\"token\":\"current-1\",\"cancel\":true}";}
    Require(!MasonCloudRefresh::MatchingRequest(requestPath.wstring(),L"current-1"),"A committed/cancelled request triggered refresh.");
    HMODULE adapter=LoadLibraryW(argv[1]);Require(adapter!=nullptr,"Adapter DLL failed.");
    auto makeWrite=reinterpret_cast<WriteFactory>(GetProcAddress(adapter,"DWriteCreateFactory"));
    auto makeD2D=reinterpret_cast<D2DFactory>(GetProcAddress(adapter,"D2D1CreateFactory"));
    auto setRoot=reinterpret_cast<void(*)(const wchar_t*)>(GetProcAddress(adapter,"MasonProofSetUpdateRoot"));
    if(!setRoot)setRoot=reinterpret_cast<void(*)(const wchar_t*)>(GetProcAddress(adapter,"_MasonProofSetUpdateRoot"));
    Require(makeWrite && makeD2D && setRoot,"Proof exports failed.");setRoot(argv[2]);
    for(bool dark:{false,true}){Painter paint(makeWrite,makeD2D,dark);auto* preedit=paint.Layout(L"ni hao shi jie",paint.comment);paint.target->DrawTextLayout(D2D1::Point2F(16,10),preedit,paint.ink);preedit->Release();paint.Row(L"你好世界",46,false);paint.Row(L"测试云候选",94,true);paint.Save((directory/(dark?"cloud-dark.png":"cloud-light.png")).wstring());}
    passed=true;
  }catch(const std::exception& value){error=value.what();}
  std::ofstream report(directory/"result.json");report<<"{\"status\":\""<<(passed?"passed":"failed")<<"\",\"window_shown\":false,\"private_refresh\":true,\"error\":\""<<error<<"\"}";
  CoUninitialize();return passed?0:1;
}
