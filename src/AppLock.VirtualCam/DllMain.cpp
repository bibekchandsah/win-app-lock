#include "Common.h"
#include "MediaSource.h"

std::atomic<long> g_dllRefCount{ 0 };
HMODULE g_hModule = nullptr;

class VirtualCameraActivate : public IMFActivate
{
    std::atomic<long> _refCount{ 1 };
    std::mutex _lock;
    ComPtr<IMFAttributes> _attrs;
    ComPtr<VirtualCameraSource> _source;

public:
    VirtualCameraActivate()
    {
        g_dllRefCount.fetch_add(1, std::memory_order_relaxed);
        MFCreateAttributes(&_attrs, 4);
        if (_attrs)
        {
            _attrs->SetString(MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME, kFriendlyName);
        }
    }

    ~VirtualCameraActivate()
    {
        g_dllRefCount.fetch_sub(1, std::memory_order_relaxed);
    }

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IMFAttributes || riid == IID_IMFActivate)
        {
            *ppv = static_cast<IMFActivate*>(this);
            AddRef();
            return S_OK;
        }
        wchar_t g[64]{};
        StringFromGUID2(riid, g, 64);
        std::string msg = "Activate::QI unsupported " + WideToUtf8(g);
        VCamLog(msg.c_str(), E_NOINTERFACE);
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    STDMETHODIMP_(ULONG) AddRef() override { return (ULONG)_refCount.fetch_add(1, std::memory_order_relaxed) + 1; }
    STDMETHODIMP_(ULONG) Release() override
    {
        ULONG c = (ULONG)_refCount.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (c == 0) delete this;
        return c;
    }

    // IMFAttributes delegation
    STDMETHODIMP GetItem(REFGUID k, PROPVARIANT* v) override { return _attrs ? _attrs->GetItem(k, v) : E_FAIL; }
    STDMETHODIMP GetItemType(REFGUID k, MF_ATTRIBUTE_TYPE* t) override { return _attrs ? _attrs->GetItemType(k, t) : E_FAIL; }
    STDMETHODIMP CompareItem(REFGUID k, REFPROPVARIANT v, BOOL* r) override { return _attrs ? _attrs->CompareItem(k, v, r) : E_FAIL; }
    STDMETHODIMP Compare(IMFAttributes* t, MF_ATTRIBUTES_MATCH_TYPE m, BOOL* r) override { return _attrs ? _attrs->Compare(t, m, r) : E_FAIL; }
    STDMETHODIMP GetUINT32(REFGUID k, UINT32* v) override { return _attrs ? _attrs->GetUINT32(k, v) : E_FAIL; }
    STDMETHODIMP GetUINT64(REFGUID k, UINT64* v) override { return _attrs ? _attrs->GetUINT64(k, v) : E_FAIL; }
    STDMETHODIMP GetDouble(REFGUID k, double* v) override { return _attrs ? _attrs->GetDouble(k, v) : E_FAIL; }
    STDMETHODIMP GetGUID(REFGUID k, GUID* v) override { return _attrs ? _attrs->GetGUID(k, v) : E_FAIL; }
    STDMETHODIMP GetStringLength(REFGUID k, UINT32* l) override { return _attrs ? _attrs->GetStringLength(k, l) : E_FAIL; }
    STDMETHODIMP GetString(REFGUID k, LPWSTR v, UINT32 b, UINT32* l) override { return _attrs ? _attrs->GetString(k, v, b, l) : E_FAIL; }
    STDMETHODIMP GetAllocatedString(REFGUID k, LPWSTR* v, UINT32* l) override { return _attrs ? _attrs->GetAllocatedString(k, v, l) : E_FAIL; }
    STDMETHODIMP GetBlobSize(REFGUID k, UINT32* s) override { return _attrs ? _attrs->GetBlobSize(k, s) : E_FAIL; }
    STDMETHODIMP GetBlob(REFGUID k, UINT8* b, UINT32 s, UINT32* l) override { return _attrs ? _attrs->GetBlob(k, b, s, l) : E_FAIL; }
    STDMETHODIMP GetAllocatedBlob(REFGUID k, UINT8** b, UINT32* l) override { return _attrs ? _attrs->GetAllocatedBlob(k, b, l) : E_FAIL; }
    STDMETHODIMP GetUnknown(REFGUID k, REFIID r, LPVOID* p) override { return _attrs ? _attrs->GetUnknown(k, r, p) : E_FAIL; }
    STDMETHODIMP SetItem(REFGUID k, REFPROPVARIANT v) override { return _attrs ? _attrs->SetItem(k, v) : E_FAIL; }
    STDMETHODIMP DeleteItem(REFGUID k) override { return _attrs ? _attrs->DeleteItem(k) : E_FAIL; }
    STDMETHODIMP DeleteAllItems() override { return _attrs ? _attrs->DeleteAllItems() : E_FAIL; }
    STDMETHODIMP SetUINT32(REFGUID k, UINT32 v) override { return _attrs ? _attrs->SetUINT32(k, v) : E_FAIL; }
    STDMETHODIMP SetUINT64(REFGUID k, UINT64 v) override { return _attrs ? _attrs->SetUINT64(k, v) : E_FAIL; }
    STDMETHODIMP SetDouble(REFGUID k, double v) override { return _attrs ? _attrs->SetDouble(k, v) : E_FAIL; }
    STDMETHODIMP SetGUID(REFGUID k, REFGUID v) override { return _attrs ? _attrs->SetGUID(k, v) : E_FAIL; }
    STDMETHODIMP SetString(REFGUID k, LPCWSTR v) override { return _attrs ? _attrs->SetString(k, v) : E_FAIL; }
    STDMETHODIMP SetBlob(REFGUID k, const UINT8* b, UINT32 s) override { return _attrs ? _attrs->SetBlob(k, b, s) : E_FAIL; }
    STDMETHODIMP SetUnknown(REFGUID k, IUnknown* u) override { return _attrs ? _attrs->SetUnknown(k, u) : E_FAIL; }
    STDMETHODIMP LockStore() override { return _attrs ? _attrs->LockStore() : E_FAIL; }
    STDMETHODIMP UnlockStore() override { return _attrs ? _attrs->UnlockStore() : E_FAIL; }
    STDMETHODIMP GetCount(UINT32* c) override { return _attrs ? _attrs->GetCount(c) : E_FAIL; }
    STDMETHODIMP GetItemByIndex(UINT32 i, GUID* k, PROPVARIANT* v) override { return _attrs ? _attrs->GetItemByIndex(i, k, v) : E_FAIL; }
    STDMETHODIMP CopyAllItems(IMFAttributes* d) override { return _attrs ? _attrs->CopyAllItems(d) : E_FAIL; }

    // IMFActivate
    STDMETHODIMP ActivateObject(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        std::lock_guard<std::mutex> lock(_lock);
        try
        {
            if (!_source || _source->IsShutdown())
            {
                ComPtr<VirtualCameraSource> src;
                src.Attach(new VirtualCameraSource());
                HRESULT hr = src->Initialize();
                VCamLog("ActivateObject -> Source::Initialize", hr);
                if (FAILED(hr)) return hr;
                _source = src;
            }
            HRESULT hr = _source->QueryInterface(riid, ppv);
            VCamLog("ActivateObject -> QI", hr);
            return hr;
        }
        catch (...)
        {
            return E_OUTOFMEMORY;
        }
    }

    STDMETHODIMP ShutdownObject() override
    {
        VCamLog("Activate::ShutdownObject");
        std::lock_guard<std::mutex> lock(_lock);
        if (_source)
        {
            _source->Shutdown();
            _source.Reset();
        }
        return S_OK;
    }

    STDMETHODIMP DetachObject() override
    {
        VCamLog("Activate::DetachObject");
        std::lock_guard<std::mutex> lock(_lock);
        _source.Reset();
        return S_OK;
    }
};

