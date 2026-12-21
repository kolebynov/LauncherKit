using NuGet.Versioning;
using R3;
using LauncherKit.Core.FileStorage;
using LauncherKit.Core.Models;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Infrastructure;

namespace LauncherKit.Core.AppTasks.MicroTasks;

/// <summary>
/// Updates the modpack version file after a patch's steps: extracts the file from the stored archive, keeping its full
/// path, when the archive contains it; otherwise writes the patch version, with no line break.
/// </summary>
internal sealed class UpdateModpackVersionMicroTask : IAppMicroTask
{
	private readonly IFileStorageService _fileStorageService;
	private readonly ISevenZipService _sevenZipService;
	private readonly IFileSystemUtils _fileSystemUtils;
	private readonly string _archiveName;
	private readonly string _skyrimDirectory;
	private readonly SkyrimRelativePath _versionFile;
	private readonly NuGetVersion _patchVersion;

	public MicroTaskDescription Description { get; }

	public UpdateModpackVersionMicroTask(IFileStorageService fileStorageService, ISevenZipService sevenZipService,
		IFileSystemUtils fileSystemUtils, string archiveName, string skyrimDirectory, SkyrimRelativePath versionFile,
		NuGetVersion patchVersion)
	{
		_fileStorageService = fileStorageService;
		_sevenZipService = sevenZipService;
		_fileSystemUtils = fileSystemUtils;
		Description = MicroTaskDescription.UpdateModpackVersion.Instance;
		_archiveName = archiveName;
		_skyrimDirectory = skyrimDirectory;
		_versionFile = versionFile;
		_patchVersion = patchVersion;
	}

	public async ValueTask Execute(ISubject<MicroTaskStep> stepSubject, CancellationToken cancellationToken)
	{
		var archivePath = _fileStorageService.GetFilePath(_archiveName)!;
		if (await _sevenZipService.ContainsEntry(archivePath, _versionFile.Path, cancellationToken))
		{
			using var progress = new OperationProgress(Description);
			stepSubject.OnNext(new MicroTaskStep.Progress(progress));
			await _sevenZipService.ExtractEntriesFromArchive([_versionFile.Path], archivePath, _skyrimDirectory, true,
				progress.ReportProgress, cancellationToken);
		}
		else
		{
			await WritePatchVersion(cancellationToken);
		}
	}

	private async Task WritePatchVersion(CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var versionFilePath = _versionFile.ToAbsolute(_skyrimDirectory);
		_fileSystemUtils.EnsureDirectoryExists(Path.GetDirectoryName(versionFilePath)!);
		var tempPath = $"{versionFilePath}.{Guid.NewGuid():N}.tmp";
		try
		{
			await _fileSystemUtils.WriteAllText(tempPath, _patchVersion.ToFullString(), cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();
			_fileSystemUtils.MoveFile(tempPath, versionFilePath, overwrite: true);
		}
		catch
		{
			_fileSystemUtils.SafeDeleteFile(tempPath);
			throw;
		}
	}
}
