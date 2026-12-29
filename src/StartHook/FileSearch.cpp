// Files for search and Recommended: Windows Search (the system index, through its OLE DB
// provider), the Recent Items folder, app jump lists, and file icons.

#include "StartHook.h"

#include <ole2.h>
#include <oledb.h>
#include <oledberr.h>
#include <msdasc.h>
#include <ShlObj.h>
#include <ShObjIdl.h>
#include <wrl/implements.h>

#include <algorithm>
#include <string>
#include <unordered_set>
#include <vector>

#include "ShellCommon.h"

using Microsoft::WRL::ComPtr;
using namespace shellutil;

namespace
{
// Defined here rather than linked from oledb.lib/msdasc.
constexpr GUID kDbGuidDefault = {0xc8b521fb, 0x5cf3, 0x11ce, {0xad, 0xe5, 0x00, 0xaa, 0x00, 0x44, 0x77, 0x3d}};
constexpr CLSID kClsidMsdaInitialize = {0x2206cdb0, 0x19c1, 0x11d1, {0x89, 0xe0, 0x00, 0xc0, 0x4f, 0xd7, 0xa8, 0x29}};

std::wstring Lower(std::wstring text)
{
    std::transform(text.begin(), text.end(), text.begin(), [](wchar_t c) { return static_cast<wchar_t>(towlower(c)); });
    return text;
}

LONGLONG ToInteger(const FILETIME& time)
{
    return (static_cast<LONGLONG>(time.dwHighDateTime) << 32) | time.dwLowDateTime;
}

std::wstring FileNameOf(const std::wstring& path)
{
    const size_t slash = path.find_last_of(L"\\/");
    return slash == std::wstring::npos ? path : path.substr(slash + 1);
}

std::wstring ExtensionOf(const std::wstring& path)
{
    const std::wstring name = FileNameOf(path);
    const size_t dot = name.find_last_of(L'.');
    return dot == std::wstring::npos ? std::wstring{} : Lower(name.substr(dot));
}

DWORD Attributes(const std::wstring& path) { return GetFileAttributesW(path.c_str()); }

// "file:C:/Folder/a file.txt" or "file://server/share/a.txt". Nothing in it is escaped.
std::wstring PathFromItemUrl(const wchar_t* url)
{
    if (_wcsnicmp(url, L"file:", 5) != 0)
        return {};
    url += 5;
    if (wcsncmp(url, L"///", 3) == 0)
        url += 3;
    std::wstring path = url;
    std::replace(path.begin(), path.end(), L'/', L'\\');
    return path;
}

// ---------------------------------------------------------------------------------------------
// Windows Search
// ---------------------------------------------------------------------------------------------

// Builds CONTAINS() conditions: every word must prefix-match a word of the file name. Characters
// that have meaning in the query language are dropped. Returns empty if nothing is searchable.
std::wstring BuildNameConditions(const wchar_t* query)
{
    std::wstring conditions;
    std::wstring token;
    auto flush = [&] {
        bool hasWordChar = std::any_of(token.begin(), token.end(), [](wchar_t c) { return iswalnum(c) != 0; });
        if (hasWordChar)
        {
            if (!conditions.empty())
                conditions += L" AND ";
            conditions += L"CONTAINS(System.FileName, '\"" + token + L"*\"')";
        }
        token.clear();
    };
    for (const wchar_t* p = query; *p; ++p)
    {
        const wchar_t c = *p;
        if (iswspace(c))
            flush();
        else if (c == L'\'')
            token += L"''";
        else if (c != L'"' && c != L'*' && c != L'(' && c != L')' && c != L'%' && c != L'[' && c != L']')
            token += c;
    }
    flush();
    return conditions;
}

struct Column
{
    VARIANT value;
    DBSTATUS status;
};

constexpr int kColumnCount = 4;  // Path, name, modified, item type.

HRESULT RunQuery(const std::wstring& sql, StartFileCallback callback, void* context)
{
    ComPtr<IDataInitialize> dataInit;
    HRESULT hr = CoCreateInstance(kClsidMsdaInitialize, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&dataInit));
    if (FAILED(hr))
        return hr;

