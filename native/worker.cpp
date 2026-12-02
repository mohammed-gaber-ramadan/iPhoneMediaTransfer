// Public Windows SDK WPD adapter. No private Apple interfaces or device writes.
#include <windows.h>
#include <PortableDeviceApi.h>
#include <PortableDeviceTypes.h>
#include <PortableDevice.h>
#include <propvarutil.h>
#include <wrl/client.h>
#include <iostream>
#include <iomanip>
#include <sstream>
#include <optional>
#include <functional>
#include <unordered_set>
#include <cwctype>
#include <vector>
#include "stream_core.hpp"
using Microsoft::WRL::ComPtr;

struct HrError { HRESULT hr; const char* stage; };
void check(HRESULT hr, const char* stage) { if (FAILED(hr)) throw HrError{hr, stage}; }
std::string utf8(const std::wstring& s) {
    if (s.empty()) return {};
    int n = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, s.data(), static_cast<int>(s.size()), nullptr, 0, nullptr, nullptr);
    if (!n) throw HrError{HRESULT_FROM_WIN32(GetLastError()), "Unicode"};
    std::string result(n, '\0');
    WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, s.data(), static_cast<int>(s.size()), result.data(), n, nullptr, nullptr);
    return result;
}
std::string q(const std::wstring& s) { return imt::json_quote(utf8(s)); }
std::string qguid(const GUID& value) {
    wchar_t text[40]{};
    if (!StringFromGUID2(value, text, static_cast<int>(std::size(text)))) return "null";
    return q(text);
}
std::wstring string_value(IPortableDeviceValues* v, REFPROPERTYKEY key) {
    PWSTR p = nullptr;
    auto hr = v->GetStringValue(key, &p);
    std::wstring result = SUCCEEDED(hr) && p ? p : L"";
    CoTaskMemFree(p); return result;
}
std::optional<ULONGLONG> u64(IPortableDeviceValues* v, REFPROPERTYKEY key) {
    ULONGLONG n; if (SUCCEEDED(v->GetUnsignedLargeIntegerValue(key, &n))) return n;
    return {};
}
std::optional<DWORD> u32(IPortableDeviceValues* v, REFPROPERTYKEY key) {
    DWORD n; if (SUCCEEDED(v->GetUnsignedIntegerValue(key, &n))) return n;
    return {};
}
template<class T> std::string number(const std::optional<T>& n) { return n ? std::to_string(*n) : "null"; }
std::string date_value(IPortableDeviceValues* v, REFPROPERTYKEY key) {
    PROPVARIANT p; PropVariantInit(&p);
    std::string result = "null";
    if (SUCCEEDED(v->GetValue(key, &p)) && p.vt == VT_DATE) {
        SYSTEMTIME s{};
        if (VariantTimeToSystemTime(p.date, &s)) {
            char text[64];
            snprintf(text, sizeof(text), "%04u-%02u-%02uT%02u:%02u:%02u.%03u",
                s.wYear, s.wMonth, s.wDay, s.wHour, s.wMinute, s.wSecond, s.wMilliseconds);
            result = imt::json_quote(text); // No fabricated timezone.
        }
    }
    PropVariantClear(&p); return result;
}
std::string references_value(IPortableDeviceValues* v) {
    ComPtr<IPortableDevicePropVariantCollection> references;
    if (FAILED(v->GetIPortableDevicePropVariantCollectionValue(WPD_OBJECT_REFERENCES, &references)) || !references) return "[]";
    DWORD count = 0;
    if (FAILED(references->GetCount(&count)) || count > 100000) return "[]";
    std::string result = "[";
    for (DWORD i = 0; i < count; ++i) {
        PROPVARIANT item; PropVariantInit(&item);
        if (SUCCEEDED(references->GetAt(i, &item)) && item.vt == VT_LPWSTR && item.pwszVal) {
            if (result.size() > 1) result += ",";
            result += q(item.pwszVal);
        }
        PropVariantClear(&item);
    }
    return result + "]";
}
std::string property_keys(IPortableDeviceProperties* properties, const std::wstring& id) {
    ComPtr<IPortableDeviceKeyCollection> keys;
    if (FAILED(properties->GetSupportedProperties(id.c_str(), &keys)) || !keys) return "[]";
    DWORD count = 0;
    if (FAILED(keys->GetCount(&count)) || count > 100000) return "[]";
    std::string result = "[";
    for (DWORD i = 0; i < count; ++i) {
        PROPERTYKEY key{};
        if (SUCCEEDED(keys->GetAt(i, &key))) {
            if (result.size() > 1) result += ",";
            result += "{\"format\":" + qguid(key.fmtid) + ",\"pid\":" + std::to_string(key.pid) + "}";
        }
    }
    return result + "]";
}

