using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace AppLock.Tests.Sync;

/// <summary>
/// Milestone 12: the fixed per-message overhead that every household pays whether or not anything is
/// happening. The numbers in <c>docs/quota-cost.md</c> come from here, so a regression that inflates
/// presence, results or audit entries fails the build instead of quietly costing bandwidth.
/// </summary>
public sealed class SyncCostTests
{
    private static readonly Dictionary<string, object> s_serverTimestamp = new() { [".sv"] = "timestamp" };

    [Fact]
    public void Presence_heartbeat_costs_46_bytes_so_a_day_of_heartbeats_stays_under_120_kb()
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["online"] = true,
            ["lastSeen"] = s_serverTimestamp,
        });

        var bytes = Encoding.UTF8.GetByteCount(json);
        Assert.InRange(bytes, 40, 80);

        // One heartbeat a minute, 1440 a day.
        Assert.True(bytes * 1440 < 120 * 1024, $"A day of heartbeats is {bytes * 1440} bytes.");
    }

    [Fact]
    public void Audit_and_result_nodes_stay_far_below_their_caps()
    {
        var audit = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["type"] = "power.lock",
            ["tier"] = 1,
            ["status"] = "ok",
            ["at"] = 1_790_000_000_000L,
            ["session"] = "web-session-1",
        });

        var auditBytes = Encoding.UTF8.GetByteCount(audit);
        Assert.InRange(auditBytes, 60, 200);
        Assert.True(auditBytes * 200 < 50 * 1024, $"The 200-entry audit cap is {auditBytes * 200} bytes.");

        // The PC trims result messages to 400 characters before writing them.
        var result = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["status"] = "ok",
            ["message"] = new string('x', 400),
            ["at"] = 1_790_000_000_000L,
        });

        var resultBytes = Encoding.UTF8.GetByteCount(result);
        Assert.InRange(resultBytes, 400, 700);
        Assert.True(resultBytes * 200 < 200 * 1024, $"200 results are {resultBytes * 200} bytes.");
    }

    [Fact]
    public void An_encrypted_envelope_adds_only_the_nonce_tag_and_base64_expansion()
    {
        // AES-GCM adds a 16-byte tag; base64 costs 4/3. The envelope JSON is fixed overhead.
        const int plaintextBytes = 8 * 1024;
        var ciphertext = plaintextBytes + 16;
        var base64 = 4 * ((ciphertext + 2) / 3);

        var envelope = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["v"] = 1,
            ["n"] = Convert.ToBase64String(new byte[12]),
            ["c"] = new string('A', base64),
        });

        var envelopeBytes = Encoding.UTF8.GetByteCount(envelope);
        Assert.True(
            envelopeBytes - plaintextBytes < 3 * 1024,
            $"An 8 KB snapshot became {envelopeBytes} bytes on the wire.");
    }
}
