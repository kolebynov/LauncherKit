using System.IO.Compression;
using LauncherKit.Infrastructure;
using Microsoft.Extensions.Logging;
using LauncherKit.Core.Extensions;
using LauncherKit.Core.Models;
using LauncherKit.Core.Services.Abstractions;

namespace LauncherKit.Core.Services;

public sealed class SavesService : ISavesService
{
	public const string ArchiveName = "collected_saves.zip";

	private readonly IModOrganizerService _modOrganizerService;
	private readonly ITempStorageService _tempStorageService;
	private readonly IProcessRunner _processRunner;
	private readonly ILogger<SavesService> _logger;

	public SavesService(IModOrganizerService modOrganizerService, ITempStorageService tempStorageService,
		IProcessRunner processRunner, ILogger<SavesService> logger)
	{
		_modOrganizerService = modOrganizerService;
		_tempStorageService = tempStorageService;
		_processRunner = processRunner;
		_logger = logger;
	}

	public Task<SavesLocation> GetSavesLocation(CancellationToken cancellationToken) =>
		_modOrganizerService.GetSavesLocation(cancellationToken);

	public async Task<CollectSavesResult> CollectSaves(int count, CancellationToken cancellationToken)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

		var location = await _modOrganizerService.GetSavesLocation(cancellationToken);
		if (!location.IsLocal)
		{
			return new CollectSavesResult.LocalSavesDisabled(location.Profile);
		}

		var savesDirectory = new DirectoryInfo(location.Directory);
		if (!savesDirectory.Exists)
		{
			_logger.LogInformation("Profile {Profile} has no saves directory", location.Profile);
			return CollectSavesResult.NoSaves.Instance;
		}

		var files = SaveFiles.GetFiles(savesDirectory);
		var saves = SaveFiles.GetSavesNewestFirst(files).Take(count).ToArray();
		if (saves.Length == 0)
		{
			_logger.LogInformation("Profile {Profile} has no saves", location.Profile);
			return CollectSavesResult.NoSaves.Instance;
		}

		var coSaves = SaveFiles.GetCoSavesByName(files);
		var tempDirectory = _tempStorageService.CreateTempDirectory();
		try
		{
			var archivePath = Path.Combine(tempDirectory.Path, ArchiveName);
			_logger.LogInformation("Collecting {Count} saves of profile {Profile} into {ArchivePath}",
				saves.Length, location.Profile, archivePath);
			await using (var stream = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
				             bufferSize: 81920, useAsync: true))
			await using (var archive = await ZipArchive.CreateAsync(stream, ZipArchiveMode.Create, leaveOpen: false,
				             entryNameEncoding: null, cancellationToken))
			{
				foreach (var save in saves)
				{
					await archive.CreateEntryFromFileAsync(save.FullName, save.Name, cancellationToken);
					if (coSaves.TryGetValue(Path.GetFileNameWithoutExtension(save.Name), out var coSave))
					{
						await archive.CreateEntryFromFileAsync(coSave.FullName, coSave.Name, cancellationToken);
					}
				}
			}

			_processRunner.OpenDirectory(tempDirectory.Path);
			return new CollectSavesResult.Collected(archivePath, saves.Length);
		}
		catch (Exception e)
		{
			_logger.LogError(e, "Collecting saves of profile {Profile} failed", location.Profile);
			tempDirectory.Dispose();
			throw;
		}
	}

	public async Task<OpenSavesDirectoryResult> OpenSavesDirectory(CancellationToken cancellationToken)
	{
		var location = await _modOrganizerService.GetSavesLocation(cancellationToken);
		if (!Directory.Exists(location.Directory))
		{
			_logger.LogInformation("Saves directory {Directory} does not exist", location.Directory);
			return new OpenSavesDirectoryResult.Missing(location.Directory);
		}

		_processRunner.OpenDirectory(location.Directory);
		return new OpenSavesDirectoryResult.Opened(location.Directory);
	}
}