void write_stdout(const unsigned char* buffer, std::uint32_t length) {
    auto output = GetStdHandle(STD_OUTPUT_HANDLE);
    DWORD offset = 0;
    while (offset < length) {
        DWORD written = 0;
        if (!WriteFile(output, buffer + offset, length - offset, &written, nullptr))
            throw HrError{HRESULT_FROM_WIN32(GetLastError()), "PipeWrite"};
        if (!written) throw std::runtime_error("PipeClosed");
        offset += written;
    }
}

struct Asset {
    std::wstring id, puid, path, name, parentId;
    std::optional<ULONGLONG> size, duration;
    std::optional<DWORD> width, height;
    std::string created, modified, kind;
    GUID contentType{};
    bool container = false;
    std::string json(const std::wstring& device, const std::wstring& deviceName) const {
        return "{\"deviceId\":" + q(device) + ",\"deviceName\":" + q(deviceName) +
            ",\"objectId\":" + q(id) + ",\"persistentId\":" + q(puid) +
            ",\"sourcePath\":" + q(path) + ",\"fileName\":" + q(name) +
            ",\"size\":" + number(size) + ",\"created\":" + created +
            ",\"modified\":" + modified + ",\"kind\":" + imt::json_quote(kind) +
            ",\"durationMs\":" + number(duration) + ",\"width\":" + number(width) +
            ",\"height\":" + number(height) + "}";
    }
};

