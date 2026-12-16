using System.Linq.Expressions;
using System.Runtime.InteropServices;
using Avalonia.Platform.Storage;
using LauncherKit.Desktop.Interop;
using Microsoft.Extensions.Logging;

namespace LauncherKit.Desktop.Tests.Interop;

[TestFixture]
public sealed class WindowsStoragePickerTests
{
	private const nint OwnerHandle = 0x1234;
	private const nint ResultItem = 0x42;
	private const uint Cookie = 7;
	private const uint ExistingOption = 0x00000008;
	private const uint FolderPickerOptions = 0x02010960;
	private const uint FilePickerOptions = 0x02011940;
	private const uint SigdnFileSysPath = 0x80058000;
	private const int HresultCancelled = unchecked((int)0x800704C7);
	private const int HresultFail = unchecked((int)0x80004005);
	private static readonly Guid FileOpenDialogClsid = new("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7");
	private static readonly Guid FileDialogIid = new("42f85136-db7e-439c-85f1-e4075d135fc8");
	private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

	private delegate void GetOptionsCallback(out uint pfos);
	private delegate int AdviseCallback(WindowsStoragePicker.IFileDialogEvents pfde, out uint pdwCookie);
	private delegate int GetResultCallback(out nint ppsi);
	private delegate int GetDisplayNameCallback(uint sigdnName, out nint ppszName);

	[Test]
	public async Task PickFolderAsync_OnFileOkBeforeDialogCloses_ReturnsPathBeforeDialogIsReleased()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var showEntered = new ManualResetEventSlim();
		using var allowShowReturn = new ManualResetEventSlim();
		using var dialogReleased = new ManualResetEventSlim();
		WindowsStoragePicker.IFileDialogEvents? events = null;
		var dialog = SetupDialog(mocker, "Select folder", dialogReleased, () =>
		{
			showEntered.Set();
			return allowShowReturn.Wait(Timeout) ? 0 : HresultFail;
		}, advised => events = advised);
		var shellItem = SetupResult(mocker, dialog, @"C:\Games\Skyrim");
		var picker = mocker.CreateInstance<WindowsStoragePicker>();

