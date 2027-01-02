namespace LauncherKit.Infrastructure;

/// <summary>
/// Build edition of a launcher product, chosen from MSBuild (<c>LauncherEdition</c>) or NUKE
/// (<c>--launcher-edition</c>). It is compiled into the launcher and never switched at run time.
/// </summary>
public enum LauncherEdition
{
	Standard,
	Community,
}
