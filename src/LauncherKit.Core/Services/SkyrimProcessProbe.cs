using Microsoft.Extensions.Options;
using LauncherKit.Core.Models;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Infrastructure;

namespace LauncherKit.Core.Services;

internal sealed class SkyrimProcessProbe : ISkyrimProcessProbe
{
	private const string GameExecutableName = "SkyrimSE.exe";
	private const string ModOrganizerExecutableName = "ModOrganizer.exe";

	private readonly IWindowsProcessSnapshotSource _snapshotSource;
	private readonly string? _skyrimDirectory;
	private readonly string? _gameExecutablePath;
	private readonly string? _modOrganizerExecutablePath;
	private readonly string? _cmdExecutablePath;

	public SkyrimProcessProbe(IOptionsSnapshot<AppSettings> appSettings, IOptions<LauncherProductOptions> product,
		IWindowsProcessSnapshotSource snapshotSource)
	{
		_snapshotSource = snapshotSource;
		var skyrimDirectory = appSettings.Value.SkyrimDirectory;
		if (string.IsNullOrEmpty(skyrimDirectory))
		{
			return;
		}

		var modOrganizerDirectory = appSettings.Value.GetModOrganizerDirectory(product.Value);
		if (string.IsNullOrEmpty(modOrganizerDirectory))
		{
			return;
		}

		_skyrimDirectory = Path.GetFullPath(skyrimDirectory);
		_gameExecutablePath = Path.Combine(_skyrimDirectory, GameExecutableName);
		_modOrganizerExecutablePath = Path.GetFullPath(Path.Combine(modOrganizerDirectory, ModOrganizerExecutableName));
		_cmdExecutablePath = Path.GetFullPath(
			Path.Combine(Environment.ExpandEnvironmentVariables("%windir%"), "System32", "cmd.exe"));
	}

	public ISkyrimGameProcess? FindGame(ProcessIdentity rootProcess, SkyrimRelativePath loaderPath)
	{
		if (_skyrimDirectory is null || _gameExecutablePath is null || _modOrganizerExecutablePath is null ||
			_cmdExecutablePath is null || rootProcess.ProcessId <= 0)
		{
			return null;
		}

		var expectedProgramPath = loaderPath.ToAbsolute(_skyrimDirectory);
		var entries = _snapshotSource.GetProcessEntries();
		if (entries.Count == 0)
		{
			return null;
		}

		var entriesByProcessId = new Dictionary<int, WindowsProcessEntry>(entries.Count);
		foreach (var entry in entries)
		{
			entriesByProcessId.TryAdd(entry.ProcessId, entry);
		}

		foreach (var candidate in entries)
		{
			if (!string.Equals(candidate.ExecutableName, GameExecutableName, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			if (TryMatchChain(candidate, entriesByProcessId, rootProcess, expectedProgramPath) is not { } gameDetails)
			{
				continue;
			}

			var game = _snapshotSource.TryOpenGameProcess(candidate.ProcessId, gameDetails.CreationTimeUtc,
				_gameExecutablePath);
			if (game is not null)
			{
				return game;
			}
		}

		return null;
	}

	private WindowsProcessDetails? TryMatchChain(WindowsProcessEntry candidate,
		IReadOnlyDictionary<int, WindowsProcessEntry> entriesByProcessId, ProcessIdentity rootProcess,
		string expectedProgramPath)
	{
		var candidateDetails = _snapshotSource.TryGetProcessDetails(candidate.ProcessId);
		if (candidateDetails is not { } gameDetails ||
			!string.Equals(gameDetails.ImagePath, _gameExecutablePath, StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}

		var currentEntry = candidate;
		var currentDetails = gameDetails;
		var visited = new HashSet<int>();
		var foundProgram = PathsEqual(currentDetails.ImagePath, expectedProgramPath);
		var foundModOrganizer = PathsEqual(currentDetails.ImagePath, _modOrganizerExecutablePath);

		while (true)
		{
			// Reaching the exact launched root proves this chain belongs to the current attempt; a different creation
			// time means the process ID was reused and the original root is gone.
			if (currentEntry.ProcessId == rootProcess.ProcessId)
			{
				if (currentDetails.CreationTimeUtc != rootProcess.CreationTimeUtc ||
					!IsExpectedRootImage(currentDetails.ImagePath))
				{
					return null;
				}

				return foundProgram && foundModOrganizer ? gameDetails : null;
			}

			if (!visited.Add(currentEntry.ProcessId) ||
				currentEntry.ParentProcessId <= 0 ||
				!entriesByProcessId.TryGetValue(currentEntry.ParentProcessId, out var parentEntry) ||
				visited.Contains(parentEntry.ProcessId))
			{
				return null;
			}

			var parentDetails = _snapshotSource.TryGetProcessDetails(parentEntry.ProcessId);
			if (parentDetails is not { } parent ||
				parent.CreationTimeUtc > currentDetails.CreationTimeUtc)
			{
				return null;
			}

			if (PathsEqual(parent.ImagePath, expectedProgramPath))
			{
				foundProgram = true;
			}

			if (PathsEqual(parent.ImagePath, _modOrganizerExecutablePath))
			{
				foundModOrganizer = true;
			}

			currentEntry = parentEntry;
			currentDetails = parent;
		}
	}

	private bool IsExpectedRootImage(string imagePath) =>
		PathsEqual(imagePath, _modOrganizerExecutablePath) || PathsEqual(imagePath, _cmdExecutablePath);

	private static bool PathsEqual(string? first, string? second) =>
		string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
}
