using Avalonia.Platform.Storage;

namespace LauncherKit.Desktop.Services;

/// <summary>Lets the user pick a local file.</summary>
public interface IFilePicker
{
	/// <summary>
	/// Opens a single-file picker owned by the native window <paramref name="platformHandle"/>, or the
	/// <paramref name="storageProvider"/> picker when there is none (null or zero), filtered by the <paramref name="filterName"/>
	/// label and <paramref name="pattern"/> glob (for example <c>*.txt</c>), and returns the selected local file path.
	/// Returns <see langword="null"/> when the user cancelled, picked no local file or the picker failed (the failure is
	/// logged); never throws.
	/// </summary>
	Task<string?> PickFileAsync(nint? platformHandle, IStorageProvider storageProvider, string? title, string filterName,
		string pattern);
}