class VirtualCameraClassFactory : public IClassFactory
{
    std::atomic<long> _refCount{ 1 };
public:
    VirtualCameraClassFactory() { g_dllRefCount.fetch_add(1, std::memory_order_relaxed); }
    ~VirtualCameraClassFactory() { g_dllRefCount.fetch_sub(1, std::memory_order_relaxed); }

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IClassFactory)
        {
            *ppv = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    STDMETHODIMP_(ULONG) AddRef() override { return (ULONG)_refCount.fetch_add(1, std::memory_order_relaxed) + 1; }
    STDMETHODIMP_(ULONG) Release() override
    {
        ULONG c = (ULONG)_refCount.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (c == 0) delete this;
        return c;
    }

    STDMETHODIMP CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (pUnkOuter) return CLASS_E_NOAGGREGATION;

        try
        {
            if (riid == IID_IMFActivate || riid == IID_IMFAttributes || riid == IID_IUnknown)
            {
                ComPtr<VirtualCameraActivate> act;
                act.Attach(new VirtualCameraActivate());
                return act->QueryInterface(riid, ppv);
            }

            ComPtr<VirtualCameraSource> src;
            src.Attach(new VirtualCameraSource());
            HRESULT hr = src->Initialize();
            if (FAILED(hr)) return hr;
            return src->QueryInterface(riid, ppv);
        }
        catch (...)
        {
            return E_OUTOFMEMORY;
        }
    }

    STDMETHODIMP LockServer(BOOL fLock) override
    {
        if (fLock) g_dllRefCount.fetch_add(1, std::memory_order_relaxed);
        else g_dllRefCount.fetch_sub(1, std::memory_order_relaxed);
        return S_OK;
    }
};

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_hModule = hModule;
        DisableThreadLibraryCalls(hModule);
    }
    return TRUE;
}

