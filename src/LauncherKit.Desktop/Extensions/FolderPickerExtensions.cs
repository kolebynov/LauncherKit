using Avalonia.Controls;
using LauncherKit.Desktop.Services;

namespace LauncherKit.Desktop.Extensions;

/// <summary>
/// <see cref="IFolderPicker"/> helpers for <see cref="TopLevel"/>.
/// </summary>
public static class FolderPickerExtensions
{
	extension(IFolderPicker folderPicker)
	{
		/// <summary>
		/// Opens a folder picker owned by <paramref name="owner"/>; see <see cref="IFolderPicker.PickFolderAsync"/>.
		/// </summary>
		public Task<string?> PickFolderAsync(TopLevel owner, string? title = null) =>
			folderPicker.PickFolderAsync(owner.TryGetPlatformHandle()?.Handle, owner.StorageProvider, title);
	}
}