    ComPtr<IDBInitialize> dbInit;
    wchar_t connection[] = L"Provider=Search.CollatorDSO;Extended Properties=\"Application=Windows\";";
    if (FAILED(hr = dataInit->GetDataSource(nullptr, CLSCTX_INPROC_SERVER, connection, __uuidof(IDBInitialize),
                                            reinterpret_cast<IUnknown**>(dbInit.GetAddressOf()))) ||
        FAILED(hr = dbInit->Initialize()))
        return hr;

    ComPtr<IDBCreateSession> createSession;
    ComPtr<IDBCreateCommand> createCommand;
    ComPtr<ICommandText> command;
    if (FAILED(hr = dbInit.As(&createSession)) ||
        FAILED(hr = createSession->CreateSession(nullptr, __uuidof(IDBCreateCommand),
                                                 reinterpret_cast<IUnknown**>(createCommand.GetAddressOf()))) ||
        FAILED(hr = createCommand->CreateCommand(nullptr, __uuidof(ICommandText),
                                                 reinterpret_cast<IUnknown**>(command.GetAddressOf()))) ||
        FAILED(hr = command->SetCommandText(kDbGuidDefault, sql.c_str())))
        return hr;

    ComPtr<IRowset> rowset;
    if (FAILED(hr = command->Execute(nullptr, __uuidof(IRowset), nullptr, nullptr,
                                     reinterpret_cast<IUnknown**>(rowset.GetAddressOf()))))
        return hr;
    if (!rowset)
        return S_OK;

    DBBINDING bindings[kColumnCount]{};
    for (int i = 0; i < kColumnCount; ++i)
    {
        bindings[i].iOrdinal = static_cast<DBORDINAL>(i + 1);
        bindings[i].obValue = i * sizeof(Column) + offsetof(Column, value);
        bindings[i].obStatus = i * sizeof(Column) + offsetof(Column, status);
        bindings[i].dwPart = DBPART_VALUE | DBPART_STATUS;
        bindings[i].dwMemOwner = DBMEMOWNER_CLIENTOWNED;
        bindings[i].eParamIO = DBPARAMIO_NOTPARAM;
        bindings[i].wType = DBTYPE_VARIANT;
        bindings[i].cbMaxLen = sizeof(VARIANT);
    }

    ComPtr<IAccessor> accessor;
    HACCESSOR handle = 0;
    if (FAILED(hr = rowset.As(&accessor)) ||
        FAILED(hr = accessor->CreateAccessor(DBACCESSOR_ROWDATA, kColumnCount, bindings, 0, &handle, nullptr)))
        return hr;

    Column row[kColumnCount];
    for (;;)
    {
        HROW rows[16];
        HROW* rowsPtr = rows;
        DBCOUNTITEM fetched = 0;
        hr = rowset->GetNextRows(DB_NULL_HCHAPTER, 0, 16, &fetched, &rowsPtr);
        if (FAILED(hr) || fetched == 0)
            break;

        for (DBCOUNTITEM r = 0; r < fetched; ++r)
        {
            for (auto& column : row)
                VariantInit(&column.value);
            if (SUCCEEDED(rowset->GetData(rows[r], handle, row)))
            {
                auto text = [&](int i) -> const wchar_t* {
                    return row[i].status == DBSTATUS_S_OK && row[i].value.vt == VT_BSTR ? row[i].value.bstrVal
                                                                                        : nullptr;
                };
                const std::wstring path = text(0) ? PathFromItemUrl(text(0)) : std::wstring{};
                const wchar_t* name = text(1);
                const wchar_t* type = text(3);

                LONGLONG time = 0;
                if (row[2].status == DBSTATUS_S_OK && row[2].value.vt == VT_DATE)
                {
                    SYSTEMTIME st;
                    FILETIME ft;
                    if (VariantTimeToSystemTime(row[2].value.date, &st) && SystemTimeToFileTime(&st, &ft))
                        time = ToInteger(ft);
                }

                if (!path.empty())
                {
                    const std::wstring fallbackName = FileNameOf(path);
                    StartFileInfo info{path.c_str(), name && *name ? name : fallbackName.c_str(),
                                       type && _wcsicmp(type, L"Directory") == 0, time};
                    callback(&info, context);
                }
            }
            for (auto& column : row)
                VariantClear(&column.value);
        }
        rowset->ReleaseRows(fetched, rows, nullptr, nullptr, nullptr);
        if (hr == DB_S_ENDOFROWSET)
            break;
    }
    accessor->ReleaseAccessor(handle, nullptr);
    return S_OK;
}

