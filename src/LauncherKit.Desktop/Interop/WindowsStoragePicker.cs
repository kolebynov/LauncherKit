using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Avalonia.Platform.Storage;
using LauncherKit.Desktop.Services;
using Microsoft.Extensions.Logging;

namespace LauncherKit.Desktop.Interop;

/// <summary>
/// Opens the Windows shell file or folder picker (<c>IFileOpenDialog</c>) on a dedicated STA thread and resolves as soon
/// as <see cref="IFileDialogEvents.OnFileOk"/> fires, avoiding Avalonia's post-close delay. Without a native owner
/// window it uses the <see cref="IStorageProvider"/> picker.
/// </summary>
internal sealed partial class WindowsStoragePicker(IComObjectFactory comObjects, ILogger<WindowsStoragePicker> logger)
	: IFolderPicker, IFilePicker
{
	private const uint FosPickFolders = 0x00000020;
	private const uint FosForceFileSystem = 0x00000040;
	private const uint FosNoValidate = 0x00000100;
	private const uint FosPathMustExist = 0x00000800;
	private const uint FosFileMustExist = 0x00001000;
	private const uint FosNoTestFileCreate = 0x00010000;
	private const uint FosDontAddToRecent = 0x02000000;
	private const uint CommonPickerOptions =
		FosForceFileSystem | FosNoValidate | FosPathMustExist | FosNoTestFileCreate | FosDontAddToRecent;
	private const uint FolderPickerOptions = CommonPickerOptions | FosPickFolders;
	private const uint FilePickerOptions = CommonPickerOptions | FosFileMustExist;

	private const uint SigdnFileSysPath = 0x80058000;

	private const int SOk = 0;
	private const int ENotImpl = unchecked((int)0x80004001);
	private const int HresultCancelled = unchecked((int)0x800704C7);

	private const string FileDialogIid = "42f85136-db7e-439c-85f1-e4075d135fc8";
	private const string FileDialogEventsIid = "973510db-7d7f-452b-8975-74a85828d354";
	private const string ShellItemIid = "43826d1e-e718-42ee-bc55-a1e261c37bfe";

	private static readonly Guid FileOpenDialogClsid = new("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7");
	private static readonly Guid FileDialogIidGuid = new(FileDialogIid);

	private static readonly Action<ILogger, Exception?> LogPickFolderFailed = LoggerMessage.Define(
		LogLevel.Error, new EventId(1, "FolderPickerFailed"), "The folder picker failed");

	private static readonly Action<ILogger, Exception?> LogPickFileFailed = LoggerMessage.Define(
		LogLevel.Error, new EventId(2, "FilePickerFailed"), "The file picker failed");

	public async Task<string?> PickFolderAsync(nint? platformHandle, IStorageProvider storageProvider, string? title)
	{
		try
		{
			if (platformHandle is { } handle && handle != 0)
				return await PickWindowsFolderAsync(handle, title);

			var folders = await storageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
			{
				Title = title,
				AllowMultiple = false,
			});
			return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
		}
		catch (Exception e)
		{
			// Callers are view event handlers (async void): an escaping exception would crash the application.
			LogPickFolderFailed(logger, e);
			return null;
		}
	}

	public async Task<string?> PickFileAsync(nint? platformHandle, IStorageProvider storageProvider, string? title,
		string filterName, string pattern)
	{
		try
		{
			if (platformHandle is { } handle && handle != 0)
				return await PickWindowsFileAsync(handle, title, filterName, pattern);

			var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
			{
				Title = title,
				AllowMultiple = false,
				FileTypeFilter = [new FilePickerFileType(filterName) { Patterns = [pattern] }],
			});
			return files.Count > 0 ? files[0].TryGetLocalPath() : null;
		}
		catch (Exception e)
		{
			// Callers are view event handlers (async void): an escaping exception would crash the application.
			LogPickFileFailed(logger, e);
			return null;
		}
	}

	private Task<string?> PickWindowsFolderAsync(nint ownerHwnd, string? title) =>
		PickWindowsAsync(ownerHwnd, title, FolderPickerOptions, filterName: null, pattern: null);

	private Task<string?> PickWindowsFileAsync(nint ownerHwnd, string? title, string filterName, string pattern) =>
		PickWindowsAsync(ownerHwnd, title, FilePickerOptions, filterName, pattern);

	private Task<string?> PickWindowsAsync(nint ownerHwnd, string? title, uint options, string? filterName, string? pattern)
	{
		var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
		var thread = new Thread(() =>
		{
			nint filterSpec = 0;
			nint filterNamePtr = 0;
			nint patternPtr = 0;
			try
			{
				var dialog = comObjects.CreateInstance<IFileDialog>(FileOpenDialogClsid, FileDialogIidGuid);
				try
				{
					if (filterName is not null)
					{
						// IFileDialog reads COMDLG_FILTERSPEC and its UTF-16 strings for the dialog's lifetime.
						filterNamePtr = Marshal.StringToHGlobalUni(filterName);
						patternPtr = Marshal.StringToHGlobalUni(pattern);
						filterSpec = Marshal.AllocHGlobal(2 * nint.Size);
						Marshal.WriteIntPtr(filterSpec, 0, filterNamePtr);
						Marshal.WriteIntPtr(filterSpec, nint.Size, patternPtr);
					}
					RunDialog(dialog, ownerHwnd, title, options, filterSpec, tcs);
				}
				finally
				{
					comObjects.Release(dialog);
				}
			}
			catch (Exception e)
			{
				tcs.TrySetException(e);
			}
			finally
			{
				if (filterSpec != 0)
					Marshal.FreeHGlobal(filterSpec);
				if (filterNamePtr != 0)
					Marshal.FreeHGlobal(filterNamePtr);
				if (patternPtr != 0)
					Marshal.FreeHGlobal(patternPtr);
			}
		})
		{
			IsBackground = true,
			Name = nameof(WindowsStoragePicker),
		};
		thread.SetApartmentState(ApartmentState.STA);
		thread.Start();
		return tcs.Task;
	}

	private void RunDialog(IFileDialog dialog, nint ownerHwnd, string? title, uint options, nint filterSpec,
		TaskCompletionSource<string?> tcs)
	{
		uint cookie = 0;
		var advised = false;
		var events = new StoragePickerEvents(this, dialog, tcs);
		try
		{
			dialog.GetOptions(out var existingOptions);
			dialog.SetOptions(existingOptions | options);
			if (!string.IsNullOrEmpty(title))
				dialog.SetTitle(title);
			if (filterSpec != 0)
				dialog.SetFileTypes(1, filterSpec);

			advised = dialog.Advise(events, out cookie) >= 0;
			var hr = dialog.Show(ownerHwnd);
			if (hr == SOk)
			{
				if (!tcs.Task.IsCompleted)
					tcs.TrySetResult(TryGetResultPath(dialog));
			}
			else if (hr == HresultCancelled)
			{
				tcs.TrySetResult(null);
			}
			else
			{
				tcs.TrySetException(Marshal.GetExceptionForHR(hr) ?? new Win32Exception(hr));
			}
		}
		finally
		{
			if (advised)
				_ = dialog.Unadvise(cookie);
			GC.KeepAlive(events);
		}
	}

	private string? TryGetResultPath(IFileDialog dialog)
	{
		if (dialog.GetResult(out var itemPtr) < 0 || itemPtr == 0)
			return null;

		var item = comObjects.GetObjectForComInstance<IShellItem>(itemPtr);
		try
		{
			// Only a file system path is returned; FOS_FORCEFILESYSTEM keeps the user from picking anything else.
			return TryGetFileSystemPath(item);
		}
		finally
		{
			comObjects.Release(item);
		}
	}

	private static string? TryGetFileSystemPath(IShellItem item)
	{
		nint namePtr = 0;
		try
		{
			var hr = item.GetDisplayName(SigdnFileSysPath, out namePtr);
			return hr >= 0 && namePtr != 0 ? Marshal.PtrToStringUni(namePtr) : null;
		}
		finally
		{
			if (namePtr != 0) Marshal.FreeCoTaskMem(namePtr);
		}
	}

	[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
	[Guid(FileDialogIid)]
	internal partial interface IFileDialog
	{
		// IModalWindow
		[PreserveSig]
		int Show(nint hwndOwner);

		// IFileDialog
		void SetFileTypes(uint cFileTypes, nint rgFilterSpec);

		void SetFileTypeIndex(uint iFileType);

		void GetFileTypeIndex(out uint piFileType);

		[PreserveSig]
		int Advise(IFileDialogEvents pfde, out uint pdwCookie);

		[PreserveSig]
		int Unadvise(uint dwCookie);

		void SetOptions(uint fos);

		void GetOptions(out uint pfos);

		void SetDefaultFolder(nint psi);

		void SetFolder(nint psi);

		void GetFolder(out nint ppsi);

		void GetCurrentSelection(out nint ppsi);

		void SetFileName(string pszName);

		void GetFileName(out nint pszName);

		void SetTitle(string pszTitle);

		void SetOkButtonLabel(string pszText);

		void SetFileNameLabel(string pszLabel);

		[PreserveSig]
		int GetResult(out nint ppsi);
	}

	[GeneratedComInterface]
	[Guid(FileDialogEventsIid)]
	internal partial interface IFileDialogEvents
	{
		[PreserveSig]
		int OnFileOk(nint pfd);

		[PreserveSig]
		int OnFolderChanging(nint pfd, nint psiFolder);

		[PreserveSig]
		int OnFolderChange(nint pfd);

		[PreserveSig]
		int OnSelectionChange(nint pfd);

		[PreserveSig]
		int OnShareViolation(nint pfd, nint psi, out uint pResponse);

		[PreserveSig]
		int OnTypeChange(nint pfd);

		[PreserveSig]
		int OnOverwrite(nint pfd, nint psi, out uint pResponse);
	}

	[GeneratedComInterface]
	[Guid(ShellItemIid)]
	internal partial interface IShellItem
	{
		void BindToHandler(nint pbc, in Guid bhid, in Guid riid, out nint ppv);

		void GetParent(out nint ppsi);

		[PreserveSig]
		int GetDisplayName(uint sigdnName, out nint ppszName);
	}

	[GeneratedComClass]
	private sealed partial class StoragePickerEvents(
		WindowsStoragePicker picker, IFileDialog dialog, TaskCompletionSource<string?> tcs) : IFileDialogEvents
	{
		public int OnFileOk(nint pfd)
		{
			// Never let a managed exception escape a [PreserveSig] COM callback: the pick fails with it instead.
			try
			{
				if (picker.TryGetResultPath(dialog) is { } path)
					tcs.TrySetResult(path);
			}
			catch (Exception e)
			{
				tcs.TrySetException(e);
			}

			return SOk;
		}

		public int OnFolderChanging(nint pfd, nint psiFolder) => ENotImpl;

		public int OnFolderChange(nint pfd) => ENotImpl;

		public int OnSelectionChange(nint pfd) => ENotImpl;

		public int OnShareViolation(nint pfd, nint psi, out uint pResponse)
		{
			pResponse = 0;
			return ENotImpl;
		}

		public int OnTypeChange(nint pfd) => ENotImpl;

		public int OnOverwrite(nint pfd, nint psi, out uint pResponse)
		{
			pResponse = 0;
			return ENotImpl;
		}
	}
}
