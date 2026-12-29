namespace Sts2Rl.Inference;

/// <summary>
/// Compile-time single source of truth for cross-mod identifiers, shared asset paths, and Harmony IDs
/// used by both <c>Sts2AiAutoPlay</c> (host) and <c>Sts2AiTeammate</c> (add-on).
/// Keeping these constants here prevents string drift between the two repositories.
/// </summary>
public static class SharedModContract
{
    public const string AutoPlayModId = "Sts2AiAutoPlay";
    public const string TeammateModId = "Sts2AiTeammate";
    public const string SharedObsHarmonyId = "sts2rl.spireobs.capture";

    public const string VocabAssetPath = "data/spirenet/vocab.json";
    public const string EnglishLocalizationAssetPath = "data/spirenet/fair-localization-eng.json";
    public const string BlacklistFileName = "blacklist.json";
    public const int DefaultCatalogHash = -1799481386;
}
