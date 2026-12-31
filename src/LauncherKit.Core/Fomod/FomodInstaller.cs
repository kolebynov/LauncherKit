using FomodInstaller.Scripting.XmlScript;
using Microsoft.Extensions.Logging;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Infrastructure;

namespace LauncherKit.Core.Fomod;

public sealed class FomodInstaller : IFomodInstaller
{
	private readonly ISevenZipService _sevenZipService;
	private readonly ITempStorageService _tempStorageService;
	private readonly ILogger<FomodInstaller> _logger;
	private readonly IFileSystemUtils _fileSystemUtils;
	private readonly IComparer<string> _pathComparer;
	private readonly XmlScript _fomodScript;
	private readonly string _archivePath;
	private readonly string _modOrganizerDirectory;
	private readonly string _modName;

	public string Title => _fomodScript.HeaderInfo.Title;

	public FomodChoices Choices { get; }

	public FomodInstaller(ISevenZipService sevenZipService, ITempStorageService tempStorageService, ILogger<FomodInstaller> logger,
		IFileSystemUtils fileSystemUtils, IComparer<string> pathComparer, XmlScript fomodScript, FomodChoices choices,
		string archivePath, string modOrganizerDirectory, string modName)
	{
		_sevenZipService = sevenZipService;
		_tempStorageService = tempStorageService;
		_logger = logger;
		_pathComparer = pathComparer;
		_fomodScript = fomodScript;
		Choices = choices;
		_archivePath = archivePath;
		_modOrganizerDirectory = modOrganizerDirectory;
		_modName = modName;
		_fileSystemUtils = fileSystemUtils;
	}

	public async Task Install(IReadOnlyList<ConfiguredInstallStep> configuredInstallSteps, Action<double>? extractionProgress,
		Action? extracted, CancellationToken cancellationToken)
	{
		var modsDirectory = Path.Combine(_modOrganizerDirectory, "mods");
		var modDirectory = ModPaths.GetModDirectory(modsDirectory, _modName);
		var configuredInstallStepsStr = string.Join(
			'\n',
			configuredInstallSteps.Select(x => $"{x.Step.Name}: {string.Join(',', x.SelectedOptions.Select(y => y.Name))}"));
		_logger.LogInformation("Installing FOMOD.\n{InstalledSteps}", configuredInstallStepsStr);

		var dirsToExtract = GetDirsToExtract(_fomodScript.RequiredInstallFiles)
			.Concat(GetDirsToExtract(configuredInstallSteps
				.SelectMany(step => step.SelectedOptions.SelectMany(option => option.Files))))
			.ToArray();
		if (dirsToExtract.Length == 0)
		{
			throw new NotSupportedException("No folders to install");
		}

		using var tempDirectoryHandle = _tempStorageService.CreateTempDirectory();
		var tempDirectory = tempDirectoryHandle.Path;
		_logger.LogInformation("Extracting {Count} directories from archive", dirsToExtract.Length);
		await _sevenZipService.ExtractEntriesFromArchive(dirsToExtract, _archivePath, tempDirectory, true, extractionProgress,
			cancellationToken);
		extracted?.Invoke();

		// Deletion and move form one work item: cancelled before it starts, the existing mod directory stays intact.
		await Task.Factory.StartNew(
			() =>
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (ModPaths.IsInstalled(modsDirectory, _modName, _fileSystemUtils))
				{
					_logger.LogWarning("Mod {ModName} is already installed, replacing it", _modName);
				}

				ModPaths.DeleteModDirectory(modsDirectory, _modName, _fileSystemUtils);
				_fileSystemUtils.MoveContents(_fileSystemUtils.GetDirectories(tempDirectory).Order(_pathComparer), modDirectory);
			},
			cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
	}

	private static IEnumerable<string> GetDirsToExtract(IEnumerable<InstallableFile> installableFiles)
	{
		return installableFiles
			.Select(x =>
			{
				if (!x.IsFolder)
				{
					throw new NotSupportedException("Only folders are supported");
				}

				if (!string.IsNullOrEmpty(x.Destination))
				{
					throw new NotSupportedException("Destination is not supported");
				}

				if (string.IsNullOrWhiteSpace(x.Source))
				{
					throw new NotSupportedException("Source is required");
				}

				if (!FomodArchivePath.TryNormalizeRelative(x.Source, out var normalizedSource,
					allowTrailingDirectorySeparator: true))
				{
					throw new NotSupportedException("Source must be a literal archive-relative path");
				}

				return normalizedSource;
			});
	}
}
