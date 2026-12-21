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

    // The background scanner matched a face: ask LogonUI to read the tiles again
    // and start an auto logon with the face tile once. GetSerialization then
    // returns the stored credential at once. Called from the scanner thread.
    void SignalAutoLogon();
    void ClearAutoLogon();
    bool TileHidden() const;

    // True once after GetCredentialCount asked LogonUI to sign in with a face
    // match that still waits for the user. GetSerialization then shows the
    // confirm message and does not sign in.
    bool ConsumeConfirmProbe();

    // The user picked the password tile in this lock session. The face tile then
    // stops being the default, so it does not take the selection back while the
    // user types the password. Picking the face icon clears this again.
    void PasswordChosen();
    void ClearPasswordChoice();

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
    ICredentialProviderEvents* AcquireEvents();

    LONG _cRef;
    ICredentialProviderEvents* _pEvents;
    UINT_PTR _upAdviseContext;
    CREDENTIAL_PROVIDER_USAGE_SCENARIO _cpus;
    CProviderCredential* _pCredential;
    CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR _rgFields[FLD_COUNT];
    bool _bFieldsSet;
    std::wstring _sid;    // the signed-in user, for ICredentialProviderCredential2
    volatile LONG _hidden;   // 1 while the face option is put away for the password
    volatile LONG _passwordChosen; // 1 after the user picked the password tile in this lock session
    volatile LONG _autoLogonDue;   // 1 while the next enumeration must auto log on once
    ULONGLONG _autoLogonUntil;     // tick count when that flag stops being valid
    volatile LONG _confirmProbe;   // 1 while the next GetSerialization only shows the confirm message
    CRITICAL_SECTION _eventsLock;  // guards _pEvents, which the scanner thread also reads
};
