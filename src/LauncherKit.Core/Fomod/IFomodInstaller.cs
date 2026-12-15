using FomodInstaller.Scripting.XmlScript;

namespace LauncherKit.Core.Fomod;

public interface IFomodInstaller
{
	string Title { get; }

	IEnumerable<InstallStep> InstallSteps { get; }

	/// <summary>
	/// Installs the selected options: extracts them from the archive, reporting that to <paramref name="extractionProgress"/>
	/// (see <see cref="Services.Abstractions.ISevenZipService.ExtractArchive"/>), then calls <paramref name="extracted"/>
	/// and moves the extracted files into the mod directory, which reports no progress.
	/// </summary>
	Task Install(IReadOnlyList<ConfiguredInstallStep> configuredInstallSteps, Action<double>? extractionProgress,
		Action? extracted, CancellationToken cancellationToken);
}
