using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Media;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AppLock.Services.Audio;

public sealed record PcRingResult(bool Ok, string Message);

/// <summary>
/// Rings this PC once on its internal speaker. It remembers the current default speaker, the
/// internal speaker volume and mute state, switches to the internal speaker at 100%, plays a
/// short ring pattern, then puts both speakers back the way they were.
/// </summary>
public static class PcRingService
{
    public static readonly TimeSpan RingDuration = TimeSpan.FromSeconds(5);

    public static async Task<PcRingResult> RingAsync(CancellationToken ct = default)
    {
        SpeakerVolumeService? speakers = null;
        SpeakerDevice? internalSpeaker = null;
        SpeakerDevice? previousDefault = null;
        float savedVolume = 100f;
        bool savedMuted = false;
        bool switched = false;
        bool changed = false;

        try
        {
            speakers = new SpeakerVolumeService();
            if (!speakers.Initialize()) return new PcRingResult(false, "This PC has no speaker to ring.");

            var devices = speakers.GetSpeakers();
            previousDefault = devices.FirstOrDefault(device => device.IsDefault);
            internalSpeaker = SelectInternalSpeaker(devices);

            if (internalSpeaker is null) return new PcRingResult(false, "This PC has no internal speaker to ring.");

            savedVolume = internalSpeaker.GetVolume();
            savedMuted = internalSpeaker.IsMuted();

            if (previousDefault is null ||
                !string.Equals(previousDefault.DeviceId, internalSpeaker.DeviceId, StringComparison.Ordinal))
            {
                if (!speakers.SetDefaultSpeaker(internalSpeaker.DeviceId))
                {
                    return new PcRingResult(false, "Windows refused to switch to the internal speaker.");
                }

                switched = true;
                await Task.Delay(250, ct).ConfigureAwait(false);
            }

            internalSpeaker.SetVolume(100f);
            internalSpeaker.SetMute(false);
            changed = true;
            await Task.Delay(150, ct).ConfigureAwait(false);

            await PlayRingAsync(RingDuration, ct).ConfigureAwait(false);

            return new PcRingResult(true,
                $"The PC rang for {RingDuration.TotalSeconds:0} seconds. The previous speaker and volume are back.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Ring] {ex.Message}");
            return new PcRingResult(false, "The PC could not ring.");
        }
        finally
        {
            if (changed && internalSpeaker is not null)
            {
                try { internalSpeaker.SetVolume(savedVolume); } catch { }
                try { internalSpeaker.SetMute(savedMuted); } catch { }
            }

            if (switched && previousDefault is not null && speakers is not null)
            {
                try { speakers.SetDefaultSpeaker(previousDefault.DeviceId); } catch { }
            }

            try { speakers?.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// Picks the build-in speaker from the same playback list the volume mixer and the Island use:
    /// prefer names with speaker / Realtek / built-in, and skip HDMI, USB, Bluetooth and headset outputs.
    /// </summary>
    private static SpeakerDevice? SelectInternalSpeaker(IReadOnlyList<SpeakerDevice> devices)
    {
        if (devices.Count == 0) return null;

        string[] excluded =
        {
            "bluetooth", "hands-free", "hands free", "headset", "headphone", "usb", "hdmi", "display",
            "monitor", "nvidia", "amd", "digital", "optical", "spdif", "line out", "virtual",
            "remote audio", "airpods",
        };

        SpeakerDevice? best = null;
        int bestScore = int.MinValue;

        foreach (var device in devices)
        {
            var name = (device.FriendlyName ?? string.Empty).ToLowerInvariant();
            if (excluded.Any(token => name.Contains(token, StringComparison.Ordinal))) continue;

            int score = 0;
            if (name.Contains("speaker", StringComparison.Ordinal)) score += 4;
            if (name.Contains("realtek", StringComparison.Ordinal)) score += 3;
            if (name.Contains("internal", StringComparison.Ordinal)) score += 3;
            if (name.Contains("built-in", StringComparison.Ordinal) ||
                name.Contains("built in", StringComparison.Ordinal)) score += 3;
            if (name.Contains("conexant", StringComparison.Ordinal) ||
                name.Contains("synaptics", StringComparison.Ordinal) ||
                name.Contains("cirrus", StringComparison.Ordinal) ||
                name.Contains("sst", StringComparison.Ordinal)) score += 1;
            if (device.IsDefault) score += 1;

            if (score > bestScore)
            {
                bestScore = score;
                best = device;
            }
        }

        return best ?? devices.FirstOrDefault(device => device.IsDefault) ?? devices[0];
    }

    private static async Task PlayRingAsync(TimeSpan duration, CancellationToken ct)
    {
        var wav = BuildRingWav();
        using var stream = new MemoryStream(wav, writable: false);
        using var player = new SoundPlayer(stream);
        player.Load();
        player.PlayLooping();

        try
        {
            await Task.Delay(duration, ct).ConfigureAwait(false);
        }
        finally
        {
            try { player.Stop(); } catch { }
        }
    }

    /// <summary>A 1.2-second two-tone ring pattern as a 16-bit mono WAV, looped while ringing.</summary>
    private static byte[] BuildRingWav()
    {
        const int sampleRate = 44100;
        const int cycleMs = 1200;
        const int pulseMs = 400;
        int totalSamples = sampleRate * cycleMs / 1000;
        var samples = new short[totalSamples];

        for (int i = 0; i < totalSamples; i++)
        {
            double ms = i * 1000.0 / sampleRate;
            double frequency;
            double position;

            if (ms < 400)
            {
                frequency = 880;
                position = ms;
            }
            else if (ms >= 600 && ms < 1000)
            {
                frequency = 1100;
                position = ms - 600;
            }
            else
            {
                continue;
            }

            double fade = Math.Min(1.0, Math.Min(position, pulseMs - position) / 12.0);
            if (fade <= 0) continue;

            samples[i] = (short)(Math.Sin(2 * Math.PI * frequency * position / 1000.0) * fade * 0.65 * short.MaxValue);
        }

        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            int dataBytes = samples.Length * 2;
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + dataBytes);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1); // PCM
            writer.Write((short)1); // mono
            writer.Write(sampleRate);
            writer.Write(sampleRate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataBytes);
            foreach (short sample in samples) writer.Write(sample);
        }

        return stream.ToArray();
    }
}
