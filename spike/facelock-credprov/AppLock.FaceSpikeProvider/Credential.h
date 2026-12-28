#pragma once

#include <windows.h>
#include <credentialprovider.h>
#include <string>

#include "Overlay.h"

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

    // Asks the SYSTEM service once for a pending remote unlock grant. Returns true and stores the
    // saved sign-in when a remote unlock was requested by AppLock.
    bool TryTakeRemoteGrant();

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

    void EnsureLogo();
    void LoadCameraBitmap();
    void StartPreviewThread();
    void StopPreviewThread();
    void UpdatePreviewBitmap();
    static DWORD WINAPI PreviewThreadProc(LPVOID param);

    // Camera frame in the bottom-right corner of the sign-in screen.
    void StartOverlay();
    void StopOverlay();
    static bool OverlayShouldShow(void* ctx);
    static bool OverlayShouldShowRing(void* ctx);
    static bool OverlayCopyFrame(void* ctx, void* dst, int width, int height, unsigned* serial);
    static bool OverlayShouldShowRingToggle(void* ctx);
    static bool OverlayGetRingOn(void* ctx);
    static void OverlaySetRingOn(void* ctx, bool on);
    static unsigned OverlayGetAccentColor(void* ctx);

    // Background face scanner. It looks at the camera while the face tile is
    // chosen, so the sign-in screen keeps its normal view and the "Sign-in
    // options" row stays clickable. A match is stored, then the provider asks
    // LogonUI to sign in with it.
    void StartScanner();
    void StopScanner();
    void ClearGrant();
    bool TakeGrant(std::wstring* user, std::wstring* password);
    void SetStatus(const std::wstring& text);
    void ShowGoLink(bool show);
    std::wstring CopyStatus();
    ICredentialProviderCredentialEvents* AcquireEvents();
    static DWORD WINAPI ScannerThreadProc(LPVOID param);
    void ScannerLoop();
    void DoScanTry();

    // Ring light at the lock screen. The app turns it on and can set a daily time window.
    static bool RingConfigured();
    static bool RingScheduleAllowsNow();
    bool ComputeRingShouldShow();
    bool ShouldShowRing();
    void SyncRingActive();
    bool ShouldShowRingToggle();
    unsigned GetAccentColorRgb();

    LONG _cRef;
    HBITMAP _hbmpLogo;
    HBITMAP _hbmpCamera;
    FILETIME _cameraTime;
    HANDLE _previewThread;
    volatile LONG _previewStop;
    CRITICAL_SECTION _previewLock;
    HBITMAP _previewBmps[3];
    void* _previewBits[3];
    int _previewNext;
    FILETIME _previewTime;
    unsigned _previewSerial;        // changes with every new frame, guarded by _previewLock
    volatile LONG _previewReady;    // 1 after the first camera frame is in the buffers
    volatile LONG _signedIn;        // 1 while Windows is signing in or the session is unlocked
    volatile LONG _tileSelected;    // 1 while the face tile is the selected tile
    volatile LONG _ringUserOn;      // lock-screen ring light switch state for this sign-in
    volatile LONG _ringActiveNotified; // 1 while ring.active is on disk

    HANDLE _scanThread;
    volatile LONG _scanStop;        // 1 while the scanner must end
    volatile LONG _scanWant;        // 1 while the face tile is chosen and the scanner may try
    volatile LONG _scanGrant;       // 1 while a matched credential waits for GetSerialization
    volatile LONG _confirming;      // 1 while a matched face waits for the user to confirm
    volatile LONG _confirmShownSec; // last seconds value shown in the confirm message
    ULONGLONG _confirmUntil;        // tick count when an unconfirmed match ends
    volatile LONG _scanRunning;     // 1 while a scanner thread exists
    ULONGLONG _scanDeadline;        // tick count when this scan window ends
    ULONGLONG _retryAfter;          // tick count before which no new try may start
    ULONGLONG _grantAt;             // tick count when the matched credential was stored
    CRITICAL_SECTION _grantLock;
    CRITICAL_SECTION _statusLock;
    CRITICAL_SECTION _eventsLock;
    std::wstring _grantUser;
    std::wstring _grantPassword;

    CCameraOverlay _overlay;
    std::wstring _status;
    std::wstring _largeText;   // the tile title: a short name, never the message
    ICredentialProviderCredentialEvents* _pEvents;
    std::wstring _sid;         // the user this tile belongs to, as a string SID
    CProvider* _pProvider;     // not owned; the provider owns this credential
};
