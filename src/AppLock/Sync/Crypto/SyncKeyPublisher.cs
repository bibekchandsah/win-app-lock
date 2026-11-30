using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Sync.Rtdb;

namespace AppLock.Sync.Crypto;

/// <summary>
/// Publishes the wrapped key slots the dashboard needs to read encrypted data (spec sections 6 and 7).
/// Only wrapped blobs and the KDF parameters cross the wire; the Sync Master Key never does.
/// </summary>
public static class SyncKeyPublisher
{
    public static Dictionary<string, object> KdfNode(SyncKdfParams kdf) => new()
    {
        ["alg"] = kdf.Alg,
        ["m"] = kdf.M,
        ["t"] = kdf.T,
        ["p"] = kdf.P,
        ["salt"] = kdf.Salt,
    };

    public static Dictionary<string, object> EnvelopeNode(SyncEnvelope envelope) => new()
    {
        ["v"] = envelope.V,
        ["n"] = envelope.N,
        ["c"] = envelope.C,
    };

    public static string KdfPath(string uid) => $"users/{uid}/crypto/kdf";

    /// <summary>Uploads the KDF parameters, both slots and the verifier under <c>users/{uid}/crypto</c>.</summary>
    public static async Task PublishAsync(
        IRtdbClient rtdb,
        string uid,
        SyncKeySetup setup,
        CancellationToken ct = default)
    {
        await rtdb.PutAsync(KdfPath(uid), KdfNode(setup.Kdf), ct).ConfigureAwait(false);
        await rtdb.PutAsync(SyncKeySlots.PassSlotPath(uid), EnvelopeNode(setup.PassSlot), ct).ConfigureAwait(false);
        await rtdb.PutAsync(SyncKeySlots.RecoverySlotPath(uid), EnvelopeNode(setup.RecoverySlot), ct)
            .ConfigureAwait(false);
        await rtdb.PutAsync(SyncKeySlots.VerifierPath(uid), EnvelopeNode(setup.Verifier), ct).ConfigureAwait(false);
    }
}
