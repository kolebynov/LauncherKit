using LauncherKit.Infrastructure;

namespace LauncherKit.Core.Feed;

/// <summary>
/// Canonical edition keys of the feed's launcher downloads map: the exact <see cref="LauncherEdition"/> names.
/// </summary>
internal static class LauncherEditionKeys
{
	public const string Standard = nameof(LauncherEdition.Standard);
	public const string Community = nameof(LauncherEdition.Community);

	public static bool IsKnown(string? key) => key is Standard or Community;

	public static string For(LauncherEdition edition) => edition switch
	{
		LauncherEdition.Standard => Standard,
		LauncherEdition.Community => Community,
		_ => throw new ArgumentOutOfRangeException(nameof(edition), edition, "Unknown launcher edition."),
	};
}
