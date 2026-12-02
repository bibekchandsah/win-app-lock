using NAudio.CoreAudioApi;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace AppLock.Services.Audio
{
    /// <summary>
    /// Represents a single microphone device with its control interface
    /// </summary>
    public class MicrophoneDevice
    {
        public string DeviceId { get; set; } = string.Empty;
        public string FriendlyName { get; set; } = string.Empty;
        public MMDevice Device { get; set; } = null!;

        public float GetVolume()
        {
            try
            {
                return Device?.AudioEndpointVolume.MasterVolumeLevelScalar * 100f ?? 0f;
            }
            catch
            {
                return 0f;
            }
        }

        public void SetVolume(float volume)
        {
            try
            {
                if (Device != null)
                {
                    volume = Math.Max(0, Math.Min(100, volume));
                    Device.AudioEndpointVolume.MasterVolumeLevelScalar = volume / 100f;
                }
            }
            catch
            {
                // Silently fail
            }
        }

        public bool IsMuted()
        {
            try
            {
                return Device?.AudioEndpointVolume.Mute ?? false;
            }
            catch
            {
                return false;
            }
        }

        public float GetPeakLevel()
        {
            try
            {
                if (IsMuted()) return 0f;
                return Device?.AudioMeterInformation?.MasterPeakValue ?? 0f;
            }
            catch
            {
                return 0f;
            }
        }

        public void SetMute(bool mute)
        {
            try
            {
                if (Device != null)
                {
                    Device.AudioEndpointVolume.Mute = mute;
                }
            }
            catch
            {
                // Silently fail
            }
        }

        public bool IsDefault { get; set; }
    }

    /// <summary>
    /// Service for controlling all connected microphone (input device) volumes
    /// </summary>
    public class MicrophoneVolumeService : IDisposable
    {
        private readonly MMDeviceEnumerator _deviceEnumerator;
        private Dictionary<string, MicrophoneDevice> _microphones = new();
        private string? _defaultDeviceId;

        public MicrophoneVolumeService()
        {
            _deviceEnumerator = new MMDeviceEnumerator();
        }

        /// <summary>
        /// Initialize and enumerate all connected microphone devices
        /// </summary>
        public bool Initialize()
        {
            var (map, defaultId) = EnumerateDevices();
            AdoptDevices(map, defaultId);
            return _microphones.Count > 0;
        }

        /// <summary>
        /// Re-enumerates the devices and reports whether anything the UI shows changed:
        /// a device appeared or disappeared, a name changed, or the default device moved.
        /// Volume and mute changes are read separately and do not need a rebuild.
        /// </summary>
        public bool RefreshDevices()
        {
            var (map, defaultId) = EnumerateDevices();
            if (Fingerprint(map, defaultId) == Fingerprint(_microphones, _defaultDeviceId))
            {
                DisposeDevices(map);
                return false;
            }

            AdoptDevices(map, defaultId);
            return true;
        }

        /// <summary>
        /// Makes the given input device the default for every role (what "Set as default device"
        /// does in Windows sound settings). Returns true when the change was applied.
        /// </summary>
        public bool SetDefaultMicrophone(string deviceId)
        {
            // Single COM round-trip; callers refresh the IsDefault flags separately so the UI can
            // show the selection immediately (see RefreshDefaultFlags).
            return PolicyConfig.SetDefaultEndpoint(deviceId,
                PolicyConfig.RoleConsole, PolicyConfig.RoleMultimedia, PolicyConfig.RoleCommunications);
        }

        /// <summary>
        /// Re-reads which capture device is the Windows default and updates the IsDefault flags.
        /// Cheap, and it keeps the MMDevice wrappers, so selecting a device never forces the
        /// overlay to rebuild its rows.
        /// </summary>
        public bool RefreshDefaultFlags()
        {
            try
            {
                string? defaultId = null;
                try
                {
                    var defaultDevice = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Capture, NAudio.CoreAudioApi.Role.Multimedia);
                    defaultId = defaultDevice?.ID;
                    defaultDevice?.Dispose();
                }
                catch { }
                if (string.IsNullOrEmpty(defaultId))
                {
                    try
                    {
                        var commDevice = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Capture, NAudio.CoreAudioApi.Role.Communications);
                        defaultId = commDevice?.ID;
                        commDevice?.Dispose();
                    }
                    catch { }
                }

                if (string.Equals(_defaultDeviceId, defaultId, StringComparison.Ordinal)) return false;

                _defaultDeviceId = defaultId;
                foreach (var mic in _microphones.Values)
                {
                    mic.IsDefault = mic.DeviceId == defaultId;
                }
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Microphone] RefreshDefaultFlags error: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Get all connected microphone devices
        /// </summary>
        public IReadOnlyList<MicrophoneDevice> GetMicrophones()
        {
            // Return sorted: default first, then alphabetically
            return _microphones.Values
                .OrderByDescending(m => m.IsDefault)
                .ThenBy(m => m.FriendlyName)
                .ToList();
        }

        /// <summary>
        /// Get a specific microphone by device ID
        /// </summary>
        public MicrophoneDevice? GetMicrophone(string deviceId)
        {
            return _microphones.TryGetValue(deviceId, out var mic) ? mic : null;
        }

        /// <summary>
        /// Refresh device list - call when devices might have changed
        /// </summary>
        public void Refresh()
        {
            Initialize();
        }

        // ── Internals ─────────────────────────────────────────────────────────────

        private (Dictionary<string, MicrophoneDevice> Map, string? DefaultId) EnumerateDevices()
        {
            var map = new Dictionary<string, MicrophoneDevice>();
            string? defaultId = null;

            try
            {
                try
                {
                    var defaultDevice = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Capture, NAudio.CoreAudioApi.Role.Multimedia);
                    defaultId = defaultDevice?.ID;
                    defaultDevice?.Dispose();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Microphone] No default capture device: {ex.Message}");
                }
                if (string.IsNullOrEmpty(defaultId))
                {
                    try
                    {
                        var commDevice = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Capture, NAudio.CoreAudioApi.Role.Communications);
                        defaultId = commDevice?.ID;
                        commDevice?.Dispose();
                    }
                    catch { }
                }

                var devices = _deviceEnumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
                foreach (var device in devices)
                {
                    try
                    {
                        map[device.ID] = new MicrophoneDevice
                        {
                            DeviceId = device.ID,
                            FriendlyName = device.FriendlyName,
                            Device = device,
                            IsDefault = device.ID == defaultId
                        };
                    }
                    catch
                    {
                        // Skip devices we can't access
                        try { device.Dispose(); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Microphone] Device enumeration error: {ex.Message}");
            }

            return (map, defaultId);
        }

        private void AdoptDevices(Dictionary<string, MicrophoneDevice> map, string? defaultId)
        {
            DisposeDevices(_microphones);
            _microphones = map;
            _defaultDeviceId = defaultId;
        }

        public float GetPeakLevel(string? deviceId)
        {
            if (!string.IsNullOrEmpty(deviceId) && _microphones.TryGetValue(deviceId, out var mic))
            {
                return mic.GetPeakLevel();
            }
            if (!string.IsNullOrEmpty(_defaultDeviceId) && _microphones.TryGetValue(_defaultDeviceId, out var defMic))
            {
                return defMic.GetPeakLevel();
            }
            foreach (var m in _microphones.Values)
            {
                return m.GetPeakLevel();
            }
            return 0f;
        }

        private static void DisposeDevices(Dictionary<string, MicrophoneDevice> map)
        {
            foreach (var mic in map.Values)
            {
                try { mic.Device?.Dispose(); } catch { }
            }
            map.Clear();
        }

        private static string Fingerprint(Dictionary<string, MicrophoneDevice> map, string? defaultId)
        {
            // Only the device list itself matters here; the default device is tracked by
            // RefreshDefaultFlags so a selection change never triggers a full row rebuild.
            var parts = map.Values
                .OrderBy(m => m.DeviceId, StringComparer.OrdinalIgnoreCase)
                .Select(m => $"{m.DeviceId}|{m.FriendlyName}");
            return string.Join(";", parts);
        }

        public void Dispose()
        {
            DisposeDevices(_microphones);
            _deviceEnumerator?.Dispose();
        }

    }
}
