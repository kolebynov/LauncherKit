namespace LauncherKit.Core.Fomod;

public interface IFomodInstaller
{
	string Title { get; }

	/// <summary>The script's option groups as choice pages, with prepared option previews.</summary>
	FomodChoices Choices { get; }

	/// <summary>
	/// Installs the selected options: extracts them from the archive, reporting that to <paramref name="extractionProgress"/>
	/// (see <see cref="Services.Abstractions.ISevenZipService.ExtractArchive"/>), then calls <paramref name="extracted"/>
	/// and moves the extracted files into the mod directory, which reports no progress. An installed mod (a nonempty mod
	/// directory) is replaced after logging one warning, and a failed deletion throws
	/// <see cref="Exceptions.ModDeletionException"/> without moving the extracted files.
	/// </summary>
	Task Install(IReadOnlyList<ConfiguredInstallStep> configuredInstallSteps, Action<double>? extractionProgress,
		Action? extracted, CancellationToken cancellationToken);
}
