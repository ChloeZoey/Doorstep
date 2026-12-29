// Helpers shared by the shell-facing parts of StartHook.dll.
#pragma once

#include <windows.h>
#include <ole2.h>
#include <ShObjIdl.h>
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

struct NoCaseLess
{
    bool operator()(const std::wstring& a, const std::wstring& b) const { return _wcsicmp(a.c_str(), b.c_str()) < 0; }
};

// On another computer. Touching a file there can wait many seconds if it's switched off or the VPN
// is down. GetDriveType itself doesn't go to the network.
inline bool IsRemotePath(const std::wstring& path)
{
    if (path.starts_with(L"\\\\"))
        return !path.starts_with(L"\\\\?\\") && !path.starts_with(L"\\\\.\\");
    return path.size() > 2 && path[1] == L':' && GetDriveTypeW(path.substr(0, 2).append(L"\\").c_str()) == DRIVE_REMOTE;
}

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

// Asked for a bigger icon than a program has, Windows returns the small one in the middle of an
// empty picture with a thin grey frame around it. Its marks: a faint, even line along the edge
// (stronger or weaker with the size), and nothing at all a little further in.
inline bool IsSmallIconInFrame(HBITMAP bitmap)
{
    DIBSECTION dib{};
    if (GetObjectW(bitmap, sizeof(dib), &dib) != sizeof(dib) || !dib.dsBm.bmBits || dib.dsBm.bmBitsPixel != 32)
        return false;
    const LONG size = dib.dsBm.bmWidth;
    if (size != dib.dsBm.bmHeight || size < 48)
        return false;
    const auto alpha = [&](LONG x, LONG y) {
        return static_cast<const BYTE*>(dib.dsBm.bmBits)[y * dib.dsBm.bmWidthBytes + x * 4 + 3];
    };
    // The same faint line all the way round, in the outer two rings of pixels (not the corners).
    const LONG corner = size / 14;
    for (LONG ring = 0; ring < 2; ++ring)
    {
        const BYTE line = alpha(size / 2, ring);
        if (line == 0 || line > 0x60)
            return false;
        const LONG last = size - 1 - ring;
        for (LONG i = corner; i < size - corner; ++i)
        {
            for (const BYTE edge : {alpha(i, ring), alpha(i, last), alpha(ring, i), alpha(last, i)})
            {
                if (edge < line - 8 || edge > line + 8)
                    return false;
            }
        }
    }
    return true;
}

// The item's icon, at most size pixels: smaller if the program has no icon that big.
inline HRESULT GetIconBitmap(IShellItemImageFactory* factory, int size, HBITMAP* bitmap)
{
    HRESULT hr = factory->GetImage(SIZE{size, size}, SIIGBF_ICONONLY, bitmap);
    for (const int smaller : {48, 32})
    {
        if (FAILED(hr) || !*bitmap || size <= smaller || !IsSmallIconInFrame(*bitmap))
            break;
        HBITMAP exact = nullptr;
        if (FAILED(factory->GetImage(SIZE{smaller, smaller}, SIIGBF_ICONONLY, &exact)) || !exact)
            break;
        DeleteObject(*bitmap);
        *bitmap = exact;
    }
    return SUCCEEDED(hr) && !*bitmap ? E_FAIL : hr;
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