// ---------------------------------------------------------------------------------------------
// Recent items
// ---------------------------------------------------------------------------------------------

// attributes: the target's, as they were when the shortcut was made.
std::wstring ResolveShortcut(const std::wstring& lnkPath, DWORD& attributes)
{
    attributes = 0;
    ComPtr<IShellLinkW> link;
    ComPtr<IPersistFile> file;
    if (FAILED(CoCreateInstance(CLSID_ShellLink, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&link))) ||
        FAILED(link.As(&file)) || FAILED(file->Load(lnkPath.c_str(), STGM_READ)))
        return {};
    wchar_t target[MAX_PATH * 2]{};
    // No IShellLink::Resolve: it can search the disk or hit the network for moved targets.
    WIN32_FIND_DATAW data{};
    if (link->GetPath(target, ARRAYSIZE(target), &data, 0) != S_OK)
        return {};
    attributes = data.dwFileAttributes;
    return target;
}

// Describes a file that isn't there, so the shell makes an item for it without looking.
class StandInData : public Microsoft::WRL::RuntimeClass<
                        Microsoft::WRL::RuntimeClassFlags<Microsoft::WRL::ClassicCom>, IFileSystemBindData>
{
public:
    explicit StandInData(DWORD attributes) { data_.dwFileAttributes = attributes; }
    IFACEMETHODIMP SetFindData(const WIN32_FIND_DATAW* data) override
    {
        data_ = *data;
        return S_OK;
    }
    IFACEMETHODIMP GetFindData(WIN32_FIND_DATAW* data) override
    {
        *data = data_;
        return S_OK;
    }

private:
    WIN32_FIND_DATAW data_{};
};

HRESULT StandInBindContext(DWORD attributes, IBindCtx** result)
{
    ComPtr<IBindCtx> context;
    HRESULT hr;
    if (FAILED(hr = CreateBindCtx(0, &context)))
        return hr;
    BIND_OPTS options{sizeof(options), 0, STGM_CREATE, 0};
    const ComPtr<StandInData> data = Microsoft::WRL::Make<StandInData>(attributes);
    if (FAILED(hr = context->SetBindOptions(&options)) ||
        FAILED(hr = context->RegisterObjectParam(const_cast<LPOLESTR>(STR_FILE_SYS_BIND_DATA), data.Get())))
        return hr;
    *result = context.Detach();
    return S_OK;
}

struct Emitter
{
    StartFileCallback callback;
    void* context;
    int remaining;
    std::unordered_set<std::wstring> seen;

    // Returns false once enough items have been emitted. known: the attributes the list itself
    // has for the item, 0 if none.
    bool Emit(const std::wstring& path, LONGLONG time, bool foldersAllowed, DWORD known = 0)
    {
        if (remaining <= 0)
            return false;
        if (path.empty() || !seen.insert(Lower(path)).second)
            return true;
        // Not on another computer: one that's off would hold up every search behind this.
        DWORD attributes = known;
        if (!IsRemotePath(path))
            attributes = Attributes(path);
        else if (attributes == 0 && ExtensionOf(path).empty())
            attributes = FILE_ATTRIBUTE_DIRECTORY;
        if (attributes == INVALID_FILE_ATTRIBUTES)
            return true;
        const bool isFolder = (attributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
        if (isFolder && !foldersAllowed)
            return true;

        const std::wstring name = FileNameOf(path);
        StartFileInfo info{path.c_str(), name.empty() ? path.c_str() : name.c_str(), isFolder, time};
        callback(&info, context);
        return --remaining > 0;
    }
};
}  // namespace

