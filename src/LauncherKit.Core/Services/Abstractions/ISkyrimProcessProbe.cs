using LauncherKit.Core.Models;

namespace LauncherKit.Core.Services.Abstractions;

/// <summary>Finds the configured Skyrim game process started by one Play attempt.</summary>
public interface ISkyrimProcessProbe
{
	/// <summary>
	/// Returns the configured Skyrim game process descending from <paramref name="rootProcess"/> through
	/// <paramref name="loaderPath"/> and Mod Organizer, or <see langword="null"/> when there is no verified match.
	/// </summary>
	ISkyrimGameProcess? FindGame(ProcessIdentity rootProcess, SkyrimRelativePath loaderPath);
}

/// <summary>A verified game process retained for exit observation.</summary>
public interface ISkyrimGameProcess : IDisposable
{
	ProcessIdentity Identity { get; }

	/// <summary>Completes when the process exits or <paramref name="cancellationToken"/> is cancelled.</summary>
	Task WaitForExitAsync(CancellationToken cancellationToken);
}
