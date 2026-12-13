#pragma once

#include <windows.h>
#include <credentialprovider.h>
#include <string>

class CProvider;

// One tile: label, status line, sign-in button, and a "use password" link.
// It is a v2 credential, so Windows groups it under the user and shows the
// face icon in the "Sign-in options" row.
class CProviderCredential : public ICredentialProviderCredential2
{
public:
    CProviderCredential();

    void SetUserSid(const std::wstring& sid) { _sid = sid; }
    void SetProvider(CProvider* provider) { _pProvider = provider; }

    // IUnknown
    STDMETHOD_(ULONG, AddRef)();
    STDMETHOD_(ULONG, Release)();
    STDMETHOD(QueryInterface)(REFIID riid, void** ppv);

    // ICredentialProviderCredential
    STDMETHOD(Advise)(ICredentialProviderCredentialEvents* pcpe);
    STDMETHOD(UnAdvise)();
    STDMETHOD(SetSelected)(BOOL* pbAutoLogon);
    STDMETHOD(SetDeselected)();
    STDMETHOD(GetUserSid)(PWSTR* ppwszSid);
    STDMETHOD(GetFieldState)(DWORD dwFieldID, CREDENTIAL_PROVIDER_FIELD_STATE* pcpfs, CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE* pcpfis);
    STDMETHOD(GetStringValue)(DWORD dwFieldID, PWSTR* ppwsz);
    STDMETHOD(GetBitmapValue)(DWORD dwFieldID, HBITMAP* phbmp);
    STDMETHOD(GetCheckboxValue)(DWORD dwFieldID, BOOL* pbChecked, PWSTR* ppwszLabel);
    STDMETHOD(GetComboBoxValueCount)(DWORD dwFieldID, DWORD* pcItems, DWORD* pdwSelectedItem);
    STDMETHOD(GetComboBoxValueAt)(DWORD dwFieldID, DWORD dwItem, PWSTR* ppwszItem);
    STDMETHOD(GetSubmitButtonValue)(DWORD dwFieldID, DWORD* pdwAdjacentTo);
    STDMETHOD(SetStringValue)(DWORD dwFieldID, PCWSTR pwz);
    STDMETHOD(SetCheckboxValue)(DWORD dwFieldID, BOOL bChecked);
    STDMETHOD(SetComboBoxSelectedValue)(DWORD dwFieldID, DWORD dwSelectedItem);
    STDMETHOD(CommandLinkClicked)(DWORD dwFieldID);
    STDMETHOD(GetSerialization)(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
                                CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs,
                                PWSTR* ppwszOptionalStatusText,
                                CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon);
    STDMETHOD(ReportResult)(NTSTATUS ntsStatus, NTSTATUS ntsSubstatus, PWSTR* ppwszOptionalStatusText, CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon);

private:
    ~CProviderCredential();

    HRESULT BuildSerialization(const std::wstring& domain, const std::wstring& user,
                               const std::wstring& password,
                               CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs);
    void EnsureLogo();
    void LoadCameraBitmap();
    void StartPreviewThread();
    void StopPreviewThread();
    void UpdatePreviewBitmap();
    static DWORD WINAPI PreviewThreadProc(LPVOID param);

    LONG _cRef;
    HBITMAP _hbmpLogo;
    HBITMAP _hbmpCamera;
    FILETIME _cameraTime;
    HANDLE _previewThread;
    volatile LONG _previewStop;
    volatile LONG _attempting;   // 1 while GetSerialization runs, so the tile does not refresh
    CRITICAL_SECTION _previewLock;
    HBITMAP _previewBmps[3];
    void* _previewBits[3];
    int _previewNext;
    FILETIME _previewTime;
    std::wstring _status;
    std::wstring _largeText;   // the tile title: a short name, never the message
    ICredentialProviderCredentialEvents* _pEvents;
    std::wstring _sid;         // the user this tile belongs to, as a string SID
    CProvider* _pProvider;     // not owned; the provider owns this credential
};
