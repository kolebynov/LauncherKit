using LauncherKit.Core.Utils;

namespace LauncherKit.Desktop.ViewModels;

public class SkyrimDirectoryBrowserViewModel : DirectoryBrowserViewModel
{
	private readonly ISkyrimInstallationChecker? _installationChecker;

	public SkyrimDirectoryBrowserViewModel() { }

	public SkyrimDirectoryBrowserViewModel(ISkyrimInstallationChecker installationChecker) =>
		_installationChecker = installationChecker;

	/// <summary>
	/// Whether selecting a directory without SkyrimSE.exe appends the <c>Skyrim</c> child folder. Community requires
	/// an existing installation and therefore keeps the selected directory as is.
	/// </summary>
	public bool AppendSkyrimSuffix { get; init; } = true;

	public override void SelectDirectory(string directory) => SelectedDirectory =
		AppendSkyrimSuffix && _installationChecker != null &&
		_installationChecker.CheckSkyrimDirectory(directory) is not SkyrimDirectoryCheckResult.SkyrimDirectory
			? Path.Combine(directory, "Skyrim") : directory;

	protected override DirectoryValidationError? ValidateSelectedDirectory(string selectedDirectory) =>
		selectedDirectory.All(char.IsAscii) ? null : DirectoryValidationError.NonAsciiSkyrimPath;
}
