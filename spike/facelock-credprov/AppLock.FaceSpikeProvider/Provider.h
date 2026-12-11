#pragma once

#include <windows.h>
#include <credentialprovider.h>
#include "Guids.h"

class CProviderCredential;

// Minimal credential provider for the Face Lock spike.
// Shows one tile only when the "armed" flag file exists. Never replaces the password tile.
class CProvider : public ICredentialProvider
{
public:
    CProvider();

    // IUnknown
    STDMETHOD_(ULONG, AddRef)();
    STDMETHOD_(ULONG, Release)();
    STDMETHOD(QueryInterface)(REFIID riid, void** ppv);

    // ICredentialProvider
    STDMETHOD(SetUsageScenario)(CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus, DWORD dwFlags);
    STDMETHOD(SetSerialization)(const CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs);
    STDMETHOD(Advise)(ICredentialProviderEvents* pcpe, UINT_PTR upAdviseContext);
    STDMETHOD(UnAdvise)();
    STDMETHOD(GetFieldDescriptorCount)(DWORD* pdwCount);
    STDMETHOD(GetFieldDescriptorAt)(DWORD dwIndex, CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** ppcpfd);
    STDMETHOD(GetCredentialCount)(DWORD* pdwCount, DWORD* pdwDefault, BOOL* pbAutoLogonWithDefault);
    STDMETHOD(GetCredentialAt)(DWORD dwIndex, ICredentialProviderCredential** ppcpc);

private:
    ~CProvider();

    static bool IsArmed();
    void SetFields();

    LONG _cRef;
    ICredentialProviderEvents* _pEvents;
    UINT_PTR _upAdviseContext;
    CREDENTIAL_PROVIDER_USAGE_SCENARIO _cpus;
    CProviderCredential* _pCredential;
    CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR _rgFields[FLD_COUNT];
    bool _bFieldsSet;
};
