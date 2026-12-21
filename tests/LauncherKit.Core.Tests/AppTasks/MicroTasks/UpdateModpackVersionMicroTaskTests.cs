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
	// AutoMocker resolves both string arguments (archive key and Skyrim directory) by type.
	private const string SharedPath = @"C:\LauncherKit\Shared";
	private const string ArchivePath = @"C:\Downloads\patch.7z";
	private const string PatchVersion = "3.2.1+build.7";

	[Test]
	public async Task Execute_ArchiveContainsVersionFile_ExtractsItInsteadOfWritingPatchVersion()
	{
		// Arrange
		var versionFile = new SkyrimRelativePath(Path.Combine("MO2", "version.txt"));
		var mocker = CreateMocker();
		var sevenZip = mocker.GetMock<ISevenZipService>();
		sevenZip.Setup(x => x.ContainsEntry(ArchivePath, versionFile.Path, CancellationToken.None)).ReturnsAsync(true);
		using var subject = new Subject<MicroTaskStep>();
		var steps = new List<MicroTaskStep>();
		using var subscription = subject.Subscribe(steps.Add);
		var stepsBeforeExtraction = -1;
		sevenZip.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(paths => paths.SequenceEqual(new[] { versionFile.Path })),
				ArchivePath, SharedPath, true, It.IsAny<Action<double>?>(), CancellationToken.None))
			.Callback<IEnumerable<string>, string, string, bool, Action<double>?, CancellationToken>(
				(_, _, _, _, progress, _) =>
				{
					stepsBeforeExtraction = steps.Count;
					progress!(1);
				})
			.Returns(Task.CompletedTask);
		var sut = CreateSut(mocker, versionFile);

		// Act
		await sut.Execute(subject, CancellationToken.None);

		// Assert
		var progressStep = steps.Single().Value as MicroTaskStep.Progress;
		using var recorder = new ObservableRecorder<Unit>(progressStep!.OperationProgress.ProgressObservable);
		Assert.Multiple(() =>
		{
			Assert.That(stepsBeforeExtraction, Is.EqualTo(1));
			Assert.That(progressStep.OperationProgress.Operation, Is.EqualTo(sut.Description));
			Assert.That(progressStep.OperationProgress.Progress, Is.EqualTo(1));
			Assert.That(recorder.IsCompleted, Is.True);
		});
		mocker.GetMock<IFileStorageService>().Verify(x => x.GetFilePath(SharedPath), Times.Once);
		sevenZip.VerifyAll();
		mocker.GetMock<IFileSystemUtils>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task Execute_ArchiveMissingVersionFile_StagesFullVersionAndReplacesDestination()
	{
		// Arrange
		var versionFile = new SkyrimRelativePath(Path.Combine("MO2", "nested", "version.txt"));
		var versionFilePath = versionFile.ToAbsolute(SharedPath);
		var versionDirectory = Path.GetDirectoryName(versionFilePath)!;
		var mocker = CreateMocker();
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ContainsEntry(ArchivePath, versionFile.Path, CancellationToken.None))
			.ReturnsAsync(false);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.EnsureDirectoryExists(versionDirectory, true));
		string? stagedPath = null;
		fileSystem.Setup(x => x.WriteAllText(
				It.Is<string>(path => IsStagedPath(path, versionFilePath)),
				PatchVersion, CancellationToken.None))
			.Callback<string, string, CancellationToken>((path, _, _) => stagedPath = path)
			.Returns(Task.CompletedTask);
		fileSystem.Setup(x => x.MoveFile(
				It.Is<string>(source => source == stagedPath),
				versionFilePath, true));
		var sut = CreateSut(mocker, versionFile);
		using var subject = new Subject<MicroTaskStep>();

		// Act
		await sut.Execute(subject, CancellationToken.None);

		// Assert
		Assert.That(stagedPath, Is.Not.Null);
		fileSystem.Verify(x => x.EnsureDirectoryExists(versionDirectory, true), Times.Once);
		fileSystem.Verify(x => x.WriteAllText(stagedPath!, PatchVersion, CancellationToken.None), Times.Once);
		fileSystem.Verify(x => x.MoveFile(stagedPath!, versionFilePath, true), Times.Once);
		fileSystem.Verify(x => x.SafeDeleteFile(It.IsAny<string>()), Times.Never);
	}

	[Test]
	public async Task Execute_ExtractionFails_PropagatesFailureWithoutWritingVersion()
	{
		// Arrange
		var versionFile = new SkyrimRelativePath(Path.Combine("MO2", "version.txt"));
		var mocker = CreateMocker();
		var sevenZip = mocker.GetMock<ISevenZipService>();
		sevenZip.Setup(x => x.ContainsEntry(ArchivePath, versionFile.Path, CancellationToken.None)).ReturnsAsync(true);
		var cause = new InvalidOperationException("7-Zip failed");
		sevenZip.Setup(x => x.ExtractEntriesFromArchive(
				It.IsAny<IEnumerable<string>>(), ArchivePath, SharedPath, true, It.IsAny<Action<double>?>(),
				CancellationToken.None))
			.ThrowsAsync(cause);
		var sut = CreateSut(mocker, versionFile);
		using var subject = new Subject<MicroTaskStep>();

		// Act
		var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
			async () => await sut.Execute(subject, CancellationToken.None));

		// Assert
		Assert.That(thrown, Is.SameAs(cause));
		mocker.GetMock<IFileSystemUtils>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task Execute_ExtractionCancelled_PropagatesCancellationWithoutWritingVersion()
	{
		// Arrange
		var versionFile = new SkyrimRelativePath(Path.Combine("MO2", "version.txt"));
		using var cancellation = new CancellationTokenSource();
		var mocker = CreateMocker();
		var sevenZip = mocker.GetMock<ISevenZipService>();
		sevenZip.Setup(x => x.ContainsEntry(ArchivePath, versionFile.Path, cancellation.Token)).ReturnsAsync(true);
		sevenZip.Setup(x => x.ExtractEntriesFromArchive(
				It.IsAny<IEnumerable<string>>(), ArchivePath, SharedPath, true, It.IsAny<Action<double>?>(),
				cancellation.Token))
			.Returns(() =>
			{
				cancellation.Cancel();
				return Task.FromCanceled(cancellation.Token);
			});
		var sut = CreateSut(mocker, versionFile);
		using var subject = new Subject<MicroTaskStep>();

		// Act
		var thrown = await Assert.CatchAsync<OperationCanceledException>(
			async () => await sut.Execute(subject, cancellation.Token));

		// Assert
		Assert.That(thrown.CancellationToken, Is.EqualTo(cancellation.Token));
		mocker.GetMock<IFileSystemUtils>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task Execute_WriteCancelledAfterProbe_KeepsPreviousVersion()
	{
		// Arrange
		var versionFile = new SkyrimRelativePath(Path.Combine("MO2", "version.txt"));
		using var cancellation = new CancellationTokenSource();
		var mocker = CreateMocker();
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ContainsEntry(ArchivePath, versionFile.Path, cancellation.Token))
			.Callback(() => cancellation.Cancel())
			.ReturnsAsync(false);
		var sut = CreateSut(mocker, versionFile);
		using var subject = new Subject<MicroTaskStep>();

		// Act
		var thrown = await Assert.CatchAsync<OperationCanceledException>(
			async () => await sut.Execute(subject, cancellation.Token));

		// Assert
		Assert.That(thrown.CancellationToken, Is.EqualTo(cancellation.Token));
		mocker.GetMock<IFileSystemUtils>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task Execute_WriteCancelledAfterStagedWrite_KeepsPreviousVersionAndRemovesTempFile()
	{
		// Arrange
		var versionFile = new SkyrimRelativePath(Path.Combine("MO2", "version.txt"));
		var versionFilePath = versionFile.ToAbsolute(SharedPath);
		var versionDirectory = Path.GetDirectoryName(versionFilePath)!;
		using var cancellation = new CancellationTokenSource();
		var mocker = CreateMocker();
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ContainsEntry(ArchivePath, versionFile.Path, cancellation.Token))
			.ReturnsAsync(false);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.EnsureDirectoryExists(versionDirectory, true));
		string? stagedPath = null;
		fileSystem.Setup(x => x.WriteAllText(
				It.Is<string>(path => IsStagedPath(path, versionFilePath)),
				PatchVersion, cancellation.Token))
			.Callback<string, string, CancellationToken>((path, _, _) =>
			{
				stagedPath = path;
				cancellation.Cancel();
			})
			.Returns(Task.CompletedTask);
		fileSystem.Setup(x => x.SafeDeleteFile(
				It.Is<string>(path => IsStagedPath(path, versionFilePath))))
			.Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
		var sut = CreateSut(mocker, versionFile);
		using var subject = new Subject<MicroTaskStep>();

		// Act
		var thrown = await Assert.CatchAsync<OperationCanceledException>(
			async () => await sut.Execute(subject, cancellation.Token));

		// Assert
		Assert.That(stagedPath, Is.Not.Null);
		Assert.That(thrown.CancellationToken, Is.EqualTo(cancellation.Token));
		fileSystem.Verify(x => x.EnsureDirectoryExists(versionDirectory, true), Times.Once);
		fileSystem.Verify(x => x.WriteAllText(stagedPath!, PatchVersion, cancellation.Token), Times.Once);
		fileSystem.Verify(x => x.SafeDeleteFile(stagedPath!), Times.Once);
		fileSystem.Verify(x => x.MoveFile(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
	}

	[TestCase(false)]
	[TestCase(true)]
	public async Task Execute_PublicationFails_RemovesStagedFileAndRethrows(bool failOnMove)
	{
		// Arrange
		var versionFile = new SkyrimRelativePath(Path.Combine("MO2", "version.txt"));
		var versionFilePath = versionFile.ToAbsolute(SharedPath);
		var versionDirectory = Path.GetDirectoryName(versionFilePath)!;
		var mocker = CreateMocker();
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ContainsEntry(ArchivePath, versionFile.Path, CancellationToken.None))
			.ReturnsAsync(false);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.EnsureDirectoryExists(versionDirectory, true));
		var failure = new IOException(failOnMove ? "move failed" : "write failed");
		string? stagedPath = null;
		fileSystem.Setup(x => x.WriteAllText(
				It.Is<string>(path => IsStagedPath(path, versionFilePath)),
				PatchVersion, CancellationToken.None))
			.Callback<string, string, CancellationToken>((path, _, _) => stagedPath = path)
			.Returns(failOnMove ? Task.CompletedTask : Task.FromException(failure));
		if (failOnMove)
		{
			fileSystem.Setup(x => x.MoveFile(It.Is<string>(source => source == stagedPath), versionFilePath, true))
				.Throws(failure);
		}
		fileSystem.Setup(x => x.SafeDeleteFile(
				It.Is<string>(path => IsStagedPath(path, versionFilePath))))
			.Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
		var sut = CreateSut(mocker, versionFile);
		using var subject = new Subject<MicroTaskStep>();

		// Act
		var thrown = await Assert.ThrowsAsync<IOException>(
			async () => await sut.Execute(subject, CancellationToken.None));

		// Assert
		Assert.That(stagedPath, Is.Not.Null);
		Assert.That(thrown, Is.SameAs(failure));
		fileSystem.Verify(x => x.WriteAllText(stagedPath!, PatchVersion, CancellationToken.None), Times.Once);
		fileSystem.Verify(x => x.SafeDeleteFile(stagedPath!), Times.Once);
		fileSystem.Verify(x => x.MoveFile(It.IsAny<string>(), versionFilePath, true),
			failOnMove ? Times.Once() : Times.Never());
	}

	private static AutoMocker CreateMocker()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IFileStorageService>()
			.Setup(x => x.GetFilePath(SharedPath))
			.Returns(ArchivePath);
		return mocker;
	}

	private static UpdateModpackVersionMicroTask CreateSut(AutoMocker mocker, SkyrimRelativePath versionFile)
	{
		mocker.Use(SharedPath);
		mocker.Use(versionFile);
		mocker.Use(NuGetVersion.Parse(PatchVersion));
		return mocker.CreateInstance<UpdateModpackVersionMicroTask>();
	}

	private static bool IsStagedPath(string path, string versionFilePath) =>
		path != versionFilePath && Path.GetDirectoryName(path) == Path.GetDirectoryName(versionFilePath);
}
