// Helpers shared by the shell-facing parts of StartHook.dll.
#pragma once

#include <windows.h>
#include <ole2.h>
#include <wincodec.h>
#include <wrl/client.h>

#include <cstdint>
#include <cwchar>
#include <string>
#include <thread>

namespace shellutil
{
using Microsoft::WRL::ComPtr;

struct ComInit
{
    HRESULT hr;
    explicit ComInit(DWORD flags) : hr(CoInitializeEx(nullptr, flags)) {}
    ~ComInit()
    {
        if (SUCCEEDED(hr))
            CoUninitialize();
    }
};

template <class F>
void RunDetachedSta(F&& work)
{
    std::thread([work = std::forward<F>(work)]() mutable {
        ComInit com(COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE);
        work();
    }).detach();
}

struct CoTaskString
{
    PWSTR value = nullptr;
    ~CoTaskString() { CoTaskMemFree(value); }
    PWSTR* put() { return &value; }
    const wchar_t* get() const { return (value && *value) ? value : nullptr; }
};

inline std::wstring HashName(const wchar_t* text)
{
    uint64_t hash = 14695981039346656037ull;  // FNV-1a, case-insensitive.
    for (const wchar_t* p = text; *p; ++p)
    {
        hash ^= static_cast<uint64_t>(towlower(*p));
        hash *= 1099511628211ull;
    }
    wchar_t buffer[17];
    swprintf_s(buffer, L"%016llx", static_cast<unsigned long long>(hash));
    return buffer;
}

// IShellItemImageFactory returns 32bpp DIBs whose alpha is sometimes premultiplied and sometimes
// straight, depending on the icon source. A straight-alpha pixel can have a colour channel above
// its alpha; a premultiplied one can't.
inline WICBitmapAlphaChannelOption DetectAlphaMode(HBITMAP bitmap)
{
    DIBSECTION dib{};
    if (GetObjectW(bitmap, sizeof(dib), &dib) != sizeof(dib) || !dib.dsBm.bmBits || dib.dsBm.bmBitsPixel != 32)
        return WICBitmapUseAlpha;

    const auto* row = static_cast<const BYTE*>(dib.dsBm.bmBits);
    for (LONG y = 0; y < dib.dsBm.bmHeight; ++y, row += dib.dsBm.bmWidthBytes)
    {
        const BYTE* px = row;
        for (LONG x = 0; x < dib.dsBm.bmWidth; ++x, px += 4)
        {
            const BYTE a = px[3];
            if (px[0] > a || px[1] > a || px[2] > a)
                return WICBitmapUseAlpha;
        }
    }
    return WICBitmapUsePremultipliedAlpha;
}

inline HRESULT SaveBitmapAsPng(IWICImagingFactory* wic, HBITMAP bitmap, const std::wstring& path)
{
    ComPtr<IWICBitmap> source;
    HRESULT hr = wic->CreateBitmapFromHBITMAP(bitmap, nullptr, DetectAlphaMode(bitmap), &source);
    if (FAILED(hr))
        return hr;

    ComPtr<IWICFormatConverter> converter;
    if (FAILED(hr = wic->CreateFormatConverter(&converter)))
        return hr;
    if (FAILED(hr = converter->Initialize(source.Get(), GUID_WICPixelFormat32bppBGRA, WICBitmapDitherTypeNone, nullptr,
                                          0.0, WICBitmapPaletteTypeCustom)))
        return hr;

    // Write to a temp file and rename, so a reader never sees a half-written PNG.
    const std::wstring temp = path + L".tmp";
    {
        ComPtr<IWICStream> stream;
        ComPtr<IWICBitmapEncoder> encoder;
        ComPtr<IWICBitmapFrameEncode> frame;
        if (FAILED(hr = wic->CreateStream(&stream)) ||
            FAILED(hr = stream->InitializeFromFilename(temp.c_str(), GENERIC_WRITE)) ||
            FAILED(hr = wic->CreateEncoder(GUID_ContainerFormatPng, nullptr, &encoder)) ||
            FAILED(hr = encoder->Initialize(stream.Get(), WICBitmapEncoderNoCache)) ||
            FAILED(hr = encoder->CreateNewFrame(&frame, nullptr)) || FAILED(hr = frame->Initialize(nullptr)))
            return hr;

        UINT width = 0, height = 0;
        converter->GetSize(&width, &height);
        WICPixelFormatGUID format = GUID_WICPixelFormat32bppBGRA;
        if (FAILED(hr = frame->SetSize(width, height)) || FAILED(hr = frame->SetPixelFormat(&format)) ||
            FAILED(hr = frame->WriteSource(converter.Get(), nullptr)) || FAILED(hr = frame->Commit()) ||
            FAILED(hr = encoder->Commit()))
            return hr;
    }
    return MoveFileExW(temp.c_str(), path.c_str(), MOVEFILE_REPLACE_EXISTING) ? S_OK
                                                                             : HRESULT_FROM_WIN32(GetLastError());
}

inline bool FileExists(const std::wstring& path)
{
    const DWORD attributes = GetFileAttributesW(path.c_str());
    return attributes != INVALID_FILE_ATTRIBUTES && !(attributes & FILE_ATTRIBUTE_DIRECTORY);
}
}  // namespace shellutil

