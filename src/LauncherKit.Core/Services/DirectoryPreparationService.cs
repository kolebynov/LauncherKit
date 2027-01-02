using System.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using R3;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Core.Utils;
using LauncherKit.Infrastructure;

namespace LauncherKit.Core.Services;

/// <inheritdoc cref="IDirectoryPreparationService"/>
/// <remarks>
/// Registered as a singleton: configured and chosen directory validation and <see cref="StartupFailures"/> are guarded
/// by one lock, while rejection callbacks run outside it.
/// </remarks>
public sealed class DirectoryPreparationService : IDirectoryPreparationService, IDisposable
{
	private readonly IFileSystemUtils _fileSystemUtils;
	private readonly LauncherProductOptions _product;
	private readonly ISkyrimInstallationChecker _skyrimInstallationChecker;
	private readonly ILogger<DirectoryPreparationService> _logger;
	private readonly Subject<IReadOnlyList<DirectoryFailure>> _chosenDirectoriesRejected = new();
	private readonly Lock _lock = new();
	private IReadOnlyList<DirectoryFailure> _startupFailures = [];

	public DirectoryPreparationService(IFileSystemUtils fileSystemUtils, IOptions<LauncherProductOptions> product,
		ISkyrimInstallationChecker skyrimInstallationChecker, ILogger<DirectoryPreparationService> logger)
	{
		_fileSystemUtils = fileSystemUtils;
		_product = product.Value;
		_skyrimInstallationChecker = skyrimInstallationChecker;
		_logger = logger;
	}

	public IReadOnlyList<DirectoryFailure> StartupFailures
	{
		get
		{
			lock (_lock)
			{
				return _startupFailures;
			}
		}
	}

	public Observable<IReadOnlyList<DirectoryFailure>> ChosenDirectoriesRejected => _chosenDirectoriesRejected;

	public DirectoryPreparationResult PrepareConfiguredDirectories(AppSettings settings)
	{
		ArgumentNullException.ThrowIfNull(settings);
		lock (_lock)
		{
			var failures = new List<DirectoryFailure>();
			PrepareConfiguredSkyrimDirectory(settings, failures);
			PrepareConfiguredAppDataDirectory(settings, failures);
			_startupFailures = failures.Count == 0 ? [] : failures.ToArray();
			return ToResult(failures);
		}
	}

	public DirectoryPreparationResult PrepareChosenDirectories(string? skyrimDirectory, string? appDataDirectory)
	{
		List<DirectoryFailure> failures;
		lock (_lock)
		{
			failures = new List<DirectoryFailure>();
			if (!string.IsNullOrEmpty(skyrimDirectory))
			{
				if (!TryGetFullPath(skyrimDirectory, out var fullSkyrimDirectory))
				{
					failures.Add(new DirectoryFailure(DirectorySetting.SkyrimDirectory, skyrimDirectory));
				}
				else if (TryCheckSkyrimInstallation(fullSkyrimDirectory, failures))
				{
					TryPrepareSkyrimDirectory(fullSkyrimDirectory, failures);
				}
			}

			if (!string.IsNullOrEmpty(appDataDirectory))
			{
				TryPrepareAppDataDirectory(appDataDirectory, failures);
			}
		}

		if (failures.Count == 0)
		{
			return DirectoryPreparationResult.Success.Instance;
		}

		var failed = new DirectoryPreparationResult.Failed(failures.ToArray());
		_chosenDirectoriesRejected.OnNext(failed.Failures);
		return failed;
	}

	public void Dispose() => _chosenDirectoriesRejected.Dispose();

	private void PrepareConfiguredSkyrimDirectory(AppSettings settings, List<DirectoryFailure> failures)
	{
		if (string.IsNullOrEmpty(settings.SkyrimDirectory))
		{
			return;
		}

		if (!TryGetFullPath(settings.SkyrimDirectory, out var skyrimDirectory))
		{
			failures.Add(new DirectoryFailure(DirectorySetting.SkyrimDirectory, settings.SkyrimDirectory));
			settings.SkyrimDirectory = null;
			return;
		}

		settings.SkyrimDirectory = skyrimDirectory;
		if (!TryPrepareSkyrimDirectory(skyrimDirectory, failures))
		{
			settings.SkyrimDirectory = null;
		}
	}