STARTHOOK_API HRESULT __stdcall StartFiles_Search(const wchar_t* query, int maxResults, StartFileCallback callback,
                                                  void* context)
{
    if (!query || !callback || maxResults <= 0)
        return E_INVALIDARG;
    const std::wstring conditions = BuildNameConditions(query);
    if (conditions.empty())
        return S_FALSE;

    ComInit com(COINIT_MULTITHREADED);
    // The path comes from ItemUrl: ItemPathDisplay has folders' localized names in it ("Public
    // Documents", or "Benutzer" for Users), which can't be opened.
    // Start Menu shortcuts are already listed as apps.
    const std::wstring sql = L"SELECT TOP " + std::to_wstring(maxResults) +
                             L" System.ItemUrl, System.ItemNameDisplay, System.DateModified, System.ItemType"
                             L" FROM SystemIndex WHERE SCOPE='file:' AND " +
                             conditions +
                             L" AND NOT System.ItemUrl LIKE '%/Start Menu/%'"
                             L" ORDER BY System.DateModified DESC";
    return RunQuery(sql, callback, context);
}

STARTHOOK_API HRESULT __stdcall StartFiles_Recent(int maxResults, StartFileCallback callback, void* context)
{
    if (!callback || maxResults <= 0)
        return E_INVALIDARG;
    ComInit com(COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE);

    CoTaskString recentDir;
    HRESULT hr = SHGetKnownFolderPath(FOLDERID_Recent, KF_FLAG_DEFAULT, nullptr, recentDir.put());
    if (FAILED(hr))
        return hr;

    struct Entry
    {
        LONGLONG time;
        std::wstring lnk;
    };
    std::vector<Entry> entries;
    WIN32_FIND_DATAW data;
    const std::wstring dir = recentDir.value;
    HANDLE find = FindFirstFileExW((dir + L"\\*.lnk").c_str(), FindExInfoBasic, &data, FindExSearchNameMatch, nullptr,
                                   FIND_FIRST_EX_LARGE_FETCH);
    if (find == INVALID_HANDLE_VALUE)
        return S_OK;
    do
    {
        if (!(data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY))
            entries.push_back({ToInteger(data.ftLastWriteTime), dir + L"\\" + data.cFileName});
    } while (FindNextFileW(find, &data));
    FindClose(find);

    std::sort(entries.begin(), entries.end(), [](const Entry& a, const Entry& b) { return a.time > b.time; });

    Emitter emitter{callback, context, maxResults, {}};
    for (const auto& entry : entries)
    {
        DWORD attributes;
        const std::wstring path = ResolveShortcut(entry.lnk, attributes);
        if (!emitter.Emit(path, entry.time, /*foldersAllowed*/ false, attributes))
            break;
    }
    return S_OK;
}