STDAPI DllCanUnloadNow()
{
    return g_dllRefCount.load(std::memory_order_acquire) == 0 ? S_OK : S_FALSE;
}

STDAPI DllGetClassObject(REFCLSID rclsid, REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (rclsid != CLSID_AppLockVirtualCamSource) return CLASS_E_CLASSNOTAVAILABLE;

    VirtualCameraClassFactory* cf = new (std::nothrow) VirtualCameraClassFactory();
    if (!cf) return E_OUTOFMEMORY;
    HRESULT hr = cf->QueryInterface(riid, ppv);
    cf->Release();
    return hr;
}

STDAPI DllRegisterServer()
{
    wchar_t modulePath[MAX_PATH]{};
    if (!GetModuleFileNameW(g_hModule, modulePath, ARRAYSIZE(modulePath)))
        return HRESULT_FROM_WIN32(GetLastError());

    std::wstring subkey = std::wstring(L"CLSID\\") + kClsidStr;
    HKEY hKey = nullptr;
    LSTATUS st = RegCreateKeyExW(HKEY_CLASSES_ROOT, subkey.c_str(), 0, nullptr, 0, KEY_WRITE, nullptr, &hKey, nullptr);
    if (st != ERROR_SUCCESS) return HRESULT_FROM_WIN32(st);

    RegSetValueExW(hKey, nullptr, 0, REG_SZ, reinterpret_cast<const BYTE*>(kFriendlyName), (DWORD)((wcslen(kFriendlyName) + 1) * sizeof(wchar_t)));

    HKEY hInproc = nullptr;
    st = RegCreateKeyExW(hKey, L"InprocServer32", 0, nullptr, 0, KEY_WRITE, nullptr, &hInproc, nullptr);
    if (st == ERROR_SUCCESS)
    {
        RegSetValueExW(hInproc, nullptr, 0, REG_SZ, reinterpret_cast<const BYTE*>(modulePath), (DWORD)((wcslen(modulePath) + 1) * sizeof(wchar_t)));
        const wchar_t threading[] = L"Both";
        RegSetValueExW(hInproc, L"ThreadingModel", 0, REG_SZ, reinterpret_cast<const BYTE*>(threading), sizeof(threading));
        RegCloseKey(hInproc);
    }
    RegCloseKey(hKey);
    return HRESULT_FROM_WIN32(st);
}

STDAPI DllUnregisterServer()
{
    std::wstring subkey = std::wstring(L"CLSID\\") + kClsidStr;
    LSTATUS st = RegDeleteTreeW(HKEY_CLASSES_ROOT, subkey.c_str());
    if (st == ERROR_FILE_NOT_FOUND) return S_OK;
    return HRESULT_FROM_WIN32(st);
}
