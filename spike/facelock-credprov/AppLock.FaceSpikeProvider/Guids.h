#pragma once

// Spike provider identity. Keep this CLSID out of the shipping product.
// {7C1B9D2E-5F4A-4C3B-9E1D-2A6B8C0D4F71}
#define CLSID_FACESPIKE_STRING L"{7C1B9D2E-5F4A-4C3B-9E1D-2A6B8C0D4F71}"

static const GUID CLSID_FaceSpikeProvider =
{ 0x7C1B9D2E, 0x5F4A, 0x4C3B, { 0x9E, 0x1D, 0x2A, 0x6B, 0x8C, 0x0D, 0x4F, 0x71 } };

// Field order of the single spike credential.
enum SPIKE_FIELD_ID
{
    FLD_LARGE_TEXT = 0,
    FLD_STATUS_TEXT,
    FLD_SUBMIT_BUTTON,
    FLD_GO_LINK,      // shown only after a face match when the confirm setting is on
    FLD_COMMAND_LINK,
    FLD_TILE_IMAGE,
    FLD_TOOLTIP,      // hidden: name of the icon under "Sign-in options"
    FLD_COUNT
};

// Files and pipe names used by the spike (SYSTEM-readable data folder).
#define SPIKE_DATA_DIR L"C:\\ProgramData\\AppLock\\FaceLock"
#define SPIKE_ARMED_FLAG L"C:\\ProgramData\\AppLock\\FaceLock\\armed.flag"
#define SPIKE_GRANT_FILE L"C:\\ProgramData\\AppLock\\FaceLock\\grant.txt"
#define SPIKE_PREVIEW_FILE L"C:\\ProgramData\\AppLock\\FaceLock\\last.bmp"
#define SPIKE_PREVIEW_FLAG L"C:\\ProgramData\\AppLock\\FaceLock\\preview.flag"
#define SPIKE_CONFIRM_FLAG L"C:\\ProgramData\\AppLock\\FaceLock\\confirm.flag"
#define SPIKE_RING_FLAG L"C:\\ProgramData\\AppLock\\FaceLock\\ring.flag"
#define SPIKE_RING_SCHEDULE L"C:\\ProgramData\\AppLock\\FaceLock\\ring.schedule"
#define SPIKE_RING_ACTIVE L"C:\\ProgramData\\AppLock\\FaceLock\\ring.active"
#define SPIKE_MESSAGE_FILE L"C:\\ProgramData\\AppLock\\FaceLock\\message.txt"
#define SPIKE_PIPE_NAME L"\\\\.\\pipe\\AppLockFaceUnlock"