	private void PrepareConfiguredAppDataDirectory(AppSettings settings, List<DirectoryFailure> failures)
	{
		if (string.IsNullOrEmpty(settings.AppDataDirectory))
		{
			return;
		}

		if (!TryPrepareAppDataDirectory(settings.AppDataDirectory, failures))
		{
			settings.AppDataDirectory = null;
		}
	}

	/// <summary>
	/// Ensures the Skyrim directory and its local data folder. Configured paths skip the installation check so a saved
	/// folder opens Home; <see cref="PrepareChosenDirectories"/> checks chosen paths before calling this.
	/// </summary>
	private bool TryPrepareSkyrimDirectory(string skyrimDirectory, List<DirectoryFailure> failures)
	{
		if (!TryEnsureDirectory(DirectorySetting.SkyrimDirectory, skyrimDirectory, failures))
		{
			return false;
		}

		var localDataDirectory = Path.Combine(skyrimDirectory, _product.SkyrimDataDirectoryName);
		return TryEnsureDirectory(DirectorySetting.SkyrimDirectory, localDataDirectory, failures);
	}

	/// <summary>
	/// Checks a user-chosen Skyrim directory before preparing it: another version is rejected in both editions, while
	/// a missing executable is rejected only in Community and accepted as an installation target in Standard.
	/// </summary>
	private bool TryCheckSkyrimInstallation(string skyrimDirectory, List<DirectoryFailure> failures)
	{
		DirectoryFailure? failure = _skyrimInstallationChecker.CheckSkyrimInstallation(skyrimDirectory) switch
		{
			SkyrimInstallationCheckResult.Installed => (DirectoryFailure?)null,
			SkyrimInstallationCheckResult.Missing(var requiredVersion)
				when _product.Edition == LauncherEdition.Community => new DirectoryFailure(
					DirectorySetting.SkyrimDirectory, skyrimDirectory,
					new DirectoryFailureReason.SkyrimMissing(requiredVersion)),
			SkyrimInstallationCheckResult.Missing => null,
			SkyrimInstallationCheckResult.VersionMismatch(var detectedVersion, var requiredVersion) => new DirectoryFailure(
				DirectorySetting.SkyrimDirectory, skyrimDirectory,
				new DirectoryFailureReason.SkyrimVersionMismatch(detectedVersion, requiredVersion)),
		};
		if (failure is null)
		{
			return true;
		}

		failures.Add(failure);
		return false;
	}

	private bool TryPrepareAppDataDirectory(string appDataDirectory, List<DirectoryFailure> failures)
	{
		if (!TryEnsureDirectory(DirectorySetting.AppDataDirectory, appDataDirectory, failures))
		{
			return false;
		}

		var appSettings = new AppSettings { AppDataDirectory = appDataDirectory };
		var downloadsDirectory = appSettings.GetDownloadsDirectory()!;
		var tempDirectory = appSettings.GetTempDataDirectory()!;
		var downloadsPrepared = TryEnsureDirectory(DirectorySetting.AppDataDirectory, downloadsDirectory, failures);
		var tempPrepared = TryEnsureDirectory(DirectorySetting.AppDataDirectory, tempDirectory, failures);
		return downloadsPrepared && tempPrepared;
	}

	private bool TryGetFullPath(string path, out string fullPath)
	{
		try
		{
			fullPath = _fileSystemUtils.GetFullPath(path, Environment.CurrentDirectory);
			return true;
		}
		catch (Exception e) when (IsExpectedDirectoryFailure(e))
		{
			_logger.LogWarning(e, "Failed to resolve the Skyrim directory path {Directory}", path);
			fullPath = path;
			return false;
		}
	}

	private bool TryEnsureDirectory(DirectorySetting setting, string directory, List<DirectoryFailure> failures)
	{
		try
		{
			_fileSystemUtils.EnsureDirectoryExists(directory);
			return true;
		}
		catch (Exception e) when (IsExpectedDirectoryFailure(e))
		{
			_logger.LogWarning(e, "Failed to prepare the {Setting} directory {Directory}", setting.ToString(), directory);
			failures.Add(new DirectoryFailure(setting, directory));
			return false;
		}
	}

	private static bool IsExpectedDirectoryFailure(Exception exception) =>
		exception is UnauthorizedAccessException or IOException or SecurityException or ArgumentException
			or NotSupportedException;

	private static DirectoryPreparationResult ToResult(List<DirectoryFailure> failures) =>
		failures.Count == 0
			? DirectoryPreparationResult.Success.Instance
			: new DirectoryPreparationResult.Failed(failures.ToArray());
}