STARTHOOK_API HRESULT __stdcall StartFiles_JumpList(const wchar_t* appId, int maxResults, StartFileCallback callback,
                                                    void* context)
{
    if (!appId || !*appId || !callback || maxResults <= 0)
        return E_INVALIDARG;
    ComInit com(COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE);

    ComPtr<IApplicationDocumentLists> lists;
    ComPtr<IObjectArray> items;
    HRESULT hr;
    if (FAILED(hr = CoCreateInstance(CLSID_ApplicationDocumentLists, nullptr, CLSCTX_INPROC_SERVER,
                                     IID_PPV_ARGS(&lists))) ||
        FAILED(hr = lists->SetAppID(appId)) ||
        FAILED(hr = lists->GetList(ADLT_RECENT, static_cast<UINT>(maxResults * 2), IID_PPV_ARGS(&items))))
        return hr;

    UINT count = 0;
    items->GetCount(&count);
    Emitter emitter{callback, context, maxResults, {}};
    for (UINT i = 0; i < count; ++i)
    {
        std::wstring path;
        ComPtr<IShellItem> item;
        ComPtr<IShellLinkW> link;
        if (SUCCEEDED(items->GetAt(i, IID_PPV_ARGS(&item))))
        {
            CoTaskString fsPath;
            if (SUCCEEDED(item->GetDisplayName(SIGDN_FILESYSPATH, fsPath.put())) && fsPath.get())
                path = fsPath.value;
        }
        else if (SUCCEEDED(items->GetAt(i, IID_PPV_ARGS(&link))))
        {
            wchar_t target[MAX_PATH * 2]{};
            if (link->GetPath(target, ARRAYSIZE(target), nullptr, 0) == S_OK)
                path = target;
        }
        if (!emitter.Emit(path, 0, /*foldersAllowed*/ true))
            break;
    }
    return S_OK;
}

STARTHOOK_API HRESULT __stdcall StartFiles_GetIcon(const wchar_t* path, const wchar_t* iconDir, int size,
                                                   wchar_t* buffer, int bufferChars)
{
    if (!path || !*path || !iconDir || !buffer || bufferChars <= 0 || size <= 0)
        return E_INVALIDARG;
    buffer[0] = L'\0';

    // Ordinary documents share their extension's icon; these carry their own.
    static const wchar_t* const kOwnIcon[] = {L".exe", L".lnk", L".ico", L".url", L".appref-ms", L".msc", L".cpl",
                                              L".scr", L".dll", L".msi"};
    std::wstring file = path;
    // Standing in for a file on another computer: a made-up local one gives its type's icon without
    // going to the network.
    const bool remote = IsRemotePath(file);
    if (remote)
        file = L"C:\\Doorstep-stand-in" + ExtensionOf(file);
    // A folder has no extension; nearly every file does.
    const DWORD attributes = !remote                      ? Attributes(file)
                             : ExtensionOf(file).empty() ? FILE_ATTRIBUTE_DIRECTORY
                                                         : FILE_ATTRIBUTE_NORMAL;
    std::wstring key;
    if (attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY))
    {
        key = L"dir:" + file;
    }
    else
    {
        const std::wstring extension = ExtensionOf(file);
        const bool own = extension.empty() || std::any_of(std::begin(kOwnIcon), std::end(kOwnIcon), [&](const wchar_t* e) {
                             return extension == e;
                         });
        key = own ? L"file:" + file : L"ext:" + extension;
    }

    const std::wstring png = std::wstring(iconDir) + L"\\f" + HashName(key.c_str()) + L"-" + std::to_wstring(size) + L"b.png";
    if (!FileExists(png))
    {
        ComInit com(COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE);
        CreateDirectoryW(iconDir, nullptr);

        ComPtr<IWICImagingFactory> wic;
        ComPtr<IShellItem> item;
        ComPtr<IShellItemImageFactory> factory;
        ComPtr<IBindCtx> context;
        HRESULT hr;
        if (remote && FAILED(hr = StandInBindContext(attributes, &context)))
            return hr;
        if (FAILED(hr = CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&wic))) ||
            FAILED(hr = SHCreateItemFromParsingName(file.c_str(), context.Get(), IID_PPV_ARGS(&item))) ||
            FAILED(hr = item.As(&factory)))
            return hr;
        HBITMAP bitmap = nullptr;
        if (FAILED(hr = GetIconBitmap(factory.Get(), size, &bitmap)))
            return hr;
        hr = SaveBitmapAsPng(wic.Get(), bitmap, png);
        DeleteObject(bitmap);
        if (FAILED(hr))
            return hr;
    }

    if (png.size() + 1 > static_cast<size_t>(bufferChars))
        return HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER);
    wcscpy_s(buffer, static_cast<size_t>(bufferChars), png.c_str());
    return S_OK;
}
