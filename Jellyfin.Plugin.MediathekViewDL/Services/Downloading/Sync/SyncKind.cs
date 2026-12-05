namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Sync;

/// <summary>
/// What the comparison of two language versions found.
/// </summary>
public enum SyncKind
{
    /// <summary>Not enough scene cuts to tell, or no picture to compare.</summary>
    Unknown,

    /// <summary>One shift fits the whole film: the other version's audio can be placed next to the reference video.</summary>
    Constant,

    /// <summary>The versions are cut differently: no single shift fits.</summary>
    DifferentEdit,
}