class Session {
    ComPtr<IPortableDevice> device;
    ComPtr<IPortableDeviceContent> content;
    ComPtr<IPortableDeviceProperties> properties;
public:
    explicit Session(const wchar_t* id) {
        ComPtr<IPortableDeviceValues> client;
        check(CoCreateInstance(CLSID_PortableDeviceValues, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&client)), "CreateClient");
        check(client->SetStringValue(WPD_CLIENT_NAME, L"iPhone Media Transfer USB Probe"), "ClientName");
        check(client->SetUnsignedIntegerValue(WPD_CLIENT_MAJOR_VERSION, 0), "ClientVersion");
        check(client->SetUnsignedIntegerValue(WPD_CLIENT_MINOR_VERSION, 1), "ClientVersion");
        check(client->SetUnsignedIntegerValue(WPD_CLIENT_DESIRED_ACCESS, GENERIC_READ), "ReadOnly");
        check(client->SetUnsignedIntegerValue(WPD_CLIENT_SECURITY_QUALITY_OF_SERVICE, SECURITY_IMPERSONATION), "ClientSecurity");
        check(CoCreateInstance(CLSID_PortableDeviceFTM, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&device)), "CreateDevice");
        check(device->Open(id, client.Get()), "OpenDevice");
        check(device->Content(&content), "Content");
        check(content->Properties(&properties), "Properties");
    }
    ~Session() { if (device) device->Close(); }
    Asset get(const std::wstring& id, const std::wstring& parent) {
        ComPtr<IPortableDeviceValues> values;
        check(properties->GetValues(id.c_str(), nullptr, &values), "GetValues");
        Asset a;
        a.id = id;
        a.parentId = string_value(values.Get(), WPD_OBJECT_PARENT_ID);
        a.puid = string_value(values.Get(), WPD_OBJECT_PERSISTENT_UNIQUE_ID);
        a.name = string_value(values.Get(), WPD_OBJECT_ORIGINAL_FILE_NAME);
        if (a.name.empty()) a.name = string_value(values.Get(), WPD_OBJECT_NAME);
        if (a.name.empty()) a.name = id;
        if (a.name.find(L'/') != std::wstring::npos || a.name.find(L'\\') != std::wstring::npos)
            throw std::runtime_error("AmbiguousSourcePath");
        a.path = parent.empty() ? a.name : parent + L"/" + a.name;
        a.size = u64(values.Get(), WPD_OBJECT_SIZE);
        a.created = date_value(values.Get(), WPD_OBJECT_DATE_CREATED);
        a.modified = date_value(values.Get(), WPD_OBJECT_DATE_MODIFIED);
        a.duration = u64(values.Get(), WPD_MEDIA_DURATION);
        a.width = u32(values.Get(), WPD_MEDIA_WIDTH);
        a.height = u32(values.Get(), WPD_MEDIA_HEIGHT);
        auto hr = values->GetGuidValue(WPD_OBJECT_CONTENT_TYPE, &a.contentType);
        a.container = SUCCEEDED(hr) && (a.contentType == WPD_CONTENT_TYPE_FOLDER || a.contentType == WPD_CONTENT_TYPE_FUNCTIONAL_OBJECT);
        auto dot = a.name.find_last_of(L'.');
        auto ext = dot == std::wstring::npos ? L"" : a.name.substr(dot);
        std::transform(ext.begin(), ext.end(), ext.begin(), [](wchar_t ch) { return static_cast<wchar_t>(std::towlower(ch)); });
        if (a.contentType == WPD_CONTENT_TYPE_IMAGE || ext == L".jpg" || ext == L".jpeg" || ext == L".heic" || ext == L".heif" || ext == L".png" || ext == L".dng") a.kind = "Photo";
        else if (a.contentType == WPD_CONTENT_TYPE_VIDEO || ext == L".mov" || ext == L".mp4" || ext == L".m4v") a.kind = "Video";
        return a;
    }
    void walk(const std::function<void(const Asset&)>& visit) {
        std::vector<std::pair<std::wstring, std::wstring>> pending{{WPD_DEVICE_OBJECT_ID, L""}};
        std::unordered_set<std::wstring> seen;
        while (!pending.empty()) {
            auto [parentId, parentPath] = std::move(pending.back()); pending.pop_back();
            if (!seen.insert(parentId).second) continue;
            if (seen.size() > 2000000) throw std::runtime_error("CatalogSafetyLimit");
            ComPtr<IEnumPortableDeviceObjectIDs> ids;
            check(content->EnumObjects(0, parentId.c_str(), nullptr, &ids), "EnumObjects");
            for (;;) {
                PWSTR raw = nullptr; DWORD fetched = 0;
                auto hr = ids->Next(1, &raw, &fetched);
                std::wstring child = raw ? raw : L""; CoTaskMemFree(raw);
                check(hr, "NextObject");
                if (!fetched) break;
                auto a = get(child, parentPath);
                if (a.container) pending.emplace_back(child, a.path);
                else if (!a.kind.empty()) visit(a);
            }
        }
    }
    // This diagnostic reads only public WPD metadata. It intentionally makes no
    // claim that folders or references represent iOS Photos albums.
    void probe() {
        ComPtr<IPortableDeviceCapabilities> capabilities;
        if (SUCCEEDED(device->Capabilities(&capabilities)) && capabilities) {
            ComPtr<IPortableDevicePropVariantCollection> categories;
            if (SUCCEEDED(capabilities->GetFunctionalCategories(&categories)) && categories) {
                DWORD count = 0;
                if (SUCCEEDED(categories->GetCount(&count)) && count <= 100000) {
                    for (DWORD i = 0; i < count; ++i) {
                        PROPVARIANT value; PropVariantInit(&value);
                        if (SUCCEEDED(categories->GetAt(i, &value)) && value.vt == VT_CLSID && value.puuid) {
                            ComPtr<IPortableDevicePropVariantCollection> objects;
                            std::string ids = "[]";
                            if (SUCCEEDED(capabilities->GetFunctionalObjects(*value.puuid, &objects)) && objects) {
                                DWORD objectCount = 0;
                                if (SUCCEEDED(objects->GetCount(&objectCount)) && objectCount <= 100000) {
                                    ids = "[";
                                    for (DWORD j = 0; j < objectCount; ++j) {
                                        PROPVARIANT object; PropVariantInit(&object);
                                        if (SUCCEEDED(objects->GetAt(j, &object)) && object.vt == VT_LPWSTR && object.pwszVal) {
                                            if (ids.size() > 1) ids += ",";
                                            ids += q(object.pwszVal);
                                        }
                                        PropVariantClear(&object);
                                    }
                                    ids += "]";
                                }
                            }
                            std::cout << "{\"record\":\"functionalCategory\",\"category\":" << qguid(*value.puuid)
                                << ",\"objectIds\":" << ids << "}\n";
                        }
                        PropVariantClear(&value);
                    }
                }
            }
        }
        std::vector<std::wstring> pending{WPD_DEVICE_OBJECT_ID};
        std::unordered_set<std::wstring> seen;
        while (!pending.empty()) {
            auto id = std::move(pending.back()); pending.pop_back();
            if (!seen.insert(id).second) continue;
            if (seen.size() > 2000000) throw std::runtime_error("CatalogSafetyLimit");
            ComPtr<IPortableDeviceValues> values;
            check(properties->GetValues(id.c_str(), nullptr, &values), "ProbeGetValues");
            GUID contentType{}; GUID category{};
            bool hasType = SUCCEEDED(values->GetGuidValue(WPD_OBJECT_CONTENT_TYPE, &contentType));
            bool hasCategory = SUCCEEDED(values->GetGuidValue(WPD_FUNCTIONAL_OBJECT_CATEGORY, &category));
            std::cout << "{\"record\":\"object\",\"objectId\":" << q(id)
                << ",\"parentId\":" << q(string_value(values.Get(), WPD_OBJECT_PARENT_ID))
                << ",\"name\":" << q(string_value(values.Get(), WPD_OBJECT_NAME))
                << ",\"originalFileName\":" << q(string_value(values.Get(), WPD_OBJECT_ORIGINAL_FILE_NAME))
                << ",\"persistentUniqueId\":" << q(string_value(values.Get(), WPD_OBJECT_PERSISTENT_UNIQUE_ID))
                << ",\"contentType\":" << (hasType ? qguid(contentType) : "null")
                << ",\"functionalCategory\":" << (hasCategory ? qguid(category) : "null")
                << ",\"keywords\":" << q(string_value(values.Get(), WPD_OBJECT_KEYWORDS))
                << ",\"references\":" << references_value(values.Get())
                << ",\"supportedProperties\":" << property_keys(properties.Get(), id) << "}\n";
            std::cout.flush();
            ComPtr<IEnumPortableDeviceObjectIDs> children;
            check(content->EnumObjects(0, id.c_str(), nullptr, &children), "ProbeEnumObjects");
            for (;;) {
                PWSTR raw = nullptr; DWORD fetched = 0;
                auto hr = children->Next(1, &raw, &fetched);
                std::wstring child = raw ? raw : L""; CoTaskMemFree(raw);
                check(hr, "ProbeNextObject");
                if (!fetched) break;
                pending.push_back(std::move(child));
            }
        }
    }
    Asset resolve(const std::wstring& puid, const std::wstring& path, bool allowPathScan = true) {
        if (!puid.empty()) {
            ComPtr<IPortableDevicePropVariantCollection> from, to;
            check(CoCreateInstance(CLSID_PortableDevicePropVariantCollection, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&from)), "PuidCollection");
            PROPVARIANT pv; PropVariantInit(&pv);
            check(InitPropVariantFromString(puid.c_str(), &pv), "PuidValue");
            auto hr = from->Add(&pv); PropVariantClear(&pv); check(hr, "PuidAdd");
            auto resolveHr = content->GetObjectIDsFromPersistentUniqueIDs(from.Get(), &to);
            if (SUCCEEDED(resolveHr) && to) {
                PropVariantInit(&pv);
                auto valueHr = to->GetAt(0, &pv);
                std::wstring id = SUCCEEDED(valueHr) && pv.vt == VT_LPWSTR && pv.pwszVal ? pv.pwszVal : L"";
                PropVariantClear(&pv);
                if (!id.empty()) {
                    auto a = get(id, L"");
                    if (a.puid != puid) throw std::runtime_error("IdentityChanged");
                    a.path = path; return a;
                }
            }
            // Some drivers expose PUIDs but cannot translate them. A fresh exact-path
            // lookup is acceptable only if the same PUID and metadata still match.
        }
        if (!allowPathScan) throw std::runtime_error("MediaUnavailable");
        std::optional<Asset> match;
        walk([&](const Asset& a) { if (a.path == path) {
            if (match) throw std::runtime_error("AmbiguousSourcePath"); match = a;
        }});
        if (!match) throw std::runtime_error("MediaUnavailable");
        if (!puid.empty() && match->puid != puid) throw std::runtime_error("IdentityChanged");
        return *match;
    }
    void thumbnail(const std::wstring& deviceId, const std::wstring& deviceName,
                   const std::wstring& objectId, const std::wstring& puid, const std::wstring& sourcePath) {
        // Object IDs can change between sessions. Validate the fast scan hint and
        // avoid walking the entire catalog just to hover or browse a row.
        Asset a;
        try { a = get(objectId, L""); }
        catch (const HrError&) {
            if (puid.empty()) throw;
            a = resolve(puid, sourcePath, false);
        }
        if (a.puid != puid) {
            if (puid.empty()) throw std::runtime_error("IdentityChanged");
            a = resolve(puid, sourcePath, false);
        }
        if (puid.empty()) {
            auto parent = a.parentId;
            std::wstring path = a.name;
            unsigned depth = 0;
            while (parent != WPD_DEVICE_OBJECT_ID) {
                if (parent.empty() || ++depth > 64) throw std::runtime_error("IdentityChanged");
                auto folder = get(parent, L"");
                path = folder.name + L"/" + path;
                parent = folder.parentId;
            }
            if (path != sourcePath) throw std::runtime_error("IdentityChanged");
        }
        a.path = sourcePath;
        ComPtr<IPortableDeviceResources> resources;
        check(content->Transfer(&resources), "TransferInterface");
        ComPtr<IStream> input;
        DWORD optimal = 0;
        check(resources->GetStream(a.id.c_str(), WPD_RESOURCE_THUMBNAIL, STGM_READ, &optimal, &input), "ThumbnailUnavailable");
        std::cerr << a.json(deviceId, deviceName) << '\n' << std::flush;
        constexpr unsigned limit = 4 * 1024 * 1024;
        std::vector<unsigned char> buffer(32 * 1024);
        unsigned total = 0;
        while (true) {
            ULONG count = 0;
            check(input->Read(buffer.data(), static_cast<ULONG>(buffer.size()), &count), "ThumbnailRead");
            if (count == 0) break;
            if (count > buffer.size() || count > limit - total) throw std::runtime_error("ThumbnailTooLarge");
            write_stdout(buffer.data(), count);
            total += count;
        }
        if (total == 0) throw std::runtime_error("ThumbnailUnavailable");
    }

    void stream(const Asset& a, const std::wstring& deviceId, const std::wstring& deviceName) {
        if (!a.size || *a.size > static_cast<ULONGLONG>(INT64_MAX)) throw std::runtime_error("SizeUnavailable");
        ComPtr<IPortableDeviceResources> resources;
        check(content->Transfer(&resources), "TransferInterface");
        ComPtr<IStream> input; DWORD optimal = 1024 * 1024;
        check(resources->GetStream(a.id.c_str(), WPD_RESOURCE_DEFAULT, STGM_READ, &optimal, &input), "OpenStream");
        std::cerr << a.json(deviceId, deviceName) << '\n' << std::flush;
        imt::pump(*a.size, optimal,
            [&](unsigned char* buffer, std::uint32_t capacity) {
                ULONG read = 0;
                check(input->Read(buffer, capacity, &read), "SourceRead");
                return static_cast<std::uint32_t>(read);
            }, write_stdout);
        input.Reset();
        auto after = get(a.id, L"");
        if (after.size != a.size || after.created != a.created || after.modified != a.modified || after.puid != a.puid || after.name != a.name)
            throw std::runtime_error("SourceChangedDuringCopy");
    }
};

