#pragma once

#include <windows.h>
#include <credentialprovider.h>
#include <string>
#include "Guids.h"

class CProviderCredential;

// Minimal credential provider for the Face Lock spike.
// Shows one tile only when the "armed" flag file exists. Never replaces the password tile.
class CProvider : public ICredentialProvider, public ICredentialProviderSetUserArray
{
public:
    CProvider();

    // Called by the tile when the user clicks "Use the password tile instead".
    // Hides the face option for a moment, so LogonUI shows the password tile.
    void UsePasswordTile();

    // True only when the user picks the face icon. Windows also selects the last
    // sign-in option by itself at each lock, and that must not start a try.
    bool AutoStartAllowed() const;

    // After a failed face try the next try starts by itself. A worker waits a
    // moment, then asks LogonUI to read the tiles again and mark the face tile as
    // the default that starts an auto logon, so LogonUI calls GetSerialization
    // directly. generation: the retry session that scheduled this worker.
    void ScheduleAutoRetry(DWORD delayMs, LONG generation);
    LONG RetryGeneration() const;
    // A new try session: any retry that is still waiting for its delay is dropped.
    void BeginRetrySession();
    // True when this GetSerialization call is the retry the provider asked for.
    bool ConsumeAutoRetry();
    bool TileHidden() const;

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

    // ICredentialProviderSetUserArray
    STDMETHOD(SetUserArray)(ICredentialProviderUserArray* users);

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
    std::wstring _sid;    // the signed-in user, for ICredentialProviderCredential2
    volatile LONG _hidden;   // 1 while the face option is put away for the password
    ULONGLONG _advisedAt;    // tick count when LogonUI connected its callback
    volatile LONG _retryGen; // retry session counter; a waiting retry becomes stale when it changes
    volatile LONG _autoRetryDue;   // 1 while the next enumeration must auto-start a try
    ULONGLONG _autoRetryUntil;     // tick count when that flag stops being valid
    volatile LONG _retryWorker;    // 1 while a retry worker is waiting
};
