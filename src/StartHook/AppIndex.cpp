// App index: enumerates shell:AppsFolder (the same source the system Start menu uses), extracts
// icons to an on-disk PNG cache, and launches apps.

#include "StartHook.h"

#include <ole2.h>
#include <shellapi.h>  // Excluded by WIN32_LEAN_AND_MEAN.
#include <ShlObj.h>
#include <ShObjIdl.h>
#include <propkey.h>
#include <PowrProf.h>
#include <UserEnv.h>
#include <wincodec.h>
#include <wrl/client.h>

#include <map>
#include <mutex>

#include "ShellCommon.h"

using Microsoft::WRL::ComPtr;
using namespace shellutil;

namespace
{
// The Start menu's own property for a packaged app; not in propkey.h.
constexpr PROPERTYKEY kPackageFullName = {
    {0x9F4C2855, 0x9F79, 0x4B39, {0xA8, 0xD0, 0xE1, 0xD4, 0x2D, 0xE1, 0xD5, 0xF3}}, 21};

// Changes when the app does, so an updated app gets its new icon: the package's full name (it has
// the version in it), or when the program was last written.
std::wstring VersionStamp(IShellItem2* item, const wchar_t* target)
{
    CoTaskString package;
    if (item && SUCCEEDED(item->GetString(kPackageFullName, package.put())) && package.get())
        return HashName(package.get()).substr(8);
    WIN32_FILE_ATTRIBUTE_DATA data{};
    if (target && !IsRemotePath(target) && GetFileAttributesExW(target, GetFileExInfoStandard, &data))
    {
        wchar_t text[9];
        swprintf_s(text, L"%08x", static_cast<unsigned>(data.ftLastWriteTime.dwLowDateTime ^
                                                        data.ftLastWriteTime.dwHighDateTime));
        return text;
    }
    return L"0";
}

void DeleteOlderIcons(const std::wstring& iconDir, const std::wstring& prefix, const std::wstring& current)
{
    WIN32_FIND_DATAW data;
    HANDLE find = FindFirstFileW((iconDir + L"\\" + prefix + L"*.png").c_str(), &data);
    if (find == INVALID_HANDLE_VALUE)
        return;
    do
    {
        const std::wstring path = iconDir + L"\\" + data.cFileName;
        if (_wcsicmp(path.c_str(), current.c_str()) != 0)
            DeleteFileW(path.c_str());
    } while (FindNextFileW(find, &data));
    FindClose(find);
}

std::wstring EnsureIcon(IWICImagingFactory* wic, IShellItem* item, const std::wstring& iconDir,
                        const wchar_t* parsingName, const std::wstring& stamp, int size, bool refresh)
{
    const std::wstring prefix = HashName(parsingName) + L"-" + std::to_wstring(size);
    // The last letter is for the way we make them: a new one makes them all again.
    const std::wstring path = iconDir + L"\\" + prefix + L"-" + stamp + L"b.png";
    if (!refresh && FileExists(path))
        return path;

    ComPtr<IShellItemImageFactory> factory;
    if (FAILED(item->QueryInterface(IID_PPV_ARGS(&factory))))
        return {};
    HBITMAP bitmap = nullptr;
    if (FAILED(GetIconBitmap(factory.Get(), size, &bitmap)))
        return {};
    const HRESULT hr = SaveBitmapAsPng(wic, bitmap, path);
    DeleteObject(bitmap);
    if (FAILED(hr))
        return {};
    DeleteOlderIcons(iconDir, prefix, path);
    return path;
}

HRESULT EnumerateApps(const std::wstring& iconDir, int iconSize, bool refreshIcons, StartAppCallback callback,
                      void* context)
{
    CreateDirectoryW(iconDir.c_str(), nullptr);

    ComPtr<IWICImagingFactory> wic;
    HRESULT hr = CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&wic));
    if (FAILED(hr))
        return hr;

    ComPtr<IShellItem> folder;
    if (FAILED(hr = SHGetKnownFolderItem(FOLDERID_AppsFolder, KF_FLAG_DEFAULT, nullptr, IID_PPV_ARGS(&folder))))
        return hr;
    ComPtr<IEnumShellItems> items;
    if (FAILED(hr = folder->BindToHandler(nullptr, BHID_EnumItems, IID_PPV_ARGS(&items))))
        return hr;

    ComPtr<IShellItem> item;
    while ((hr = items->Next(1, item.ReleaseAndGetAddressOf(), nullptr)) == S_OK)
    {
        CoTaskString name, parsingName, aumid, target;
        if (FAILED(item->GetDisplayName(SIGDN_NORMALDISPLAY, name.put())) ||
            FAILED(item->GetDisplayName(SIGDN_PARENTRELATIVEPARSING, parsingName.put())) || !name.get() ||
            !parsingName.get())
            continue;

        ComPtr<IShellItem2> item2;
        if (SUCCEEDED(item.As(&item2)))
        {
            item2->GetString(PKEY_AppUserModel_ID, aumid.put());
            item2->GetString(PKEY_Link_TargetParsingPath, target.put());
        }

        const std::wstring icon = EnsureIcon(wic.Get(), item.Get(), iconDir, parsingName.get(),
                                             VersionStamp(item2.Get(), target.get()), iconSize, refreshIcons);

        StartAppInfo info{};
        info.name = name.get();
        info.parsingName = parsingName.get();
        info.aumid = aumid.get();
        info.targetPath = target.get();
        info.iconPath = icon.empty() ? nullptr : icon.c_str();
        callback(&info, context);
    }
    // A failure partway is not a short list: the caller keeps the one it has.
    return FAILED(hr) ? hr : S_OK;
}

