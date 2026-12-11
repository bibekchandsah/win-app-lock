// Safe smoke test: loads the provider DLL, creates the COM object and asks for the
// credential count. Nothing is registered, LogonUI is not involved, no camera is opened.
#include <windows.h>
#include <credentialprovider.h>
#include <cstdio>

static const GUID CLSID_Spike =
{ 0x7C1B9D2E, 0x5F4A, 0x4C3B, { 0x9E, 0x1D, 0x2A, 0x6B, 0x8C, 0x0D, 0x4F, 0x71 } };

typedef HRESULT(STDAPICALLTYPE* DllGetClassObjectFn)(REFCLSID, REFIID, void**);

int wmain(int argc, wchar_t** argv)
{
    const wchar_t* path = argc > 1 ? argv[1] : L"AppLock.FaceSpikeProvider.dll";

    HMODULE dll = LoadLibraryW(path);
    if (!dll)
    {
        printf("LoadLibrary failed: %lu\n", GetLastError());
        return 1;
    }
    printf("LoadLibrary ok\n");

    auto getClass = (DllGetClassObjectFn)GetProcAddress(dll, "DllGetClassObject");
    if (!getClass)
    {
        printf("DllGetClassObject missing\n");
        return 2;
    }

    IClassFactory* factory = nullptr;
    HRESULT hr = getClass(CLSID_Spike, IID_IClassFactory, (void**)&factory);
    printf("DllGetClassObject hr=0x%08X\n", hr);
    if (FAILED(hr) || !factory) return 3;

    ICredentialProvider* provider = nullptr;
    hr = factory->CreateInstance(nullptr, IID_ICredentialProvider, (void**)&provider);
    printf("CreateInstance hr=0x%08X\n", hr);
    factory->Release();
    if (FAILED(hr) || !provider) return 4;

    // Boot sign-in must be refused.
    HRESULT logonHr = provider->SetUsageScenario(CPUS_LOGON, 0);
    printf("SetUsageScenario(CPUS_LOGON) hr=0x%08X (expect 0x80004001)\n", logonHr);

    hr = provider->SetUsageScenario(CPUS_UNLOCK_WORKSTATION, 0);
    printf("SetUsageScenario(CPUS_UNLOCK_WORKSTATION) hr=0x%08X\n", hr);

    DWORD count = 99, def = 99;
    BOOL autoLogon = TRUE;
    hr = provider->GetCredentialCount(&count, &def, &autoLogon);
    printf("GetCredentialCount hr=0x%08X count=%lu autoLogon=%d\n", hr, count, (int)autoLogon);

    DWORD fields = 0;
    provider->GetFieldDescriptorCount(&fields);
    printf("GetFieldDescriptorCount=%lu\n", fields);

    provider->Release();
    FreeLibrary(dll);

    bool pass = logonHr == E_NOTIMPL && hr == S_OK && count == 0 && autoLogon == FALSE;
    printf("RESULT %s\n", pass ? "DLL loads, unlock-only, hidden when not armed" : "check failed");
    return pass ? 0 : 5;
}