		// Act
		var pickTask = picker.PickFolderAsync(OwnerHandle, mocker.Get<IStorageProvider>(), "Select folder");
		Assert.That(showEntered.Wait(Timeout), Is.True);
		var onFileOkResult = events!.OnFileOk(0);
		var path = await pickTask.WaitAsync(Timeout);
		var releasedBeforeShowReturned = dialogReleased.IsSet;
		allowShowReturn.Set();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(onFileOkResult, Is.Zero);
			Assert.That(path, Is.EqualTo(@"C:\Games\Skyrim"));
			Assert.That(releasedBeforeShowReturned, Is.False);
			Assert.That(dialogReleased.Wait(Timeout), Is.True);
		});
		nint item;
		dialog.Verify(x => x.GetResult(out item), Times.Once);
		dialog.Verify(x => x.Unadvise(Cookie), Times.Once);
		mocker.GetMock<IComObjectFactory>().Verify(x => x.Release(shellItem.Object), Times.Once);
	}

	[Test]
	public async Task PickFolderAsync_ShowSucceedsWithoutOnFileOk_ReturnsResultAfterDialogCloses()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var dialogReleased = new ManualResetEventSlim();
		var dialog = SetupDialog(mocker, "Pick", dialogReleased, () => 0);
		var shellItem = SetupResult(mocker, dialog, @"C:\Fallback");
		var picker = mocker.CreateInstance<WindowsStoragePicker>();

		// Act
		var result = await picker.PickFolderAsync(OwnerHandle, mocker.Get<IStorageProvider>(), "Pick").WaitAsync(Timeout);

		// Assert
		Assert.That(result, Is.EqualTo(@"C:\Fallback"));
		Assert.That(dialogReleased.Wait(Timeout), Is.True);
		dialog.Verify(x => x.Unadvise(Cookie), Times.Once);
		var comObjects = mocker.GetMock<IComObjectFactory>();
		comObjects.Verify(x => x.Release(shellItem.Object), Times.Once);
		comObjects.Verify(x => x.Release(dialog.Object), Times.Once);
	}

	[Test]
	public async Task PickFolderAsync_ResultWithoutFileSystemPath_ReturnsNull()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var dialogReleased = new ManualResetEventSlim();
		var dialog = SetupDialog(mocker, null, dialogReleased, () => 0);
		var shellItem = SetupResult(mocker, dialog, null);
		var picker = mocker.CreateInstance<WindowsStoragePicker>();

		// Act
		var result = await picker.PickFolderAsync(OwnerHandle, mocker.Get<IStorageProvider>(), null).WaitAsync(Timeout);

		// Assert
		Assert.That(result, Is.Null);
		Assert.That(dialogReleased.Wait(Timeout), Is.True);
		mocker.GetMock<IComObjectFactory>().Verify(x => x.Release(shellItem.Object), Times.Once);
	}

	[Test]
	public async Task PickFolderAsync_Cancelled_ReturnsNullWithoutQueryingResult()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var dialogReleased = new ManualResetEventSlim();
		var dialog = SetupDialog(mocker, null, dialogReleased, () => HresultCancelled);
		var picker = mocker.CreateInstance<WindowsStoragePicker>();

		// Act
		var result = await picker.PickFolderAsync(OwnerHandle, mocker.Get<IStorageProvider>(), null).WaitAsync(Timeout);

		// Assert
		Assert.That(result, Is.Null);
		Assert.That(dialogReleased.Wait(Timeout), Is.True);
		dialog.Verify(x => x.Unadvise(Cookie), Times.Once);
		mocker.GetMock<IComObjectFactory>().Verify(x => x.Release(dialog.Object), Times.Once);
	}

	[Test]
	public async Task PickFolderAsync_ShowFails_LogsErrorAndReturnsNull()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var dialogReleased = new ManualResetEventSlim();
		var dialog = SetupDialog(mocker, null, dialogReleased, () => HresultFail);
		SetupErrorLog(mocker);
		var picker = mocker.CreateInstance<WindowsStoragePicker>();

		// Act
		var result = await picker.PickFolderAsync(OwnerHandle, mocker.Get<IStorageProvider>(), null).WaitAsync(Timeout);

		// Assert
		Assert.That(result, Is.Null);
		Assert.That(dialogReleased.Wait(Timeout), Is.True);
		VerifyErrorLogged(mocker, e => e is COMException && e.HResult == HresultFail);
		dialog.Verify(x => x.Unadvise(Cookie), Times.Once);
		mocker.GetMock<IComObjectFactory>().Verify(x => x.Release(dialog.Object), Times.Once);
	}

	[Test]
	public async Task PickFolderAsync_DialogCreationFails_LogsErrorAndReturnsNull()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var exception = new InvalidOperationException("Class not registered");
		mocker.GetMock<IComObjectFactory>()
			.Setup(x => x.CreateInstance<WindowsStoragePicker.IFileDialog>(FileOpenDialogClsid, FileDialogIid))
			.Throws(exception);
		SetupErrorLog(mocker);
		var picker = mocker.CreateInstance<WindowsStoragePicker>();

		// Act
		var result = await picker.PickFolderAsync(OwnerHandle, mocker.Get<IStorageProvider>(), null).WaitAsync(Timeout);

		// Assert
		Assert.That(result, Is.Null);
		VerifyErrorLogged(mocker, e => e == exception);
	}

	[Test]
	[TestCase(null)]
	[TestCase(0L)]
	public async Task PickFolderAsync_NoPlatformHandle_ReturnsStorageProviderLocalPath(long? platformHandle)
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var expectedUri = new Uri("file:///C:/Games/Skyrim");
		var folder = mocker.GetMock<IStorageFolder>();
		folder.SetupGet(x => x.Path).Returns(expectedUri);
		var storageProvider = mocker.GetMock<IStorageProvider>();
		storageProvider
			.Setup(x => x.OpenFolderPickerAsync(It.Is<FolderPickerOpenOptions>(
				o => o.Title == "Select folder" && !o.AllowMultiple)))
			.ReturnsAsync([folder.Object]);
		var picker = mocker.CreateInstance<WindowsStoragePicker>();

		// Act
		var result = await picker.PickFolderAsync((nint?)platformHandle, storageProvider.Object, "Select folder");

		// Assert
		Assert.That(result, Is.EqualTo(expectedUri.LocalPath));
	}

	[Test]
	public async Task PickFolderAsync_StorageProviderReturnsNothing_ReturnsNull()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var storageProvider = mocker.GetMock<IStorageProvider>();
		storageProvider
			.Setup(x => x.OpenFolderPickerAsync(It.IsAny<FolderPickerOpenOptions>()))
			.ReturnsAsync([]);
		var picker = mocker.CreateInstance<WindowsStoragePicker>();

		// Act
		var result = await picker.PickFolderAsync(null, storageProvider.Object, null);

		// Assert
		Assert.That(result, Is.Null);
	}

	[Test]
	public async Task PickFolderAsync_StorageProviderThrows_LogsErrorAndReturnsNull()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var exception = new InvalidOperationException("Picker failed");
		var storageProvider = mocker.GetMock<IStorageProvider>();
		storageProvider
			.Setup(x => x.OpenFolderPickerAsync(It.IsAny<FolderPickerOpenOptions>()))
			.ThrowsAsync(exception);
		SetupErrorLog(mocker);
		var picker = mocker.CreateInstance<WindowsStoragePicker>();

		// Act
		var result = await picker.PickFolderAsync(null, storageProvider.Object, null);

		// Assert
		Assert.That(result, Is.Null);
		VerifyErrorLogged(mocker, e => e == exception);
	}

	[Test]
	public async Task PickFileAsync_OnFileOkBeforeDialogCloses_SetsFilterAndReturnsPathBeforeDialogIsReleased()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var showEntered = new ManualResetEventSlim();
		using var allowShowReturn = new ManualResetEventSlim();
		using var dialogReleased = new ManualResetEventSlim();
		WindowsStoragePicker.IFileDialogEvents? events = null;
		string? filterName = null;
		string? filterPattern = null;
		var dialog = SetupDialog(mocker, "Select build", dialogReleased, () =>
		{
			showEntered.Set();
			return allowShowReturn.Wait(Timeout) ? 0 : HresultFail;
		}, advised => events = advised, FilePickerOptions, (name, pattern) =>
		{
			filterName = name;
			filterPattern = pattern;
		});
		var shellItem = SetupResult(mocker, dialog, @"C:\Downloads\build.STBUILD");
		var picker = mocker.CreateInstance<WindowsStoragePicker>();

		// Act
		var pickTask = picker.PickFileAsync(OwnerHandle, mocker.Get<IStorageProvider>(), "Select build",
			"Skyrim build", "*.stbuild");
		Assert.That(showEntered.Wait(Timeout), Is.True);
		var onFileOkResult = events!.OnFileOk(0);
		var path = await pickTask.WaitAsync(Timeout);
		var releasedBeforeShowReturned = dialogReleased.IsSet;
		allowShowReturn.Set();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(onFileOkResult, Is.Zero);
			Assert.That(path, Is.EqualTo(@"C:\Downloads\build.STBUILD"));
			Assert.That(filterName, Is.EqualTo("Skyrim build"));
			Assert.That(filterPattern, Is.EqualTo("*.stbuild"));
			Assert.That(releasedBeforeShowReturned, Is.False);
			Assert.That(dialogReleased.Wait(Timeout), Is.True);
		});
		dialog.Verify(x => x.SetOptions(ExistingOption | FilePickerOptions), Times.Once);
		dialog.Verify(x => x.SetFileTypes(1, It.IsAny<nint>()), Times.Once);
		dialog.Verify(x => x.Unadvise(Cookie), Times.Once);
		mocker.GetMock<IComObjectFactory>().Verify(x => x.Release(shellItem.Object), Times.Once);
	}

	[Test]
	public async Task PickFileAsync_Cancelled_ReturnsNullWithoutQueryingResult()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var dialogReleased = new ManualResetEventSlim();
		var dialog = SetupDialog(mocker, null, dialogReleased, () => HresultCancelled, options: FilePickerOptions,
			onFileFilter: (_, _) => { });
		var picker = mocker.CreateInstance<WindowsStoragePicker>();

		// Act
		var result = await picker.PickFileAsync(OwnerHandle, mocker.Get<IStorageProvider>(), null, "Build", "*.stbuild")
			.WaitAsync(Timeout);

		// Assert
		Assert.That(result, Is.Null);
		Assert.That(dialogReleased.Wait(Timeout), Is.True);
		dialog.Verify(x => x.SetFileTypes(1, It.IsAny<nint>()), Times.Once);
		dialog.Verify(x => x.Unadvise(Cookie), Times.Once);
		mocker.GetMock<IComObjectFactory>().Verify(x => x.Release(dialog.Object), Times.Once);
	}

	[Test]
	public async Task PickFileAsync_ShowFails_LogsErrorAndReturnsNull()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		using var dialogReleased = new ManualResetEventSlim();
		var dialog = SetupDialog(mocker, null, dialogReleased, () => HresultFail, options: FilePickerOptions,
			onFileFilter: (_, _) => { });
		SetupErrorLog(mocker);
		var picker = mocker.CreateInstance<WindowsStoragePicker>();

		// Act
		var result = await picker.PickFileAsync(OwnerHandle, mocker.Get<IStorageProvider>(), null, "Build", "*.stbuild")
			.WaitAsync(Timeout);

		// Assert
		Assert.That(result, Is.Null);
		Assert.That(dialogReleased.Wait(Timeout), Is.True);
		VerifyErrorLogged(mocker, e => e is COMException && e.HResult == HresultFail);
		dialog.Verify(x => x.Unadvise(Cookie), Times.Once);
		mocker.GetMock<IComObjectFactory>().Verify(x => x.Release(dialog.Object), Times.Once);
	}

	[Test]
	[TestCase(null)]
	[TestCase(0L)]
	public async Task PickFileAsync_NoPlatformHandle_PassesSingleFilterToStorageProvider(long? platformHandle)
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var expectedUri = new Uri("file:///C:/Downloads/build.STBUILD");
		var file = mocker.GetMock<IStorageFile>();
		file.SetupGet(x => x.Path).Returns(expectedUri);
		var storageProvider = mocker.GetMock<IStorageProvider>();
		storageProvider
			.Setup(x => x.OpenFilePickerAsync(It.Is<FilePickerOpenOptions>(o =>
				o.Title == "Select build" && !o.AllowMultiple && o.FileTypeFilter != null && o.FileTypeFilter.Count == 1 &&
				o.FileTypeFilter[0].Name == "Skyrim build" && o.FileTypeFilter[0].Patterns != null &&
				o.FileTypeFilter[0].Patterns!.SequenceEqual(new[] { "*.stbuild" }))))
			.ReturnsAsync([file.Object]);
		var picker = mocker.CreateInstance<WindowsStoragePicker>();

		// Act
		var result = await picker.PickFileAsync((nint?)platformHandle, storageProvider.Object, "Select build",
			"Skyrim build", "*.stbuild");

		// Assert
		Assert.That(result, Is.EqualTo(expectedUri.LocalPath));
	}

	[Test]
	public async Task PickFileAsync_StorageProviderReturnsNothing_ReturnsNull()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var storageProvider = mocker.GetMock<IStorageProvider>();
		storageProvider
			.Setup(x => x.OpenFilePickerAsync(It.IsAny<FilePickerOpenOptions>()))
			.ReturnsAsync([]);
		var picker = mocker.CreateInstance<WindowsStoragePicker>();

		// Act
		var result = await picker.PickFileAsync(null, storageProvider.Object, null, "Build", "*.stbuild");

		// Assert
		Assert.That(result, Is.Null);
	}

	[Test]
	public async Task PickFileAsync_StorageProviderThrows_LogsErrorAndReturnsNull()
	{
		// Arrange
		var mocker = new AutoMocker(MockBehavior.Strict);
		var exception = new InvalidOperationException("Picker failed");
		var storageProvider = mocker.GetMock<IStorageProvider>();
		storageProvider
			.Setup(x => x.OpenFilePickerAsync(It.IsAny<FilePickerOpenOptions>()))
			.ThrowsAsync(exception);
		SetupErrorLog(mocker);
		var picker = mocker.CreateInstance<WindowsStoragePicker>();

		// Act
		var result = await picker.PickFileAsync(null, storageProvider.Object, null, "Build", "*.stbuild");

		// Assert
		Assert.That(result, Is.Null);
		VerifyErrorLogged(mocker, e => e == exception);
	}

	/// <summary>
	/// Sets up the dialog the picker creates. <paramref name="dialogReleased"/> is set when the picker releases it,
	/// the last cleanup step on the picker's thread (after <c>Unadvise</c>), which ends after the pick task completes.
	/// </summary>
	private static Mock<WindowsStoragePicker.IFileDialog> SetupDialog(
		AutoMocker mocker,
		string? title,
		ManualResetEventSlim dialogReleased,
		Func<int> show,
		Action<WindowsStoragePicker.IFileDialogEvents>? onAdvise = null,
		uint options = FolderPickerOptions,
		Action<string?, string?>? onFileFilter = null)
	{
		var dialog = mocker.GetMock<WindowsStoragePicker.IFileDialog>();
		uint existingOptions;
		dialog.Setup(x => x.GetOptions(out existingOptions))
			.Callback(new GetOptionsCallback((out uint pfos) => pfos = ExistingOption));
		dialog.Setup(x => x.SetOptions(ExistingOption | options));
		if (title != null)
			dialog.Setup(x => x.SetTitle(title));
		if (onFileFilter != null)
			dialog.Setup(x => x.SetFileTypes(1, It.IsAny<nint>()))
				.Callback<uint, nint>((_, filterSpec) =>
				{
					// The dialog keeps these UTF-16 strings and the filter spec until it is released.
					var namePtr = Marshal.ReadIntPtr(filterSpec, 0);
					var patternPtr = Marshal.ReadIntPtr(filterSpec, nint.Size);
					onFileFilter(Marshal.PtrToStringUni(namePtr), Marshal.PtrToStringUni(patternPtr));
				});
		uint cookie;
		dialog.Setup(x => x.Advise(It.IsAny<WindowsStoragePicker.IFileDialogEvents>(), out cookie))
			.Returns(new AdviseCallback((WindowsStoragePicker.IFileDialogEvents pfde, out uint pdwCookie) =>
			{
				onAdvise?.Invoke(pfde);
				pdwCookie = Cookie;
				return 0;
			}));
		dialog.Setup(x => x.Show(OwnerHandle)).Returns(show);
		dialog.Setup(x => x.Unadvise(Cookie)).Returns(0);

		var comObjects = mocker.GetMock<IComObjectFactory>();
		comObjects.Setup(x => x.CreateInstance<WindowsStoragePicker.IFileDialog>(FileOpenDialogClsid, FileDialogIid)).Returns(dialog.Object);
		comObjects.Setup(x => x.Release(dialog.Object)).Callback(dialogReleased.Set);
		return dialog;
	}

	private static Mock<WindowsStoragePicker.IShellItem> SetupResult(
		AutoMocker mocker, Mock<WindowsStoragePicker.IFileDialog> dialog, string? fileSystemPath)
	{
		nint item;
		dialog.Setup(x => x.GetResult(out item))
			.Returns(new GetResultCallback((out nint ppsi) =>
			{
				ppsi = ResultItem;
				return 0;
			}));

		var shellItem = mocker.GetMock<WindowsStoragePicker.IShellItem>();
		nint name;
		shellItem.Setup(x => x.GetDisplayName(SigdnFileSysPath, out name))
			.Returns(new GetDisplayNameCallback((uint _, out nint ppszName) =>
			{
				// The picker frees the returned name with CoTaskMemFree, as the shell's caller must.
				ppszName = fileSystemPath is null ? 0 : Marshal.StringToCoTaskMemUni(fileSystemPath);
				return fileSystemPath is null ? HresultFail : 0;
			}));

		var comObjects = mocker.GetMock<IComObjectFactory>();
		comObjects.Setup(x => x.GetObjectForComInstance<WindowsStoragePicker.IShellItem>(ResultItem)).Returns(shellItem.Object);
		comObjects.Setup(x => x.Release(shellItem.Object));
		return shellItem;
	}

	private static void SetupErrorLog(AutoMocker mocker)
	{
		var logger = mocker.GetMock<ILogger<WindowsStoragePicker>>();
		logger.Setup(x => x.IsEnabled(LogLevel.Error)).Returns(true);
		logger.Setup(x => x.Log(
			LogLevel.Error,
			It.IsAny<EventId>(),
			It.IsAny<It.IsAnyType>(),
			It.IsAny<Exception?>(),
			It.IsAny<Func<It.IsAnyType, Exception?, string>>()));
	}

	private static void VerifyErrorLogged(AutoMocker mocker, Expression<Func<Exception?, bool>> exception) =>
		mocker.GetMock<ILogger<WindowsStoragePicker>>().Verify(
			x => x.Log(
				LogLevel.Error,
				It.IsAny<EventId>(),
				It.IsAny<It.IsAnyType>(),
				It.Is(exception),
				It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
			Times.Once);
}
