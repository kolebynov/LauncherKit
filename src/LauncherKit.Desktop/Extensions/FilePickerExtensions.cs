using Avalonia.Controls;
using LauncherKit.Desktop.Services;

namespace LauncherKit.Desktop.Extensions;

/// <summary>
/// <see cref="IFilePicker"/> helpers for <see cref="TopLevel"/>.
/// </summary>
public static class FilePickerExtensions
{
	extension(IFilePicker filePicker)
	{
		/// <summary>
		/// Opens a single-file picker owned by <paramref name="owner"/>; see <see cref="IFilePicker.PickFileAsync"/>.
		/// </summary>
		public Task<string?> PickFileAsync(TopLevel owner, string? title, string filterName, string pattern) =>
			filePicker.PickFileAsync(owner.TryGetPlatformHandle()?.Handle, owner.StorageProvider, title, filterName, pattern);
	}
}
