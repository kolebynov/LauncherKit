using System.Collections.Concurrent;
using FomodInstaller.Scripting.XmlScript;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LauncherKit.Core.Exceptions;
using LauncherKit.Core.Fomod;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Infrastructure;
using LauncherKit.TestSupport;
using Sut = LauncherKit.Core.Fomod.FomodInstaller;

namespace LauncherKit.Core.Tests.Fomod;

[TestFixture]
public sealed class FomodInstallerTests
{
	[Test]
	public async Task Install_SelectedOption_ExtractsRequiredAndSelectedFoldersThenReportsExtractedThenMovesInComparerOrder()
	{
		using var temp = new TempDirectory();
		var extractionDirectory = temp.CreateDirectory("extract");
		var z = Path.Combine(extractionDirectory, "z");
		var a = Path.Combine(extractionDirectory, "a");
		var script = LoadScript(File.ReadAllText(FixturePath));
		var selectedStep = script.InstallSteps[1];
		var selectedOption = selectedStep.OptionGroups[0].Options[0];
		var calls = new List<string>();
		var logger = new RecordingLogger<Sut>();
		var mocker = new AutoMocker(MockBehavior.Strict);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		mocker.GetMock<ITempStorageService>().Setup(x => x.CreateTempDirectory())
			.Returns(new TempStorageService.TempDirectoryHandle(extractionDirectory, fileSystem.Object));
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(paths => paths.SequenceEqual(new[] { "1. MD's Graphics Lite - Part 1", "31. AW" })),
				"archive.7z", extractionDirectory, true, null, CancellationToken.None))
			.Callback(() => calls.Add("extract"))
			.Returns(Task.CompletedTask);
		var modDirectory = Path.Combine(temp.Path, "mods", "Example");
		fileSystem.Setup(x => x.DirectoryExists(modDirectory)).Returns(false);
		fileSystem.Setup(x => x.GetDirectories(extractionDirectory)).Returns(new[] { z, a });
		fileSystem.Setup(x => x.SafeDeleteDirectory(modDirectory)).Returns(FileSystemUtils.SafeDeleteResult.NotExist.Instance);
		fileSystem.Setup(x => x.MoveContents(It.Is<IEnumerable<string>>(paths => paths.SequenceEqual(new[] { a, z })), modDirectory))
			.Callback(() => calls.Add("move"));
		fileSystem.Setup(x => x.SafeDeleteDirectory(extractionDirectory)).Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
		var sut = new Sut(
			mocker.GetMock<ISevenZipService>().Object, mocker.GetMock<ITempStorageService>().Object,
			logger, fileSystem.Object, StringComparer.Ordinal,
			script, "archive.7z", temp.Path, "Example");

		await sut.Install([new ConfiguredInstallStep { Step = selectedStep, SelectedOptions = [selectedOption] }], null,
			() => calls.Add("extracted"), CancellationToken.None);

		mocker.VerifyAll();
		Assert.Multiple(() =>
		{
			Assert.That(calls, Is.EqualTo(new[] { "extract", "extracted", "move" }));
			Assert.That(logger.Entries.Where(x => x.Level == LogLevel.Warning), Is.Empty);
		});
	}

	[Test]
	public void Install_CancelledWhenExtractionFinishes_KeepsExistingModDirectoryAndThrowsOperationCanceledException()
	{
		using var temp = new TempDirectory();
		var extractionDirectory = temp.CreateDirectory("extract");
		var script = LoadScript(File.ReadAllText(FixturePath));
		using var cancellation = new CancellationTokenSource();
		var mocker = new AutoMocker(MockBehavior.Strict);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		mocker.GetMock<ITempStorageService>().Setup(x => x.CreateTempDirectory())
			.Returns(new TempStorageService.TempDirectoryHandle(extractionDirectory, fileSystem.Object));
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ExtractEntriesFromArchive(It.IsAny<IEnumerable<string>>(), "archive.7z", extractionDirectory, true, null,
				cancellation.Token))
			.Returns(Task.CompletedTask);
		fileSystem.Setup(x => x.SafeDeleteDirectory(extractionDirectory)).Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
		var sut = new Sut(
			mocker.GetMock<ISevenZipService>().Object, mocker.GetMock<ITempStorageService>().Object,
			NullLogger<Sut>.Instance, fileSystem.Object, StringComparer.Ordinal,
			script, "archive.7z", temp.Path, "Example");

		// The strict file system mock fails any deletion of the mod directory or move into it.
		Assert.That(async () => await sut.Install([], null, cancellation.Cancel, cancellation.Token),
			Throws.InstanceOf<OperationCanceledException>());
		mocker.VerifyAll();
	}

	[Test]
	public async Task Install_ExistingModDirectory_LogsOneWarningBeforeReplacingIt()
	{
		using var temp = new TempDirectory();
		var extractionDirectory = temp.CreateDirectory("extract");
		var modDirectory = Path.Combine(temp.Path, "mods", "Example");
		var script = LoadScript(File.ReadAllText(FixturePath));
		var calls = new List<string>();
		var logger = new RecordingLogger<Sut>();
		var mocker = new AutoMocker(MockBehavior.Strict);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		mocker.GetMock<ITempStorageService>().Setup(x => x.CreateTempDirectory())
			.Returns(new TempStorageService.TempDirectoryHandle(extractionDirectory, fileSystem.Object));
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ExtractEntriesFromArchive(It.IsAny<IEnumerable<string>>(), "archive.7z", extractionDirectory, true, null,
				CancellationToken.None))
			.Returns(Task.CompletedTask);
		fileSystem.Setup(x => x.DirectoryExists(modDirectory)).Returns(true);
		fileSystem.Setup(x => x.IsDirectoryEmpty(modDirectory)).Returns(false);
		fileSystem.Setup(x => x.GetDirectories(extractionDirectory)).Returns(Array.Empty<string>());
		fileSystem.Setup(x => x.SafeDeleteDirectory(modDirectory))
			.Callback(() => calls.Add("delete"))
			.Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
		fileSystem.Setup(x => x.MoveContents(It.IsAny<IEnumerable<string>>(), modDirectory))
			.Callback(() => calls.Add("move"));
		fileSystem.Setup(x => x.SafeDeleteDirectory(extractionDirectory)).Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
		var sut = new Sut(
			mocker.GetMock<ISevenZipService>().Object, mocker.GetMock<ITempStorageService>().Object,
			logger, fileSystem.Object, StringComparer.Ordinal, script, "archive.7z", temp.Path, "Example");

		await sut.Install([], null, null, CancellationToken.None);

		mocker.VerifyAll();
		Assert.Multiple(() =>
		{
			Assert.That(calls, Is.EqualTo(new[] { "delete", "move" }));
			var warnings = logger.Entries.Where(x => x.Level == LogLevel.Warning).ToArray();
			Assert.That(warnings, Has.Length.EqualTo(1));
			Assert.That(warnings[0].Message, Does.Contain("Example"));
		});
	}

	[Test]
	public async Task Install_ExistingModDirectoryDeletionFails_ThrowsModDeletionExceptionWithoutMovingFiles()
	{
		using var temp = new TempDirectory();
		var extractionDirectory = temp.CreateDirectory("extract");
		var modDirectory = Path.Combine(temp.Path, "mods", "Example");
		var deletionError = new IOException("locked");
		var script = LoadScript(File.ReadAllText(FixturePath));
		var logger = new RecordingLogger<Sut>();
		var mocker = new AutoMocker(MockBehavior.Strict);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		mocker.GetMock<ITempStorageService>().Setup(x => x.CreateTempDirectory())
			.Returns(new TempStorageService.TempDirectoryHandle(extractionDirectory, fileSystem.Object));
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ExtractEntriesFromArchive(It.IsAny<IEnumerable<string>>(), "archive.7z", extractionDirectory, true, null,
				CancellationToken.None))
			.Returns(Task.CompletedTask);
		fileSystem.Setup(x => x.DirectoryExists(modDirectory)).Returns(true);
		fileSystem.Setup(x => x.IsDirectoryEmpty(modDirectory)).Returns(false);
		fileSystem.Setup(x => x.SafeDeleteDirectory(modDirectory))
			.Returns(new FileSystemUtils.SafeDeleteResult.Error(deletionError));
		fileSystem.Setup(x => x.SafeDeleteDirectory(extractionDirectory)).Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
		var sut = new Sut(
			mocker.GetMock<ISevenZipService>().Object, mocker.GetMock<ITempStorageService>().Object,
			logger, fileSystem.Object, StringComparer.Ordinal, script, "archive.7z", temp.Path, "Example");

		var exception = await Assert.ThrowsAsync<ModDeletionException>(
			() => sut.Install([], null, null, CancellationToken.None));

		mocker.VerifyAll();
		Assert.Multiple(() =>
		{
			Assert.That(exception.ModName, Is.EqualTo("Example"));
			Assert.That(exception.InnerException, Is.SameAs(deletionError));
			var warnings = logger.Entries.Where(x => x.Level == LogLevel.Warning).ToArray();
			Assert.That(warnings, Has.Length.EqualTo(1));
			Assert.That(warnings[0].Message, Does.Contain("Example"));
		});
		fileSystem.Verify(x => x.MoveContents(It.IsAny<IEnumerable<string>>(), It.IsAny<string>()), Times.Never);
	}

	[TestCase("../Outside")]
	[TestCase("nested/Mod")]
	[TestCase("..")]
	[TestCase("Library.")]
	[TestCase("Library ")]
	[TestCase("Library. ")]
	public void Install_UnsafeModName_RejectsBeforeExtraction(string modName)
	{
		using var temp = new TempDirectory();
		var script = LoadScript(File.ReadAllText(FixturePath));
		var mocker = new AutoMocker(MockBehavior.Strict);
		var sut = new Sut(
			mocker.GetMock<ISevenZipService>().Object, mocker.GetMock<ITempStorageService>().Object,
			NullLogger<Sut>.Instance, mocker.GetMock<IFileSystemUtils>().Object, StringComparer.Ordinal, script, "archive.7z",
			temp.Path, modName);

		Assert.That(async () => await sut.Install([], null, null, CancellationToken.None),
			Throws.ArgumentException.With.Property("ParamName").EqualTo("modName"));
		mocker.GetMock<ISevenZipService>().VerifyNoOtherCalls();
		mocker.GetMock<ITempStorageService>().VerifyNoOtherCalls();
		mocker.GetMock<IFileSystemUtils>().VerifyNoOtherCalls();
	}

	[TestCase("<folder source=\"1. MD's Graphics Lite - Part 1\" destination=\"\"/>",
		"<file source=\"payload.txt\" destination=\"\"/>", "Only folders are supported")]
	[TestCase("<folder source=\"1. MD's Graphics Lite - Part 1\" destination=\"\"/>",
		"<folder source=\"payload\" destination=\"../outside\"/>", "Destination is not supported")]
	public void Install_UnsupportedRequiredFile_ThrowsBeforeExtraction(string oldXml, string newXml, string message)
	{
		using var temp = new TempDirectory();
		var extractionDirectory = temp.CreateDirectory("extract");
		var script = LoadScript(File.ReadAllText(FixturePath).Replace(oldXml, newXml, StringComparison.Ordinal));
		var mocker = new AutoMocker(MockBehavior.Strict);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		mocker.GetMock<ITempStorageService>().Setup(x => x.CreateTempDirectory())
			.Returns(new TempStorageService.TempDirectoryHandle(extractionDirectory, fileSystem.Object));
		fileSystem.Setup(x => x.SafeDeleteDirectory(extractionDirectory)).Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
		var sut = new Sut(
			mocker.GetMock<ISevenZipService>().Object, mocker.GetMock<ITempStorageService>().Object,
			NullLogger<Sut>.Instance, fileSystem.Object, StringComparer.Ordinal,
			script, "archive.7z", temp.Path, "Example");

		Assert.That(async () => await sut.Install([], null, null, CancellationToken.None),
			Throws.TypeOf<NotSupportedException>().With.Message.EqualTo(message));
		mocker.GetMock<ISevenZipService>().VerifyNoOtherCalls();
	}

	private static string FixturePath => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "ModuleConfig.xml");

	private static XmlScript LoadScript(string xml) => new XmlScriptType().LoadScript(xml, true);

	private sealed class RecordingLogger<T> : ILogger<T>
	{
		public ConcurrentQueue<LogEntry> Entries { get; } = new();

		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
			Func<TState, Exception?, string> formatter) =>
			Entries.Enqueue(new LogEntry(logLevel, formatter(state, exception), exception));

		public sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);
	}
}
