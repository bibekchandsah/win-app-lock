using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AppLock.Sync.Rtdb;

/// <summary>
/// A mirror of the parts of the Realtime Database the PC listens to. <c>put</c> replaces a subtree,
/// <c>patch</c> merges (objects merge key by key, everything else replaces), <c>cancel</c> removes.
/// Keeping this tiny and UI-free makes the merge rules testable without a network.
/// </summary>
public sealed class RtdbTree
{
    private JsonObject? _root = new();

    public JsonObject? Root => _root;

    public void Apply(RtdbEvent frame)
    {
        switch (frame.Kind)
        {
            case RtdbEventKind.Put:
                Set(frame.Path, frame.Data);
                break;
            case RtdbEventKind.Patch:
                if (frame.Data is { ValueKind: JsonValueKind.Object } patch) Merge(frame.Path, patch);
                break;
            case RtdbEventKind.Cancel:
                Set(frame.Path, null);
                break;
        }
    }

    /// <summary>Replaces (or deletes, when <paramref name="data"/> is null) the subtree at a path.</summary>
    public void Set(string path, JsonElement? data)
    {
        var keys = Split(path);

        if (keys.Count == 0)
        {
            _root = data is { ValueKind: JsonValueKind.Object } root ? Copy(root) : null;
            return;
        }

        _root ??= new JsonObject();
        var parent = _root;

        for (var i = 0; i < keys.Count - 1; i++)
        {
            if (parent[keys[i]] is not JsonObject child)
            {
                child = new JsonObject();
                parent[keys[i]] = child;
            }

            parent = child;
        }

        var leaf = keys[^1];
        if (data is null || data.Value.ValueKind == JsonValueKind.Null)
        {
            parent.Remove(leaf);
        }
        else
        {
            parent[leaf] = JsonNode.Parse(data.Value.GetRawText());
        }
    }

    /// <summary>The node at a path, or null when it is absent.</summary>
    public JsonNode? Get(string path)
    {
        JsonNode? node = _root;

        foreach (var key in Split(path))
        {
            if (node is not JsonObject obj) return null;
            node = obj[key];
            if (node is null) return null;
        }

        return node;
    }

    public string ToJsonString() => _root?.ToJsonString() ?? "null";

    private void Merge(string path, JsonElement patch)
    {
        foreach (var property in patch.EnumerateObject())
        {
            var childPath = string.IsNullOrEmpty(path) || path == "/"
                ? "/" + property.Name
                : path.TrimEnd('/') + "/" + property.Name;

            if (property.Value.ValueKind == JsonValueKind.Object) Merge(childPath, property.Value);
            else Set(childPath, property.Value);
        }
    }

    private static JsonObject Copy(JsonElement element) =>
        (JsonObject)JsonNode.Parse(element.GetRawText())!;

    private static List<string> Split(string path)
    {
        var keys = new List<string>();
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries)) keys.Add(part);
        return keys;
    }
}
