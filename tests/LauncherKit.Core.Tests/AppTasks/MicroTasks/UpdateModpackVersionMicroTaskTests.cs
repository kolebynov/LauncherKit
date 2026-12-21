using Microsoft.Extensions.Logging.Abstractions;
using NuGet.Versioning;
using R3;
using LauncherKit.Core.AppTasks.MicroTasks;
using LauncherKit.Core.FileStorage;
using LauncherKit.Core.Models;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Infrastructure;
using LauncherKit.TestSupport;

namespace LauncherKit.Core.Tests.AppTasks.MicroTasks;

[TestFixture]
public sealed class UpdateModpackVersionMicroTaskTests
{
	private const string ArchiveName = "patch.7z";
	private const string ArchivePath = @"C:\Downloads\patch.7z";

	[Test]
	public async Task Execute_ArchiveContainsVersionFile_ExtractsItInsteadOfWritingPatchVersion()
	{
		// Arrange
		using var temp = new TempDirectory();
		var versionFile = new SkyrimRelativePath(Path.Combine("MO2", "version.txt"));
		temp.CreateFile(versionFile.Path, "3.1.0");
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IFileStorageService>().Setup(x => x.GetFilePath(ArchiveName)).Returns(ArchivePath);
		var sevenZip = mocker.GetMock<ISevenZipService>();
		sevenZip.Setup(x => x.ContainsEntry(ArchivePath, versionFile.Path, CancellationToken.None)).ReturnsAsync(true);
		using var subject = new Subject<MicroTaskStep>();
		var steps = new List<MicroTaskStep>();
		using var subscription = subject.Subscribe(steps.Add);
		var stepsBeforeExtraction = -1;
		sevenZip.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(paths => paths.SequenceEqual(new[] { versionFile.Path })),
				ArchivePath, temp.Path, true, It.IsAny<Action<double>?>(), CancellationToken.None))
			.Callback<IEnumerable<string>, string, string, bool, Action<double>?, CancellationToken>(
				(_, _, destinationDirectory, _, progress, _) =>
				{
					stepsBeforeExtraction = steps.Count;
					File.WriteAllText(Path.Combine(destinationDirectory, versionFile.Path), "9.9.9");
					progress!(1);
				})
			.Returns(Task.CompletedTask);
		var sut = CreateSut(mocker, temp.Path, versionFile, "3.2.1");

		// Act
		await sut.Execute(subject, CancellationToken.None);

		// Assert
		var progressStep = steps.Single().Value as MicroTaskStep.Progress;
		using var recorder = new ObservableRecorder<Unit>(progressStep!.OperationProgress.ProgressObservable);
		Assert.Multiple(() =>
		{
			Assert.That(File.ReadAllText(Path.Combine(temp.Path, versionFile.Path)), Is.EqualTo("9.9.9"));
			Assert.That(stepsBeforeExtraction, Is.EqualTo(1));
			Assert.That(progressStep.OperationProgress.Operation, Is.EqualTo(sut.Description));
			Assert.That(progressStep.OperationProgress.Progress, Is.EqualTo(1));
			Assert.That(recorder.IsCompleted, Is.True);
		});
	}

	[Test]
	public async Task Execute_ArchiveMissingVersionFile_CreatesNestedDirectoriesAndWritesPatchVersion()
	{
		// Arrange
		using var temp = new TempDirectory();
		var versionFile = new SkyrimRelativePath(Path.Combine("MO2", "nested", "version.txt"));
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IFileStorageService>().Setup(x => x.GetFilePath(ArchiveName)).Returns(ArchivePath);
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ContainsEntry(ArchivePath, versionFile.Path, CancellationToken.None))
			.ReturnsAsync(false);
		var sut = CreateSut(mocker, temp.Path, versionFile, "3.2.1");
		using var subject = new Subject<MicroTaskStep>();

		// Act
		await sut.Execute(subject, CancellationToken.None);

		// Assert
		var versionFilePath = Path.Combine(temp.Path, versionFile.Path);
		Assert.Multiple(() =>
		{
			Assert.That(File.Exists(versionFilePath), Is.True);
			Assert.That(File.ReadAllText(versionFilePath), Is.EqualTo("3.2.1"));
		});
	}

	[Test]
	public async Task Execute_ArchiveMissingVersionFileWithPreviousVersion_ReplacesIt()
	{
		// Arrange
		using var temp = new TempDirectory();
		var versionFile = new SkyrimRelativePath(Path.Combine("MO2", "version.txt"));
		temp.CreateFile(versionFile.Path, "3.1.0");
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IFileStorageService>().Setup(x => x.GetFilePath(ArchiveName)).Returns(ArchivePath);
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ContainsEntry(ArchivePath, versionFile.Path, CancellationToken.None))
			.ReturnsAsync(false);
		var sut = CreateSut(mocker, temp.Path, versionFile, "3.2.1");
		using var subject = new Subject<MicroTaskStep>();

		// Act
		await sut.Execute(subject, CancellationToken.None);

		// Assert
		Assert.That(File.ReadAllText(Path.Combine(temp.Path, versionFile.Path)), Is.EqualTo("3.2.1"));
	}

	[Test]
	public async Task Execute_ExtractionFails_PropagatesFailureAndKeepsPreviousVersion()
	{
		// Arrange
		using var temp = new TempDirectory();
		var versionFile = new SkyrimRelativePath(Path.Combine("MO2", "version.txt"));
		temp.CreateFile(versionFile.Path, "3.1.0");
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IFileStorageService>().Setup(x => x.GetFilePath(ArchiveName)).Returns(ArchivePath);
		var sevenZip = mocker.GetMock<ISevenZipService>();
		sevenZip.Setup(x => x.ContainsEntry(ArchivePath, versionFile.Path, CancellationToken.None)).ReturnsAsync(true);
		sevenZip.Setup(x => x.ExtractEntriesFromArchive(
				It.IsAny<IEnumerable<string>>(), ArchivePath, temp.Path, true, It.IsAny<Action<double>?>(),
				CancellationToken.None))
			.ThrowsAsync(new InvalidOperationException("7-Zip failed"));
		var sut = CreateSut(mocker, temp.Path, versionFile, "3.2.1");
		using var subject = new Subject<MicroTaskStep>();

		// Act
		// Assert
		Assert.That(async () => await sut.Execute(subject, CancellationToken.None),
			Throws.InvalidOperationException.With.Message.EqualTo("7-Zip failed"));
		Assert.That(File.ReadAllText(Path.Combine(temp.Path, versionFile.Path)), Is.EqualTo("3.1.0"));
	}

	[Test]
	public async Task Execute_ExtractionCancelled_PropagatesCancellationAndKeepsPreviousVersion()
	{
		// Arrange
		using var temp = new TempDirectory();
		var versionFile = new SkyrimRelativePath(Path.Combine("MO2", "version.txt"));
		temp.CreateFile(versionFile.Path, "3.1.0");
		using var cancellation = new CancellationTokenSource();
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IFileStorageService>().Setup(x => x.GetFilePath(ArchiveName)).Returns(ArchivePath);
		var sevenZip = mocker.GetMock<ISevenZipService>();
		sevenZip.Setup(x => x.ContainsEntry(ArchivePath, versionFile.Path, cancellation.Token)).ReturnsAsync(true);
		sevenZip.Setup(x => x.ExtractEntriesFromArchive(
				It.IsAny<IEnumerable<string>>(), ArchivePath, temp.Path, true, It.IsAny<Action<double>?>(),
				cancellation.Token))
			.Returns(() =>
			{
				cancellation.Cancel();
				return Task.FromCanceled(cancellation.Token);
			});
		var sut = CreateSut(mocker, temp.Path, versionFile, "3.2.1");
		using var subject = new Subject<MicroTaskStep>();

		// Act
		// Assert
		Assert.That(async () => await sut.Execute(subject, cancellation.Token),
			Throws.InstanceOf<OperationCanceledException>());
		Assert.That(File.ReadAllText(Path.Combine(temp.Path, versionFile.Path)), Is.EqualTo("3.1.0"));
	}

	[Test]
	public async Task Execute_WriteCancelledAfterStagedWrite_KeepsPreviousVersionAndRemovesTempFile()
	{
		// Arrange
		using var temp = new TempDirectory();
		var versionFile = new SkyrimRelativePath(Path.Combine("MO2", "version.txt"));
		var versionFilePath = temp.CreateFile(versionFile.Path, "3.1.0");
		var versionDirectory = Path.GetDirectoryName(versionFilePath)!;
		var stagedPathPrefix = $"{versionFilePath}.";
		using var cancellation = new CancellationTokenSource();
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IFileStorageService>().Setup(x => x.GetFilePath(ArchiveName)).Returns(ArchivePath);
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ContainsEntry(ArchivePath, versionFile.Path, cancellation.Token))
			.ReturnsAsync(false);
		var realFileSystem = new FileSystemUtils(NullLogger<FileSystemUtils>.Instance);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.EnsureDirectoryExists(versionDirectory, true));
		string? stagedPath = null;
		fileSystem.Setup(x => x.WriteAllText(
				It.Is<string>(path => path.StartsWith(stagedPathPrefix, StringComparison.Ordinal) &&
					path.EndsWith(".tmp", StringComparison.Ordinal)),
				"3.2.1", cancellation.Token))
			.Callback<string, string, CancellationToken>((path, contents, _) =>
			{
				stagedPath = path;
				File.WriteAllText(path, contents);
				cancellation.Cancel();
			})
			.Returns(Task.CompletedTask);
		fileSystem.Setup(x => x.SafeDeleteFile(
				It.Is<string>(path => path.StartsWith(stagedPathPrefix, StringComparison.Ordinal) &&
					path.EndsWith(".tmp", StringComparison.Ordinal))))
			.Returns<string>(path => realFileSystem.SafeDeleteFile(path));
		var sut = CreateSut(mocker, temp.Path, versionFile, "3.2.1", fileSystem.Object);
		using var subject = new Subject<MicroTaskStep>();

		// Act
		// Assert
		Assert.That(async () => await sut.Execute(subject, cancellation.Token),
			Throws.InstanceOf<OperationCanceledException>());
		Assert.That(stagedPath, Is.Not.Null);
		Assert.Multiple(() =>
		{
			Assert.That(File.ReadAllText(versionFilePath), Is.EqualTo("3.1.0"));
			Assert.That(File.Exists(stagedPath), Is.False);
			Assert.That(Directory.GetFiles(temp.Path, "*.tmp", SearchOption.AllDirectories), Is.Empty);
		});
		fileSystem.Verify(x => x.SafeDeleteFile(stagedPath!), Times.Once);
		fileSystem.Verify(x => x.MoveFile(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
	}

	[Test]
	public async Task Execute_WriteCancelledAfterProbe_KeepsPreviousVersion()
	{
		// Arrange
		using var temp = new TempDirectory();
		var versionFile = new SkyrimRelativePath(Path.Combine("MO2", "version.txt"));
		temp.CreateFile(versionFile.Path, "3.1.0");
		using var cancellation = new CancellationTokenSource();
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IFileStorageService>().Setup(x => x.GetFilePath(ArchiveName)).Returns(ArchivePath);
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ContainsEntry(ArchivePath, versionFile.Path, cancellation.Token))
			.Callback(() => cancellation.Cancel())
			.ReturnsAsync(false);
		var sut = CreateSut(mocker, temp.Path, versionFile, "3.2.1");
		using var subject = new Subject<MicroTaskStep>();

		// Act
		// Assert
		Assert.That(async () => await sut.Execute(subject, cancellation.Token),
			Throws.InstanceOf<OperationCanceledException>());
		Assert.That(File.ReadAllText(Path.Combine(temp.Path, versionFile.Path)), Is.EqualTo("3.1.0"));
	}

	private static UpdateModpackVersionMicroTask CreateSut(AutoMocker mocker, string skyrimDirectory,
		SkyrimRelativePath versionFile, string patchVersion, IFileSystemUtils? fileSystemUtils = null) =>
		new(mocker.GetMock<IFileStorageService>().Object, mocker.GetMock<ISevenZipService>().Object,
			fileSystemUtils ?? new FileSystemUtils(NullLogger<FileSystemUtils>.Instance), ArchiveName, skyrimDirectory,
			versionFile, NuGetVersion.Parse(patchVersion));
}
