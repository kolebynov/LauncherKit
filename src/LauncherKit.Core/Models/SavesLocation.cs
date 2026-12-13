namespace LauncherKit.Core.Models;

/// <summary>Where the game of the selected Mod Organizer profile reads and writes saves.</summary>
/// <param name="Profile">The selected profile.</param>
/// <param name="Directory">
/// The profile's <c>saves</c> directory with local saves, otherwise the shared
/// <c>Documents\My Games\Skyrim Special Edition\Saves</c> directory. It may not exist.
/// </param>
/// <param name="IsLocal">Whether the profile has local saves (<c>[General] LocalSaves=true</c>).</param>
public sealed record SavesLocation(string Profile, string Directory, bool IsLocal);