// Programs we start inherit our environment, which is as old as this process. Take over what has
// changed since, as Explorer does, so a newly installed tool is on the PATH right away.
void RefreshEnvironment()
{
    static std::mutex mutex;
    static std::map<std::wstring, std::wstring, NoCaseLess> last;  // What Windows gave us before.
    std::lock_guard lock(mutex);

    HANDLE token = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY | TOKEN_DUPLICATE, &token))
        return;
    void* block = nullptr;
    const BOOL created = CreateEnvironmentBlock(&block, token, FALSE);
    CloseHandle(token);
    if (!created)
        return;

    std::map<std::wstring, std::wstring, NoCaseLess> now;
    for (const wchar_t* entry = static_cast<const wchar_t*>(block); *entry; entry += wcslen(entry) + 1)
    {
        const wchar_t* equals = wcschr(entry + 1, L'=');  // Names like "=C:" start with one.
        if (equals && *entry != L'=')
            now.emplace(std::wstring(entry, equals), equals + 1);
    }
    DestroyEnvironmentBlock(block);

    for (const auto& [name, value] : now)
    {
        if (const auto old = last.find(name); old == last.end() || old->second != value)
            SetEnvironmentVariableW(name.c_str(), value.c_str());
    }
    for (const auto& [name, value] : last)
    {
        if (!now.contains(name))
            SetEnvironmentVariableW(name.c_str(), nullptr);
    }
    last = std::move(now);
}
}  // namespace

STARTHOOK_API HRESULT __stdcall StartApps_Enumerate(const wchar_t* iconCacheDir, int iconSize, BOOL refreshIcons,
                                                    StartAppCallback callback, void* context)
{
    if (!iconCacheDir || !callback || iconSize <= 0)
        return E_INVALIDARG;

    // Shell folders want an STA; the caller's apartment is unknown, so use a thread of our own.
    HRESULT result = E_FAIL;
    const std::wstring iconDir = iconCacheDir;
    std::thread worker([&] {
        ComInit com(COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE);
        result = FAILED(com.hr) ? com.hr : EnumerateApps(iconDir, iconSize, refreshIcons != FALSE, callback, context);
    });
    worker.join();
    return result;
}

