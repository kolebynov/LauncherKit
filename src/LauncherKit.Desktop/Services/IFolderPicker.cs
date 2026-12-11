using Avalonia.Platform.Storage;

namespace LauncherKit.Desktop.Services;

/// <summary>Lets the user pick a local directory.</summary>
public interface IFolderPicker
{
	/// <summary>
	/// Opens a folder picker owned by the native window <paramref name="platformHandle"/>, or the
	/// <paramref name="storageProvider"/> picker when there is none (null or zero), and returns the selected local
	/// directory path. Returns <see langword="null"/> when the user cancelled, picked no local directory or the picker
	/// failed (the failure is logged); never throws.
	/// </summary>
	Task<string?> PickFolderAsync(nint? platformHandle, IStorageProvider storageProvider, string? title);
}
