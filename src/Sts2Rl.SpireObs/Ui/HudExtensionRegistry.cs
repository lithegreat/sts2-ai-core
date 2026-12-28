using System;
using System.Collections.Generic;
using Godot;
using Sts2Rl.Inference;

namespace Sts2Rl.SpireObs.Ui;

/// <summary>
/// Allows add-on mods (such as Sts2AiTeammate) to embed a collapsible control section directly inside
/// Sts2AiAutoPlay's unified in-run HUD without circular assembly dependencies.
/// </summary>
public interface IHostHudExtension
{
    string Id { get; }
    Control BuildControl();
    void OnHostThemeChanged(HudStyle style, string language);
    void OnHostCompactChanged(bool compact) { }
}

public static class HudExtensionRegistry
{
    private static readonly object Sync = new();
    private static readonly List<IHostHudExtension> Extensions = new(4);

    public static event Action? Changed;

    public static void Register(IHostHudExtension extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        lock (Sync)
        {
            for (int i = 0; i < Extensions.Count; i++)
            {
                if (string.Equals(Extensions[i].Id, extension.Id, StringComparison.Ordinal))
                {
                    Extensions[i] = extension;
                    goto Notify;
                }
            }
            Extensions.Add(extension);
        }
    Notify:
        NotifyChangedSafe();
    }

    public static void Unregister(string id)
    {
        bool removed = false;
        lock (Sync)
        {
            for (int i = Extensions.Count - 1; i >= 0; i--)
            {
                if (string.Equals(Extensions[i].Id, id, StringComparison.Ordinal))
                {
                    Extensions.RemoveAt(i);
                    removed = true;
                }
            }
        }
        if (removed)
        {
            NotifyChangedSafe();
        }
    }

    private static void NotifyChangedSafe()
    {
        Action? handlers = Changed;
        if (handlers == null)
        {
            return;
        }
        foreach (Delegate d in handlers.GetInvocationList())
        {
            try
            {
                ((Action)d)();
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[Sts2Rl.SpireObs] HudExtensionRegistry.Changed listener failed: {ex.Message}");
            }
        }
    }

    public static IHostHudExtension[] Snapshot()
    {
        lock (Sync)
        {
            return Extensions.ToArray();
        }
    }
}