template<class Query>
std::wstring manager_name(Query query) {
    DWORD size = 0; query(nullptr, &size);
    if (size == 0 || size > 32768) return L"";
    std::vector<wchar_t> text(size);
    if (FAILED(query(text.data(), &size))) return L"";
    return text.data();
}
void discover() {
    ComPtr<IPortableDeviceManager> manager;
    check(CoCreateInstance(CLSID_PortableDeviceManager, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&manager)), "DeviceManager");
    check(manager->RefreshDeviceList(), "RefreshDevices");
    DWORD count = 0; check(manager->GetDevices(nullptr, &count), "DeviceCount");
    if (!count) return;
    std::vector<PWSTR> ids(count, nullptr);
    struct Cleanup { std::vector<PWSTR>& ids; ~Cleanup() { for (auto p : ids) CoTaskMemFree(p); } } cleanup{ids};
    check(manager->GetDevices(ids.data(), &count), "DeviceList");
    for (DWORD i = 0; i < count && i < ids.size(); ++i) {
        if (!ids[i]) continue;
        auto name = manager_name([&](LPWSTR text, DWORD* size) { return manager->GetDeviceFriendlyName(ids[i], text, size); });
        auto manufacturer = manager_name([&](LPWSTR text, DWORD* size) { return manager->GetDeviceManufacturer(ids[i], text, size); });
        // Do not silently filter away an iPhone whose driver reports an unexpected name.
        std::cout << "{\"id\":" << q(ids[i]) << ",\"name\":" << q(name.empty() ? L"Portable device" : name)
            << ",\"manufacturer\":" << q(manufacturer) << "}\n" << std::flush;
    }
}
int wmain(int argc, wchar_t** argv) {
    auto hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(hr)) return 2;
    struct ComCleanup { ~ComCleanup() { CoUninitialize(); } } cleanup;
    try {
        if (argc == 2 && std::wstring(argv[1]) == L"devices") discover();
        else if (argc == 4 && std::wstring(argv[1]) == L"scan") {
            Session session(argv[2]);
            session.walk([&](const Asset& a) { std::cout << a.json(argv[2], argv[3]) << '\n' << std::flush; });
        } else if (argc == 3 && std::wstring(argv[1]) == L"probe") {
            Session session(argv[2]);
            session.probe();
        } else if (argc == 6 && std::wstring(argv[1]) == L"stream") {
            Session session(argv[2]);
            auto asset = session.resolve(argv[3], argv[4]);
            session.stream(asset, argv[2], argv[5]);
        } else if (argc == 7 && std::wstring(argv[1]) == L"thumbnail") {
            Session session(argv[2]);
            session.thumbnail(argv[2], argv[5], argv[6], argv[3], argv[4]);
        } else { std::cerr << "{\"error\":\"InvalidArguments\"}\n"; return 2; }
        return 0;
    } catch (const HrError& e) {
        std::cerr << "{\"error\":" << imt::json_quote(e.stage) << ",\"hresult\":\"0x"
            << std::hex << std::uppercase << static_cast<unsigned long>(e.hr) << "\"}\n";
    } catch (const std::exception& e) {
        // Only fixed internal error codes; no device strings or media paths.
        std::cerr << "{\"error\":" << imt::json_quote(e.what()) << "}\n";
    }
    return 1;
}
