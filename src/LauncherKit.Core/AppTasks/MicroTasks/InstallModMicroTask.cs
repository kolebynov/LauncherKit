using LauncherKit.Infrastructure;
using Microsoft.Extensions.Logging;
using R3;
using LauncherKit.Core.Choices;
using LauncherKit.Core.Feed.Mods;
using LauncherKit.Core.FileStorage;
using LauncherKit.Core.Fomod;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Core.Models;

namespace LauncherKit.Core.AppTasks.MicroTasks;

internal sealed class InstallModMicroTask : IAppMicroTask
{
	private readonly IFileStorageService _fileStorageService;
	private readonly IFomodInstallService _fomodInstallService;
	private readonly ILogger<InstallModMicroTask> _logger;
	private readonly IModOrganizerService _modOrganizerService;
	private readonly string _modName;
	private readonly string _archiveName;
	private readonly ModPlacement? _placement;

	public MicroTaskDescription Description { get; }

	public InstallModMicroTask(IFileStorageService fileStorageService, IFomodInstallService fomodInstallService,
		ILogger<InstallModMicroTask> logger, IModOrganizerService modOrganizerService, string modName,
		string archiveName, ModPlacement? placement)
	{
		_fileStorageService = fileStorageService;
		_fomodInstallService = fomodInstallService;
		_logger = logger;
		_modOrganizerService = modOrganizerService;
		_modName = modName;
		Description = new MicroTaskDescription.InstallMod(_modName);
		_archiveName = archiveName;
		_placement = placement;
	}

	public async ValueTask Execute(ISubject<MicroTaskStep> stepSubject, CancellationToken cancellationToken)
	{
		var archivePath = _fileStorageService.GetFilePath(_archiveName)
			?? throw new InvalidOperationException($"Archive {_archiveName} for mod {_modName} was not downloaded");

		if (!await _fomodInstallService.IsFomodArchive(archivePath, cancellationToken))
		{
			using var progress = new OperationProgress(Description);
			stepSubject.OnNext(new MicroTaskStep.Progress(progress));
			await _modOrganizerService.InstallMod(_modName, archivePath, _placement, progress.ReportProgress, cancellationToken);
			return;
		}

		_logger.LogInformation("Installing {ModName} from FOMOD archive {ArchivePath}", _modName, archivePath);
		stepSubject.OnNext(new MicroTaskStep.MicroOperation(MicroTaskDescription.ConfigureMod.Instance));
		var fomodInstaller = await _fomodInstallService.CreateInstaller(archivePath, _modName, cancellationToken);
		var fomodChoices = fomodInstaller.Choices;
		IReadOnlyList<ConfiguredInstallStep> configuredInstallSteps;
		if (fomodChoices.Steps.Count == 0)
		{
			configuredInstallSteps = fomodChoices.ToConfiguredInstallSteps([]);
		}
		else
		{
			using var choiceSelectionContext = new ChoiceSelectionContext(new ChoiceText.Content(fomodInstaller.Title),
				fomodChoices.Steps, cancellationToken);
			stepSubject.OnNext(new MicroTaskStep.SelectChoices(choiceSelectionContext));
			_logger.LogInformation("Waiting for FOMOD configuration...");
			var selections = await choiceSelectionContext.ResultTask;
			configuredInstallSteps = fomodChoices.ToConfiguredInstallSteps(selections);
		}

		var extraction = new MicroTaskDescription.ExtractArchive(_archiveName);
		using var extractionProgress = new OperationProgress(extraction);
		stepSubject.OnNext(new MicroTaskStep.Progress(extractionProgress));
		// Moving the extracted files can take long (a copy across volumes) and reports no progress, so the extraction
		// percentage ends before it and the installation is shown as indeterminate.
		await fomodInstaller.Install(configuredInstallSteps, extractionProgress.ReportProgress,
			() =>
			{
				extractionProgress.Dispose();
				stepSubject.OnNext(new MicroTaskStep.MicroOperation(MicroTaskDescription.Installing.Instance));
			},
			cancellationToken);

		if (_placement != null)
		{
			await _modOrganizerService.PlaceMod(_modName, _placement, cancellationToken);
		}

		await _modOrganizerService.ActivateMod(_modName, true, true, cancellationToken);
	}
}