STARTHOOK_API HRESULT __stdcall StartApps_Invoke(const wchar_t* parsingName, const wchar_t* verb)
{
    if (!parsingName || !*parsingName)
        return E_INVALIDARG;

    std::wstring target = std::wstring(L"shell:AppsFolder\\") + parsingName;
    std::wstring verbCopy = verb ? verb : L"";
    RunDetachedSta([target = std::move(target), verbCopy = std::move(verbCopy)] {
        PIDLIST_ABSOLUTE pidl = nullptr;
        if (FAILED(SHParseDisplayName(target.c_str(), nullptr, &pidl, 0, nullptr)))
            return;
        SHELLEXECUTEINFOW info{sizeof(info)};
        info.fMask = SEE_MASK_IDLIST | SEE_MASK_NOASYNC;
        info.lpIDList = pidl;
        info.lpVerb = verbCopy.empty() ? nullptr : verbCopy.c_str();
        info.nShow = SW_SHOWNORMAL;
        RefreshEnvironment();
        ShellExecuteExW(&info);
        CoTaskMemFree(pidl);
    });
    return S_OK;
}

STARTHOOK_API BOOL __stdcall StartPower_CanSleep()
{
    SYSTEM_POWER_CAPABILITIES caps{};
    if (!GetPwrCapabilities(&caps))
        return TRUE;  // Unknown: better a Sleep that does nothing than none on a laptop.
    return caps.SystemS1 || caps.SystemS2 || caps.SystemS3 || caps.AoAc;
}

STARTHOOK_API HRESULT __stdcall StartShell_Execute(const wchar_t* file, const wchar_t* parameters, const wchar_t* verb,
                                                   const wchar_t* directory)
{
    if (!file || !*file)
        return E_INVALIDARG;

    RunDetachedSta([file = std::wstring(file), parameters = std::wstring(parameters ? parameters : L""),
                    verb = std::wstring(verb ? verb : L""), directory = std::wstring(directory ? directory : L"")] {
        RefreshEnvironment();
        SHELLEXECUTEINFOW info{sizeof(info)};
        // Error UI stays on: a mistyped command should say so, like the Run dialog does.
        info.fMask = SEE_MASK_NOASYNC | SEE_MASK_DOENVSUBST;
        // Verbs like "properties" come from the item's context menu, not the registry alone.
        if (!verb.empty())
            info.fMask |= SEE_MASK_INVOKEIDLIST;
        info.lpFile = file.c_str();
        info.lpParameters = parameters.empty() ? nullptr : parameters.c_str();
        info.lpVerb = verb.empty() ? nullptr : verb.c_str();
        info.lpDirectory = directory.empty() ? nullptr : directory.c_str();
        info.nShow = SW_SHOWNORMAL;
        ShellExecuteExW(&info);
    });
    return S_OK;
}

STARTHOOK_API HRESULT __stdcall StartApps_CreateShortcut(const wchar_t* parsingName, const wchar_t* linkPath)
{
    if (!parsingName || !*parsingName || !linkPath || !*linkPath)
        return E_INVALIDARG;

    HRESULT result = E_FAIL;
    const std::wstring target = std::wstring(L"shell:AppsFolder\\") + parsingName;
    const std::wstring path = linkPath;
    std::thread worker([&] {
        ComInit com(COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE);
        if (FAILED(com.hr))
        {
            result = com.hr;
            return;
        }
        PIDLIST_ABSOLUTE pidl = nullptr;
        if (FAILED(result = SHParseDisplayName(target.c_str(), nullptr, &pidl, 0, nullptr)))
            return;
        ComPtr<IShellLinkW> link;
        ComPtr<IPersistFile> file;
        if (SUCCEEDED(result = CoCreateInstance(CLSID_ShellLink, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&link))) &&
            SUCCEEDED(result = link->SetIDList(pidl)) && SUCCEEDED(result = link.As(&file)))
            result = file->Save(path.c_str(), TRUE);
        CoTaskMemFree(pidl);
    });
    worker.join();
    return result;
}

STARTHOOK_API HRESULT __stdcall StartApps_ShowInFolder(const wchar_t* path)
{
    if (!path || !*path)
        return E_INVALIDARG;

    RunDetachedSta([target = std::wstring(path)] {
        PIDLIST_ABSOLUTE pidl = nullptr;
        if (SUCCEEDED(SHParseDisplayName(target.c_str(), nullptr, &pidl, 0, nullptr)))
        {
            SHOpenFolderAndSelectItems(pidl, 0, nullptr, 0);
            CoTaskMemFree(pidl);
        }
    });
    return S_OK;
}
