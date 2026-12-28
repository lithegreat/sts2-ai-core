using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;

namespace Sts2Rl.Inference.SpireNet;

public enum SnmLoadState
{
    Ready,
    Pending,
    Failed,
}

public readonly record struct SnmHeaderInfo(int CatalogHash, int ResetFlags);

/// <summary>
/// Process-wide, thread-safe read-only cache of loaded <see cref="SpireNetModel"/> instances shared
/// across co-installed mods (e.g. <c>Sts2AiAutoPlay</c> and <c>Sts2AiTeammate</c>) in the same
/// <c>AssemblyLoadContext</c>.
///
/// <see cref="SpireNetModel.Predict(SpireNetFrame, ReadOnlySpan{int})"/> is stateless and thread-safe,
/// so sharing a single parsed <c>COOP.snm</c> instance avoids ~40 MB duplicate memory and duplicate load latency.
/// </summary>
public static class SharedSnmModelCache
{
    private const uint SnmMagic = 0x314D4E53; // "SNM1"
    private const uint SnmVersion = 1;

    private static readonly object Sync = new();
    private static readonly Dictionary<string, SpireNetModel> Models = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Task<SpireNetModel>> InFlight = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (string Error, long RetryAfterMs)> Failures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Builds a canonical cache key so co-installed mods reading the same ModStorage asset
    /// (for example <c>Sts2AiAutoPlay</c>'s <c>models/COOP.snm</c>) share one loaded instance.
    /// </summary>
    public static string MakeKey(string storageModId, bool fromUserData, string relativePath)
    {
        string normalizedPath = (relativePath ?? string.Empty).Replace('\\', '/').TrimStart('/');
        return $"{storageModId}:{(fromUserData ? "user" : "mod")}:{normalizedPath}";
    }

    /// <summary>
    /// Parses only the small JSON header of an <c>.snm</c> payload to extract <c>catalog_hash</c> and
    /// <c>reset_flags</c> without unpacking any weight tensors.
    /// </summary>
    public static bool TryPeekHeader(ReadOnlySpan<byte> bytes, out SnmHeaderInfo header)
    {
        header = default;
        if (bytes.Length < 12)
        {
            return false;
        }
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(0, 4));
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(4, 4));
        int metaLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(8, 4));
        if (magic != SnmMagic || version != SnmVersion || metaLen <= 0 || 12 + metaLen > bytes.Length)
        {
            return false;
        }
        try
        {
            var reader = new Utf8JsonReader(bytes.Slice(12, metaLen));
            using JsonDocument doc = JsonDocument.ParseValue(ref reader);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("catalog_hash", out JsonElement ch) || !ch.TryGetInt32(out int catalogHash))
            {
                return false;
            }
            int resetFlags = root.TryGetProperty("reset_flags", out JsonElement rf) && rf.TryGetInt32(out int parsedRf)
                ? parsedRf
                : 0;
            header = new SnmHeaderInfo(catalogHash, resetFlags);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryGetCached(string key, out SpireNetModel? model)
    {
        lock (Sync)
        {
            return Models.TryGetValue(key, out model);
        }
    }

    /// <summary>
    /// Retrieves a cached model or starts/joins a single shared background parse task for <paramref name="key"/>.
    /// When <paramref name="wait"/> is false, returns <see cref="SnmLoadState.Pending"/> until ready without
    /// blocking the main game frame.
    /// </summary>
    public static SnmLoadState TryGetOrStartLoad(
        string key,
        Func<byte[]?> readBytes,
        out SpireNetModel? model,
        out string error,
        bool wait = false,
        long nowMs = 0,
        long retryBackoffMs = 5000)
        => TryGetOrStartLoad(key, readBytes, SpireNetModel.LoadFromBytes, out model, out error, wait, nowMs, retryBackoffMs);

    internal static SnmLoadState TryGetOrStartLoad(
        string key,
        Func<byte[]?> readBytes,
        Func<byte[], SpireNetModel> loader,
        out SpireNetModel? model,
        out string error,
        bool wait = false,
        long nowMs = 0,
        long retryBackoffMs = 5000)
    {
        ArgumentNullException.ThrowIfNull(readBytes);
        ArgumentNullException.ThrowIfNull(loader);

        model = null;
        error = string.Empty;
        Task<SpireNetModel>? task = null;
        bool needRead = false;

        lock (Sync)
        {
            if (Models.TryGetValue(key, out SpireNetModel? cached))
            {
                model = cached;
                return SnmLoadState.Ready;
            }
            if (!wait && Failures.TryGetValue(key, out (string Error, long RetryAfterMs) prevFail) && nowMs < prevFail.RetryAfterMs)
            {
                error = prevFail.Error;
                return SnmLoadState.Failed;
            }
            if (!InFlight.TryGetValue(key, out task))
            {
                needRead = true;
            }
        }

        if (needRead)
        {
            byte[]? bytes;
            try
            {
                bytes = readBytes();
            }
            catch (Exception ex)
            {
                error = $"Failed reading model '{key}': {ex.Message}";
                RecordFailure(key, error, nowMs, retryBackoffMs);
                return SnmLoadState.Failed;
            }

            if (bytes == null || bytes.Length == 0)
            {
                error = $"Empty model file '{key}'";
                RecordFailure(key, error, nowMs, retryBackoffMs);
                return SnmLoadState.Failed;
            }

            lock (Sync)
            {
                if (Models.TryGetValue(key, out SpireNetModel? cached))
                {
                    model = cached;
                    return SnmLoadState.Ready;
                }
                if (!InFlight.TryGetValue(key, out task))
                {
                    byte[] payload = bytes;
                    task = Task.Run(() => loader(payload));
                    InFlight[key] = task;
                }
            }
        }

        if (!task!.IsCompleted)
        {
            if (!wait)
            {
                return SnmLoadState.Pending;
            }
            try
            {
                task.Wait();
            }
            catch
            {
                // Handled uniformly below via task.IsFaulted.
            }
        }

        lock (Sync)
        {
            if (InFlight.TryGetValue(key, out Task<SpireNetModel>? current) && ReferenceEquals(current, task))
            {
                InFlight.Remove(key);
            }
            if (task.IsCompletedSuccessfully)
            {
                SpireNetModel loaded = task.Result;
                Models[key] = loaded;
                Failures.Remove(key);
                model = loaded;
                return SnmLoadState.Ready;
            }
            if (Models.TryGetValue(key, out SpireNetModel? alreadyCached))
            {
                model = alreadyCached;
                return SnmLoadState.Ready;
            }
            error = task.Exception?.GetBaseException().Message ?? "Model load canceled";
            Failures[key] = (error, nowMs + Math.Max(0, retryBackoffMs));
            return SnmLoadState.Failed;
        }
    }

    internal static void ClearForTests()
    {
        lock (Sync)
        {
            Models.Clear();
            InFlight.Clear();
            Failures.Clear();
        }
    }

    private static void RecordFailure(string key, string error, long nowMs, long retryBackoffMs)
    {
        lock (Sync)
        {
            Failures[key] = (error, nowMs + Math.Max(0, retryBackoffMs));
        }
    }
}
