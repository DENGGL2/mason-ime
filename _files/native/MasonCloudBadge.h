#pragma once
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <d2d1.h>
#include <dwrite.h>

namespace MasonCloudBadge {
struct Anchor {
  D2D1_POINT_2F origin{};
  DWRITE_TEXT_METRICS metrics{};
  float font=0;
  std::uint64_t word=0;
  bool valid=false;
};
inline void Decorate(IDWriteTextLayout* layout,UINT32 length) {
  if(!layout)return;
  const DWRITE_TEXT_RANGE range{0,length};
  const float size=(std::max)(8.f,(std::min)(12.f,static_cast<IDWriteTextFormat*>(layout)->GetFontSize()*.62f));
  layout->SetFontFamilyName(L"Segoe UI Symbol",range);
  layout->SetFontSize(size,range);
}
inline D2D1_POINT_2F Position(const Anchor& word,D2D1_POINT_2F origin,IDWriteTextLayout* badge) {
  float badgeSize=10.f;badge->GetFontSize(0,&badgeSize);
  const float right=word.origin.x+word.metrics.left+word.metrics.widthIncludingTrailingWhitespace;
  const float gap=origin.x-right;
  if(word.valid && word.font>badgeSize*1.2f && gap>=-2.f && gap<=20.f
      && std::abs(origin.y-word.origin.y)<word.font*1.1f) {
    DWRITE_TEXT_METRICS metrics{};badge->GetMetrics(&metrics);
    return D2D1::Point2F(right+2.f,word.origin.y+word.metrics.top+1.f-metrics.top);
  }
  origin.y-=(std::max)(3.f,(std::min)(5.f,badgeSize*.4f));
  return origin;
}
inline ID2D1PathGeometry* Outline(ID2D1RenderTarget* target,IDWriteTextLayout* layout) {
  struct Fonts {
    IDWriteFontCollection* collection=nullptr;IDWriteFontFamily* family=nullptr;
    IDWriteFont* font=nullptr;IDWriteFontFace* face=nullptr;ID2D1Factory* factory=nullptr;
    ID2D1GeometrySink* sink=nullptr;
    ~Fonts(){if(sink)sink->Release();if(factory)factory->Release();if(face)face->Release();if(font)font->Release();if(family)family->Release();if(collection)collection->Release();}
  } fonts;
  float size=10.f;wchar_t name[64]{};UINT32 family=0;BOOL exists=FALSE;
  DWRITE_FONT_WEIGHT weight=DWRITE_FONT_WEIGHT_NORMAL;DWRITE_FONT_STYLE style=DWRITE_FONT_STYLE_NORMAL;DWRITE_FONT_STRETCH stretch=DWRITE_FONT_STRETCH_NORMAL;
  if(FAILED(layout->GetFontSize(0,&size)) || FAILED(layout->GetFontFamilyName(0,name,64))
      || FAILED(layout->GetFontCollection(0,&fonts.collection)) || !fonts.collection)return nullptr;
  layout->GetFontWeight(0,&weight);layout->GetFontStyle(0,&style);layout->GetFontStretch(0,&stretch);
  if(FAILED(fonts.collection->FindFamilyName(name,&family,&exists)) || !exists
      || FAILED(fonts.collection->GetFontFamily(family,&fonts.family))
      || FAILED(fonts.family->GetFirstMatchingFont(weight,stretch,style,&fonts.font))
      || FAILED(fonts.font->CreateFontFace(&fonts.face)))return nullptr;
  const UINT32 cloud=0x2601;UINT16 glyph=0;
  if(FAILED(fonts.face->GetGlyphIndices(&cloud,1,&glyph)) || !glyph)return nullptr;
  target->GetFactory(&fonts.factory);if(!fonts.factory)return nullptr;
  ID2D1PathGeometry* outline=nullptr;
  if(FAILED(fonts.factory->CreatePathGeometry(&outline)))return nullptr;
  if(FAILED(outline->Open(&fonts.sink))
      || FAILED(fonts.face->GetGlyphRunOutline(size,&glyph,nullptr,nullptr,1,FALSE,FALSE,fonts.sink))
      || FAILED(fonts.sink->Close())) {outline->Release();return nullptr;}
  return outline;
}
inline bool OutlineOrigin(D2D1_POINT_2F& origin,IDWriteTextLayout* layout) {
  DWRITE_LINE_METRICS line{};UINT32 lines=0;float x=0,y=0;DWRITE_HIT_TEST_METRICS hit{};
  if(FAILED(layout->GetLineMetrics(&line,1,&lines)) || !lines)return false;
  layout->HitTestTextPosition(0,FALSE,&x,&y,&hit);
  origin=D2D1::Point2F(origin.x+x,origin.y+y+line.baseline);
  return true;
}
constexpr float StrokeWidth=.85f;
inline void DrawOutline(ID2D1RenderTarget* target,D2D1_POINT_2F origin,ID2D1Brush* brush,ID2D1PathGeometry* shape) {
  D2D1_MATRIX_3X2_F before{};target->GetTransform(&before);
  const auto antialias=target->GetAntialiasMode();target->SetAntialiasMode(D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
  // Use the existing font's exact cloud contour and baseline, without a fill.
  target->SetTransform(D2D1::Matrix3x2F::Translation(origin.x,origin.y)*before);
  target->DrawGeometry(shape,brush,StrokeWidth);
  target->SetTransform(before);
  target->SetAntialiasMode(antialias);
}
}
