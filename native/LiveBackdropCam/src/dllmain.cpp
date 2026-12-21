#include "filter.h"
#include <new>

HINSTANCE g_module = nullptr;
std::atomic<long> g_objects{0};
std::atomic<long> g_locks{0};

namespace
{
class ClassFactory final : public IClassFactory
{
public:
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IClassFactory) { *ppv = static_cast<IClassFactory*>(this); AddRef(); return S_OK; }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return 2; }  // static object
    STDMETHODIMP_(ULONG) Release() override { return 1; }

    STDMETHODIMP CreateInstance(IUnknown* outer, REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        auto f = new (std::nothrow) CamFilter();
        if (!f) return E_OUTOFMEMORY;
        HRESULT hr = f->QueryInterface(riid, ppv);
        f->Release();
        return hr;
    }
    STDMETHODIMP LockServer(BOOL lock) override
    {
        if (lock) g_locks++; else g_locks--;
        return S_OK;
    }
};

ClassFactory g_factory;

const wchar_t* ClsidString()
{
    static wchar_t s[64];
    if (!s[0]) StringFromGUID2(CLSID_LiveBackdropCam, s, 64);
    return s;
}

HRESULT SetString(HKEY key, const wchar_t* name, const wchar_t* value)
{
    LONG r = RegSetValueExW(key, name, 0, REG_SZ, reinterpret_cast<const BYTE*>(value), (DWORD)((wcslen(value) + 1) * sizeof(wchar_t)));
    return HRESULT_FROM_WIN32(r);
}

HRESULT RegisterComServer()
{
    wchar_t path[MAX_PATH];
    if (!GetModuleFileNameW(g_module, path, MAX_PATH)) return HRESULT_FROM_WIN32(GetLastError());

    wchar_t keyPath[128];
    swprintf_s(keyPath, L"CLSID\\%s", ClsidString());
    HKEY clsid = nullptr, inproc = nullptr;
    LONG r = RegCreateKeyExW(HKEY_CLASSES_ROOT, keyPath, 0, nullptr, 0, KEY_WRITE, nullptr, &clsid, nullptr);
    if (r != ERROR_SUCCESS) return HRESULT_FROM_WIN32(r);
    HRESULT hr = SetString(clsid, nullptr, LBC_FRIENDLY_NAME);
    if (SUCCEEDED(hr))
    {
        r = RegCreateKeyExW(clsid, L"InprocServer32", 0, nullptr, 0, KEY_WRITE, nullptr, &inproc, nullptr);
        hr = HRESULT_FROM_WIN32(r);
        if (SUCCEEDED(hr)) hr = SetString(inproc, nullptr, path);
        if (SUCCEEDED(hr)) hr = SetString(inproc, L"ThreadingModel", L"Both");
        if (inproc) RegCloseKey(inproc);
    }
    RegCloseKey(clsid);
    return hr;
}

HRESULT WithFilterMapper(HRESULT (*fn)(IFilterMapper2*))
{
    HRESULT init = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    IFilterMapper2* fm = nullptr;
    HRESULT hr = CoCreateInstance(CLSID_FilterMapper2, nullptr, CLSCTX_INPROC_SERVER, IID_IFilterMapper2, reinterpret_cast<void**>(&fm));
    if (SUCCEEDED(hr))
    {
        hr = fn(fm);
        fm->Release();
    }
    if (SUCCEEDED(init)) CoUninitialize();
    return hr;
}
} // namespace

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_module = instance;
        DisableThreadLibraryCalls(instance);
    }
    return TRUE;
}

STDAPI DllGetClassObject(REFCLSID clsid, REFIID riid, LPVOID* ppv)
{
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (clsid != CLSID_LiveBackdropCam) return CLASS_E_CLASSNOTAVAILABLE;
    return g_factory.QueryInterface(riid, ppv);
}

STDAPI DllCanUnloadNow()
{
    return (g_objects == 0 && g_locks == 0) ? S_OK : S_FALSE;
}

STDAPI DllRegisterServer()
{
    HRESULT hr = RegisterComServer();
    if (FAILED(hr)) return hr;

    // List it in the "Video Capture Sources" category, which is what meeting apps enumerate.
    return WithFilterMapper([](IFilterMapper2* fm) -> HRESULT {
        REGPINTYPES type = {&MEDIATYPE_Video, &MEDIASUBTYPE_NULL};
        REGFILTERPINS2 pin = {};
        pin.dwFlags = REG_PINFLAG_B_OUTPUT;
        pin.cInstances = 1;
        pin.nMediaTypes = 1;
        pin.lpMediaType = &type;
        pin.clsPinCategory = &PIN_CATEGORY_CAPTURE;
        REGFILTER2 rf = {};
        rf.dwVersion = 2;
        rf.dwMerit = MERIT_DO_NOT_USE;
        rf.cPins2 = 1;
        rf.rgPins2 = &pin;
        return fm->RegisterFilter(CLSID_LiveBackdropCam, LBC_FRIENDLY_NAME, nullptr, &CLSID_VideoInputDeviceCategory, LBC_FRIENDLY_NAME, &rf);
    });
}

STDAPI DllUnregisterServer()
{
    WithFilterMapper([](IFilterMapper2* fm) -> HRESULT {
        return fm->UnregisterFilter(&CLSID_VideoInputDeviceCategory, LBC_FRIENDLY_NAME, CLSID_LiveBackdropCam);
    });
    wchar_t keyPath[128];
    swprintf_s(keyPath, L"CLSID\\%s", ClsidString());
    LONG r = RegDeleteTreeW(HKEY_CLASSES_ROOT, keyPath);
    return (r == ERROR_SUCCESS || r == ERROR_FILE_NOT_FOUND) ? S_OK : HRESULT_FROM_WIN32(r);
}
