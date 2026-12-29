namespace Sts2Rl.Inference;

/// <summary>
/// Semantic ABI contract version for the shared <c>Sts2Rl.Inference</c> / <c>Sts2Rl.SpireObs</c> core
/// consumed side-by-side by <c>Sts2AiAutoPlay</c> and add-on mods such as <c>Sts2AiTeammate</c>.
///
/// Compatibility rules:
///   - Increment <see cref="Minor"/> for strictly additive, backwards-compatible public API additions.
///   - Increment <see cref="Major"/> only for breaking ABI changes (which require synchronized releases).
/// </summary>
public static class CoreApiVersion
{
    public const int Major = 1;
    public const int Minor = 3;

    public static string Display => $"{Major}.{Minor}";

    /// <summary>
    /// Returns true when this loaded core satisfies a consumer's required major ABI version and minimum minor version.
    /// </summary>
    public static bool Supports(int requiredMajor, int minMinor = 0)
        => Major == requiredMajor && Minor >= minMinor;
}
