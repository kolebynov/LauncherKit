using System.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using R3;
using LauncherKit.Core.Services.Abstractions;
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
	private readonly ILogger<DirectoryPreparationService> _logger;
	private readonly Subject<IReadOnlyList<DirectoryFailure>> _chosenDirectoriesRejected = new();
	private readonly Lock _lock = new();
	private IReadOnlyList<DirectoryFailure> _startupFailures = [];

	public DirectoryPreparationService(IFileSystemUtils fileSystemUtils, IOptions<LauncherProductOptions> product,
		ILogger<DirectoryPreparationService> logger)
	{
		_fileSystemUtils = fileSystemUtils;
		_product = product.Value;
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
				else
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

	private bool TryPrepareSkyrimDirectory(string skyrimDirectory, List<DirectoryFailure> failures)
	{
		if (!TryEnsureDirectory(DirectorySetting.SkyrimDirectory, skyrimDirectory, failures))
		{
			return false;
		}

		var localDataDirectory = Path.Combine(skyrimDirectory, _product.SkyrimDataDirectoryName);
		return TryEnsureDirectory(DirectorySetting.SkyrimDirectory, localDataDirectory, failures);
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
