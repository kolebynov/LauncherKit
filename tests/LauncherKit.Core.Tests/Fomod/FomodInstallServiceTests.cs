﻿using System.Collections.Concurrent;
using System.Globalization;
using System.Security;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LauncherKit.Core.Fomod;
using LauncherKit.Core.Models;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Infrastructure;
using LauncherKit.TestSupport;

namespace LauncherKit.Core.Tests.Fomod;

[TestFixture]
public sealed class FomodInstallServiceTests
{
	[Test]
	public async Task CreateInstaller_ModuleConfiguration_ParsesTitleAndSteps()
	{
		// Arrange
		using var temp = new TempDirectory();
		var extractionDirectory = temp.CreateDirectory("extract");
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = temp.Path });
		mocker.Use<Microsoft.Extensions.Logging.ILogger<LauncherKit.Core.Fomod.FomodInstaller>>(
			NullLogger<LauncherKit.Core.Fomod.FomodInstaller>.Instance);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.ReadAllText(Path.Combine(extractionDirectory, "ModuleConfig.xml"), CancellationToken.None))
			.ReturnsAsync(File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "ModuleConfig.xml")));
		fileSystem.Setup(x => x.GetDirectories(extractionDirectory)).Returns(Array.Empty<string>());
		fileSystem.Setup(x => x.SafeDeleteDirectory(extractionDirectory))
			.Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
		var modDirectory = Path.Combine(temp.Path, ProductTestSupport.CreateProduct().ModOrganizerDirectoryName, "mods", "Example Mod");
		fileSystem.Setup(x => x.DirectoryExists(modDirectory)).Returns(false);
		fileSystem.Setup(x => x.SafeDeleteDirectory(modDirectory))
			.Returns(FileSystemUtils.SafeDeleteResult.NotExist.Instance);
		fileSystem.Setup(x => x.MoveContents(
			It.Is<IEnumerable<string>>(directories => !directories.Any()), modDirectory));
		mocker.GetMock<ITempStorageService>()
			.Setup(x => x.CreateTempDirectory())
			.Returns(new TempStorageService.TempDirectoryHandle(extractionDirectory, fileSystem.Object));
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(paths => paths.SequenceEqual(new[] { "FOMOD/ModuleConfig.xml" })),
				"archive.7z", extractionDirectory, false, null, CancellationToken.None))
			.Returns(Task.CompletedTask);
		mocker.Use<IComparer<string>>(StringComparer.OrdinalIgnoreCase);
		var sut = mocker.CreateInstance<FomodInstallService>();
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(paths => paths.SequenceEqual(new[] { "1. MD's Graphics Lite - Part 1" })),
				"archive.7z", extractionDirectory, true, null, CancellationToken.None))
			.Returns(Task.CompletedTask);

		// Act
		var installer = await sut.CreateInstaller("archive.7z", "Example Mod", CancellationToken.None);
		await installer.Install([], null, null, CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(installer.Title, Is.EqualTo("Установка MD's Graphics Lite"));
			Assert.That(installer.Choices.Steps, Is.Not.Empty);
		});
		mocker.GetMock<ISevenZipService>().Verify(
			x => x.ListArchiveEntries(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
		// One temp directory for the configuration read and one for the installer's extraction; no image batch.
		mocker.GetMock<ITempStorageService>().Verify(x => x.CreateTempDirectory(), Times.Exactly(2));
	}

	[Test]
	public async Task CreateInstaller_CancellationToken_PropagatesToExtractionAndConfigurationRead()
	{
		// Arrange
		using var temp = new TempDirectory();
		var extractionDirectory = temp.CreateDirectory("extract");
		using var cancellation = new CancellationTokenSource();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = temp.Path });
		mocker.Use<Microsoft.Extensions.Logging.ILogger<LauncherKit.Core.Fomod.FomodInstaller>>(
			NullLogger<LauncherKit.Core.Fomod.FomodInstaller>.Instance);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		var configPath = Path.Combine(extractionDirectory, "ModuleConfig.xml");
		fileSystem.Setup(x => x.ReadAllText(configPath, cancellation.Token))
			.ReturnsAsync(File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "ModuleConfig.xml")));
		fileSystem.Setup(x => x.SafeDeleteDirectory(extractionDirectory))
			.Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
		mocker.GetMock<ITempStorageService>()
			.Setup(x => x.CreateTempDirectory())
			.Returns(new TempStorageService.TempDirectoryHandle(extractionDirectory, fileSystem.Object));
		var sevenZip = mocker.GetMock<ISevenZipService>();
		sevenZip.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(paths => paths.SequenceEqual(new[] { "FOMOD/ModuleConfig.xml" })),
				"archive.7z", extractionDirectory, false, null, cancellation.Token))
			.Returns(Task.CompletedTask);
		mocker.Use<IComparer<string>>(StringComparer.OrdinalIgnoreCase);
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		var installer = await sut.CreateInstaller("archive.7z", "Example Mod", cancellation.Token);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(installer.Title, Is.EqualTo("Установка MD's Graphics Lite"));
			sevenZip.Verify(x => x.ExtractEntriesFromArchive(
				It.IsAny<IEnumerable<string>>(), "archive.7z", extractionDirectory, false, null, cancellation.Token), Times.Once);
			fileSystem.Verify(x => x.ReadAllText(configPath, cancellation.Token), Times.Once);
		});
	}

	[Test]
	public async Task CreateInstaller_CancelledAfterExtraction_PropagatesCancellationWithoutParsingConfiguration()
	{
		// Arrange
		using var temp = new TempDirectory();
		var extractionDirectory = temp.CreateDirectory("extract");
		using var cancellation = new CancellationTokenSource();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = temp.Path });
		mocker.Use<Microsoft.Extensions.Logging.ILogger<LauncherKit.Core.Fomod.FomodInstaller>>(
			NullLogger<LauncherKit.Core.Fomod.FomodInstaller>.Instance);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		var configPath = Path.Combine(extractionDirectory, "ModuleConfig.xml");
		fileSystem.Setup(x => x.ReadAllText(configPath, cancellation.Token))
			.Returns(() => Task.FromCanceled<string>(cancellation.Token));
		fileSystem.Setup(x => x.SafeDeleteDirectory(extractionDirectory))
			.Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
		mocker.GetMock<ITempStorageService>()
			.Setup(x => x.CreateTempDirectory())
			.Returns(new TempStorageService.TempDirectoryHandle(extractionDirectory, fileSystem.Object));
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(paths => paths.SequenceEqual(new[] { "FOMOD/ModuleConfig.xml" })),
				"archive.7z", extractionDirectory, false, null, cancellation.Token))
			.Callback(() => cancellation.Cancel())
			.Returns(Task.CompletedTask);
		mocker.Use<IComparer<string>>(StringComparer.OrdinalIgnoreCase);
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		var exception = await Assert.CatchAsync<OperationCanceledException>(
			() => sut.CreateInstaller("archive.7z", "Example Mod", cancellation.Token));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(exception.CancellationToken, Is.EqualTo(cancellation.Token));
			fileSystem.Verify(x => x.ReadAllText(configPath, cancellation.Token), Times.Once);
		});
	}

	[TestCase("Library.")]
	[TestCase("Library ")]
	[TestCase("Library. ")]
	public void CreateInstaller_AliasedModName_RejectsBeforeExtraction(string modName)
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = temp.Path });
		mocker.Use<Microsoft.Extensions.Logging.ILogger<LauncherKit.Core.Fomod.FomodInstaller>>(
			NullLogger<LauncherKit.Core.Fomod.FomodInstaller>.Instance);
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		// Assert
		Assert.That(async () => await sut.CreateInstaller("archive.7z", modName, CancellationToken.None),
			Throws.ArgumentException.With.Property(nameof(ArgumentException.ParamName)).EqualTo("modName"));
		mocker.GetMock<ISevenZipService>().VerifyNoOtherCalls();
		mocker.GetMock<ITempStorageService>().VerifyNoOtherCalls();
		mocker.GetMock<IFileSystemUtils>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task CreateInstaller_ValidOptionImages_MatchesMixedCaseAndSeparatorsOnceAndSharesEncodedImage()
	{
		// Arrange
		using var temp = new TempDirectory();
		var imageDirectory = temp.CreateDirectory("images");
		var configXml = CreateImageConfig(@"preview\My Image.PNG", "PREVIEW/my image.png");
		var (mocker, sevenZip, fileSystem, extractionDirectory) = ArrangeService(temp, configXml, imageDirectory);
		var entry = new ArchiveEntry(@"PREVIEW\My Image.png", 4, false);
		sevenZip.Setup(x => x.ListArchiveEntries("archive.7z", CancellationToken.None))
			.Returns(ToAsyncEnumerable(new ArchiveEntry("PREVIEW", 0, true), entry));
		sevenZip.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(selectors => selectors.SequenceEqual(new[] { @"PREVIEW\My Image.png" })),
				"archive.7z", imageDirectory, true, null, CancellationToken.None))
			.Returns(Task.CompletedTask);
		var relativePath = Path.Combine("PREVIEW", "My Image.png");
		var extractedPath = Path.Combine(imageDirectory, relativePath);
		fileSystem.Setup(x => x.GetFullPath(".", imageDirectory)).Returns(imageDirectory);
		fileSystem.Setup(x => x.GetFullPath(relativePath, imageDirectory)).Returns(extractedPath);
		fileSystem.Setup(x => x.IsReparsePoint(Path.Combine(imageDirectory, "PREVIEW"))).Returns(false);
		fileSystem.Setup(x => x.IsReparsePoint(extractedPath)).Returns(false);
		fileSystem.Setup(x => x.FileExists(extractedPath)).Returns(true);
		byte[] bytes = [1, 2, 3, 4];
		fileSystem.Setup(x => x.ReadAllBytes(extractedPath, FomodInstallService.MaxImageBytes, CancellationToken.None))
			.ReturnsAsync(bytes);
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		var installer = await sut.CreateInstaller("archive.7z", "Example Mod", CancellationToken.None);

		// Assert
		var options = installer.Choices.Steps.Single().Options;
		mocker.VerifyAll();
		Assert.Multiple(() =>
		{
			Assert.That(options, Has.Count.EqualTo(2));
			Assert.That(options[0].Image, Is.Not.Null);
			Assert.That(options[0].Image, Is.SameAs(options[1].Image));
			Assert.That(options[0].Image!.Content.ToArray(), Is.EqualTo(bytes));
			Assert.That(extractionDirectory, Is.Not.EqualTo(imageDirectory));
		});
	}

	[Test]
	public async Task CreateInstaller_UnsafeImagePaths_AreIgnoredWithoutListingOrImageExtraction()
	{
		// Arrange
		using var temp = new TempDirectory();
		var logger = new RecordingLogger<LauncherKit.Core.Fomod.FomodInstaller>();
		string[] invalidPaths =
		[
			"../outside.png",
			"http://example.com/outside.png",
			@"C:\outside.png",
			@"dir\..\outside.png",
			"stream:ads.png",
			"trailing.png.",
			"CON.png",
			"@list.png",
			"-switch.png",
			"quote\"x.png",
			"wild*.png",
			"COM¹.png",
			"folder/LPT².png",
			"COM³/child.png",
		];
		var (mocker, sevenZip, _, _) = ArrangeService(temp, CreateImageConfig(invalidPaths), null, logger);
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		var installer = await sut.CreateInstaller("archive.7z", "Example Mod", CancellationToken.None);

		// Assert
		mocker.VerifyAll();
		sevenZip.Verify(x => x.ListArchiveEntries(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
		Assert.Multiple(() =>
		{
			Assert.That(installer.Choices.Steps.Single().Options.All(x => x.Image is null), Is.True);
			Assert.That(logger.Entries.Count(x => x.Level == LogLevel.Warning), Is.EqualTo(invalidPaths.Length));
		});
	}

	[Test]
	public async Task CreateInstaller_UnavailableOrInvalidArchiveImageEntries_AreOmittedWhileValidImageLoads()
	{
		// Arrange
		using var temp = new TempDirectory();
		var imageDirectory = temp.CreateDirectory("images");
		var logger = new RecordingLogger<LauncherKit.Core.Fomod.FomodInstaller>();
		var configXml = CreateImageConfig("missing.png", "dup.png", "directory.png", "big.png", "ok.png");
		var (mocker, sevenZip, fileSystem, _) = ArrangeService(temp, configXml, imageDirectory, logger);
		ArchiveEntry[] entries =
		[
			new("unrelated.png", 4, false),
			new("DUP.png", 4, false),
			new("dup.png", 4, false),
			new("directory.png", 0, true),
			new("big.png", FomodInstallService.MaxImageBytes + 1, false),
			new("OK.PNG", 2, false),
		];
		sevenZip.Setup(x => x.ListArchiveEntries("archive.7z", CancellationToken.None))
			.Returns(ToAsyncEnumerable(entries));
		sevenZip.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(selectors => selectors.SequenceEqual(new[] { "OK.PNG" })),
				"archive.7z", imageDirectory, true, null, CancellationToken.None))
			.Returns(Task.CompletedTask);
		var extractedPath = Path.Combine(imageDirectory, "OK.PNG");
		fileSystem.Setup(x => x.GetFullPath(".", imageDirectory)).Returns(imageDirectory);
		fileSystem.Setup(x => x.GetFullPath("OK.PNG", imageDirectory)).Returns(extractedPath);
		fileSystem.Setup(x => x.IsReparsePoint(extractedPath)).Returns(false);
		fileSystem.Setup(x => x.FileExists(extractedPath)).Returns(true);
		byte[] bytes = [7, 8];
		fileSystem.Setup(x => x.ReadAllBytes(extractedPath, FomodInstallService.MaxImageBytes, CancellationToken.None))
			.ReturnsAsync(bytes);
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		var installer = await sut.CreateInstaller("archive.7z", "Example Mod", CancellationToken.None);

		// Assert
		var options = installer.Choices.Steps.Single().Options;
		mocker.VerifyAll();
		Assert.Multiple(() =>
		{
			Assert.That(options.Take(4).All(x => x.Image is null), Is.True);
			Assert.That(options[4].Image, Is.Not.Null);
			Assert.That(options[4].Image!.Content.ToArray(), Is.EqualTo(bytes));
			Assert.That(logger.Entries.Any(x => x.Message.Contains("not found", StringComparison.Ordinal)), Is.True);
			Assert.That(logger.Entries.Any(x => x.Message.Contains("more than one", StringComparison.Ordinal)), Is.True);
			Assert.That(logger.Entries.Any(x => x.Message.Contains("directory", StringComparison.Ordinal)), Is.True);
			Assert.That(logger.Entries.Any(x => x.Message.Contains("too large", StringComparison.Ordinal)), Is.True);
		});
	}

	[Test]
	public async Task CreateInstaller_ReparsePointOrChangedExtractedSize_OmitsImageAndDisposesImageTemp()
	{
		// Arrange
		using var temp = new TempDirectory();
		var imageDirectory = temp.CreateDirectory("images");
		var logger = new RecordingLogger<LauncherKit.Core.Fomod.FomodInstaller>();
		var configXml = CreateImageConfig("link.png", "changed.png");
		var (mocker, sevenZip, fileSystem, _) = ArrangeService(temp, configXml, imageDirectory, logger);
		ArchiveEntry[] entries =
		[
			new("link.png", 2, false),
			new("changed.png", 2, false),
		];
		sevenZip.Setup(x => x.ListArchiveEntries("archive.7z", CancellationToken.None))
			.Returns(ToAsyncEnumerable(entries));
		sevenZip.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(selectors => selectors.SequenceEqual(new[] { "link.png", "changed.png" })),
				"archive.7z", imageDirectory, true, null, CancellationToken.None))
			.Returns(Task.CompletedTask);
		var linkPath = Path.Combine(imageDirectory, "link.png");
		var changedPath = Path.Combine(imageDirectory, "changed.png");
		fileSystem.Setup(x => x.GetFullPath(".", imageDirectory)).Returns(imageDirectory);
		fileSystem.Setup(x => x.GetFullPath("link.png", imageDirectory)).Returns(linkPath);
		fileSystem.Setup(x => x.GetFullPath("changed.png", imageDirectory)).Returns(changedPath);
		fileSystem.Setup(x => x.IsReparsePoint(linkPath)).Returns(true);
		fileSystem.Setup(x => x.IsReparsePoint(changedPath)).Returns(false);
		fileSystem.Setup(x => x.FileExists(changedPath)).Returns(true);
		byte[] changedBytes = [1, 2, 3];
		fileSystem.Setup(x => x.ReadAllBytes(changedPath, FomodInstallService.MaxImageBytes, CancellationToken.None))
			.ReturnsAsync(changedBytes);
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		var installer = await sut.CreateInstaller("archive.7z", "Example Mod", CancellationToken.None);

		// Assert
		mocker.VerifyAll();
		fileSystem.Verify(x => x.ReadAllBytes(linkPath, It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
		fileSystem.Verify(x => x.SafeDeleteDirectory(imageDirectory), Times.Once);
		Assert.Multiple(() =>
		{
			Assert.That(installer.Choices.Steps.Single().Options.All(x => x.Image is null), Is.True);
			Assert.That(logger.Entries.Count(x => x.Level == LogLevel.Warning), Is.EqualTo(2));
		});
	}

	[Test]
	public async Task CreateInstaller_ImageExtractionFails_OmitsAllImagesAndDisposesTempDirectories()
	{
		// Arrange
		using var temp = new TempDirectory();
		var imageDirectory = temp.CreateDirectory("images");
		var logger = new RecordingLogger<LauncherKit.Core.Fomod.FomodInstaller>();
		var (mocker, sevenZip, fileSystem, extractionDirectory) =
			ArrangeService(temp, CreateImageConfig("ok.png"), imageDirectory, logger);
		sevenZip.Setup(x => x.ListArchiveEntries("archive.7z", CancellationToken.None))
			.Returns(ToAsyncEnumerable(new ArchiveEntry("ok.png", 2, false)));
		sevenZip.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(selectors => selectors.SequenceEqual(new[] { "ok.png" })),
				"archive.7z", imageDirectory, true, null, CancellationToken.None))
			.ThrowsAsync(new IOException("extract failed"));
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		var installer = await sut.CreateInstaller("archive.7z", "Example Mod", CancellationToken.None);

		// Assert
		mocker.VerifyAll();
		fileSystem.Verify(x => x.SafeDeleteDirectory(extractionDirectory), Times.Once);
		fileSystem.Verify(x => x.SafeDeleteDirectory(imageDirectory), Times.Once);
		Assert.Multiple(() =>
		{
			Assert.That(installer.Choices.Steps.Single().Options.All(x => x.Image is null), Is.True);
			Assert.That(logger.Entries.Any(x => x.Level == LogLevel.Warning &&
				x.Message.Contains("extract FOMOD preview", StringComparison.Ordinal)), Is.True);
		});
	}

	[Test]
	public async Task CreateInstaller_ImageWithArchiveDescendant_IsOmittedWithoutImageExtraction()
	{
		// Arrange
		using var temp = new TempDirectory();
		var logger = new RecordingLogger<LauncherKit.Core.Fomod.FomodInstaller>();
		var (mocker, sevenZip, _, _) = ArrangeService(temp, CreateImageConfig("preview.png"), imageDirectory: null,
			logger: logger);
		sevenZip.Setup(x => x.ListArchiveEntries("archive.7z", CancellationToken.None))
			.Returns(ToAsyncEnumerable(
				new ArchiveEntry("Preview.PNG", 4, false),
				new ArchiveEntry("preview.png/large.bin", 100, false)));
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		var installer = await sut.CreateInstaller("archive.7z", "Example Mod", CancellationToken.None);

		// Assert
		mocker.VerifyAll();
		mocker.GetMock<ITempStorageService>().Verify(x => x.CreateTempDirectory(), Times.Once);
		Assert.Multiple(() =>
		{
			Assert.That(installer.Choices.Steps.Single().Options.Single().Image, Is.Null);
			Assert.That(logger.Entries.Any(x => x.Message.Contains("descendant", StringComparison.Ordinal)), Is.True);
		});
	}

	[Test]
	public async Task CreateInstaller_LinkImageAndLinkAncestor_AreOmittedBeforeExtraction()
	{
		// Arrange
		using var temp = new TempDirectory();
		var imageDirectory = temp.CreateDirectory("images");
		var logger = new RecordingLogger<LauncherKit.Core.Fomod.FomodInstaller>();
		var (mocker, sevenZip, fileSystem, _) = ArrangeService(temp,
			CreateImageConfig("link.png", "folder/image.png", "ok.png"), imageDirectory, logger);
		sevenZip.Setup(x => x.ListArchiveEntries("archive.7z", CancellationToken.None))
			.Returns(ToAsyncEnumerable(
				new ArchiveEntry("link.png", 4, false, IsLink: true),
				new ArchiveEntry("folder", 0, true, IsLink: true),
				new ArchiveEntry("folder/image.png", 4, false),
				new ArchiveEntry("ok.png", 4, false)));
		sevenZip.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(selectors => selectors.SequenceEqual(new[] { "ok.png" })),
				"archive.7z", imageDirectory, true, null, CancellationToken.None))
			.Returns(Task.CompletedTask);
		var extractedPath = Path.Combine(imageDirectory, "ok.png");
		fileSystem.Setup(x => x.GetFullPath(".", imageDirectory)).Returns(imageDirectory);
		fileSystem.Setup(x => x.GetFullPath("ok.png", imageDirectory)).Returns(extractedPath);
		fileSystem.Setup(x => x.IsReparsePoint(extractedPath)).Returns(false);
		fileSystem.Setup(x => x.FileExists(extractedPath)).Returns(true);
		byte[] bytes = [1, 2, 3, 4];
		fileSystem.Setup(x => x.ReadAllBytes(extractedPath, FomodInstallService.MaxImageBytes, CancellationToken.None))
			.ReturnsAsync(bytes);
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		var installer = await sut.CreateInstaller("archive.7z", "Example Mod", CancellationToken.None);

		// Assert
		var options = installer.Choices.Steps.Single().Options;
		mocker.VerifyAll();
		Assert.Multiple(() =>
		{
			Assert.That(options[0].Image, Is.Null);
			Assert.That(options[1].Image, Is.Null);
			Assert.That(options[2].Image, Is.Not.Null);
			Assert.That(logger.Entries.Count(x => x.Message.Contains("link", StringComparison.OrdinalIgnoreCase)), Is.GreaterThanOrEqualTo(2));
		});
	}

	[Test]
	public async Task CreateInstaller_ImageAggregateSizeLimit_ExcludesImagesBeyondBudgetBeforeExtraction()
	{
		// Arrange
		using var temp = new TempDirectory();
		var imageDirectory = temp.CreateDirectory("images");
		var logger = new RecordingLogger<LauncherKit.Core.Fomod.FomodInstaller>();
		var (mocker, sevenZip, _, _) = ArrangeService(temp,
			CreateImageConfig("a.png", "b.png", "c.png", "d.png", "e.png"), imageDirectory, logger);
		sevenZip.Setup(x => x.ListArchiveEntries("archive.7z", CancellationToken.None))
			.Returns(ToAsyncEnumerable(
				new ArchiveEntry("a.png", FomodInstallService.MaxImageBytes, false),
				new ArchiveEntry("b.png", FomodInstallService.MaxImageBytes, false),
				new ArchiveEntry("c.png", FomodInstallService.MaxImageBytes, false),
				new ArchiveEntry("d.png", FomodInstallService.MaxImageBytes, false),
				new ArchiveEntry("e.png", 1, false)));
		sevenZip.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(selectors => selectors.SequenceEqual(new[] { "a.png", "b.png", "c.png", "d.png" })),
				"archive.7z", imageDirectory, true, null, CancellationToken.None))
			.ThrowsAsync(new IOException("extract failed"));
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		var installer = await sut.CreateInstaller("archive.7z", "Example Mod", CancellationToken.None);

		// Assert
		mocker.VerifyAll();
		Assert.Multiple(() =>
		{
			Assert.That(installer.Choices.Steps.Single().Options.All(x => x.Image is null), Is.True);
			Assert.That(logger.Entries.Any(x => x.Message.Contains("total preview image size", StringComparison.Ordinal)),
				Is.True);
		});
	}

	[Test]
	public async Task CreateInstaller_ImageTempDirectoryFails_RetainsChoicesWithoutPreviews()
	{
		// Arrange
		using var temp = new TempDirectory();
		var imageDirectory = temp.CreateDirectory("images");
		var logger = new RecordingLogger<LauncherKit.Core.Fomod.FomodInstaller>();
		var (mocker, sevenZip, fileSystem, extractionDirectory) = ArrangeService(temp, CreateImageConfig("ok.png"),
			imageDirectory, logger, imageTempFailure: new UnauthorizedAccessException("denied"));
		sevenZip.Setup(x => x.ListArchiveEntries("archive.7z", CancellationToken.None))
			.Returns(ToAsyncEnumerable(new ArchiveEntry("ok.png", 2, false)));
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		var installer = await sut.CreateInstaller("archive.7z", "Example Mod", CancellationToken.None);

		// Assert
		mocker.VerifyAll();
		fileSystem.Verify(x => x.SafeDeleteDirectory(extractionDirectory), Times.Once);
		fileSystem.Verify(x => x.SafeDeleteDirectory(imageDirectory), Times.Never);
		Assert.Multiple(() =>
		{
			Assert.That(installer.Choices.Steps.Single().Options.Single().Image, Is.Null);
			Assert.That(logger.Entries.Any(x => x.Message.Contains("temporary storage", StringComparison.Ordinal)), Is.True);
		});
	}

	[Test]
	public async Task CreateInstaller_CancelledDuringImageListing_PropagatesCancellationAndDisposesConfigurationTemp()
	{
		// Arrange
		using var temp = new TempDirectory();
		using var cancellation = new CancellationTokenSource();
		var (mocker, sevenZip, fileSystem, extractionDirectory) = ArrangeService(temp, CreateImageConfig("ok.png"),
			cancellationToken: cancellation.Token);
		sevenZip.Setup(x => x.ListArchiveEntries("archive.7z", cancellation.Token))
			.Returns(CancelOnEnumeration(cancellation));
		var sut = mocker.CreateInstance<FomodInstallService>();

		// Act
		var exception = await Assert.CatchAsync<OperationCanceledException>(
			() => sut.CreateInstaller("archive.7z", "Example Mod", cancellation.Token));

		// Assert
		mocker.VerifyAll();
		fileSystem.Verify(x => x.SafeDeleteDirectory(extractionDirectory), Times.Once);
		mocker.GetMock<ITempStorageService>().Verify(x => x.CreateTempDirectory(), Times.Once);
		Assert.That(exception.CancellationToken, Is.EqualTo(cancellation.Token));
	}

	private static async IAsyncEnumerable<ArchiveEntry> CancelOnEnumeration(CancellationTokenSource cancellation)
	{
		await Task.Yield();
		cancellation.Cancel();
		cancellation.Token.ThrowIfCancellationRequested();
		yield break;
	}

	private static string CreateImageConfig(params string?[] imagePaths)
	{
		var plugins = new StringBuilder();
		for (var index = 0; index < imagePaths.Length; index++)
		{
			plugins.Append(CultureInfo.InvariantCulture,
				$"<plugin name=\"Option {index}\"><description>Option {index}</description>");
			if (imagePaths[index] is { } imagePath)
			{
				plugins.Append(CultureInfo.InvariantCulture, $"<image path=\"{SecurityElement.Escape(imagePath)}\"/>");
			}

			plugins.Append(CultureInfo.InvariantCulture,
				$"<files><folder source=\"Folder {index}\" destination=\"\"/></files><typeDescriptor><type name=\"Optional\"/></typeDescriptor></plugin>");
		}

		return $"""
			<config xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:noNamespaceSchemaLocation="http://qconsulting.ca/fo3/ModConfig5.0.xsd">
				<moduleName>Images</moduleName>
				<requiredInstallFiles>
					<folder source="Required" destination=""/>
				</requiredInstallFiles>
				<installSteps order="Explicit">
					<installStep name="Step">
						<optionalFileGroups order="Explicit">
							<group type="SelectExactlyOne" name="Group">
								<plugins order="Explicit">{plugins}</plugins>
							</group>
						</optionalFileGroups>
					</installStep>
				</installSteps>
			</config>
			""";
	}

	private static (AutoMocker Mocker, Mock<ISevenZipService> SevenZip, Mock<IFileSystemUtils> FileSystem, string ExtractionDirectory)
		ArrangeService(TempDirectory temp, string configXml, string? imageDirectory = null,
			ILogger<LauncherKit.Core.Fomod.FomodInstaller>? logger = null, Exception? imageTempFailure = null,
			CancellationToken cancellationToken = default)
	{
		var mocker = ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = temp.Path });
		mocker.Use<ILogger<LauncherKit.Core.Fomod.FomodInstaller>>(
			logger ?? NullLogger<LauncherKit.Core.Fomod.FomodInstaller>.Instance);
		var extractionDirectory = temp.CreateDirectory("extract");
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		var tempStorage = mocker.GetMock<ITempStorageService>();
		var configPath = Path.Combine(extractionDirectory, "ModuleConfig.xml");
		fileSystem.Setup(x => x.ReadAllText(configPath, cancellationToken)).ReturnsAsync(configXml);
		fileSystem.Setup(x => x.SafeDeleteDirectory(extractionDirectory))
			.Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
		if (imageTempFailure is not null)
		{
			tempStorage.SetupSequence(x => x.CreateTempDirectory())
				.Returns(new TempStorageService.TempDirectoryHandle(extractionDirectory, fileSystem.Object))
				.Throws(imageTempFailure);
		}
		else if (imageDirectory is null)
		{
			tempStorage.Setup(x => x.CreateTempDirectory())
				.Returns(new TempStorageService.TempDirectoryHandle(extractionDirectory, fileSystem.Object));
		}
		else
		{
			fileSystem.Setup(x => x.SafeDeleteDirectory(imageDirectory))
				.Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);
			tempStorage.SetupSequence(x => x.CreateTempDirectory())
				.Returns(new TempStorageService.TempDirectoryHandle(extractionDirectory, fileSystem.Object))
				.Returns(new TempStorageService.TempDirectoryHandle(imageDirectory, fileSystem.Object));
		}

		var sevenZip = mocker.GetMock<ISevenZipService>();
		sevenZip.Setup(x => x.ExtractEntriesFromArchive(
				It.Is<IEnumerable<string>>(paths => paths.SequenceEqual(new[] { "FOMOD/ModuleConfig.xml" })),
				"archive.7z", extractionDirectory, false, null, cancellationToken))
			.Returns(Task.CompletedTask);
		mocker.Use<IComparer<string>>(StringComparer.OrdinalIgnoreCase);
		return (mocker, sevenZip, fileSystem, extractionDirectory);
	}

	private static async IAsyncEnumerable<ArchiveEntry> ToAsyncEnumerable(params ArchiveEntry[] entries)
	{
		await Task.CompletedTask;
		foreach (var entry in entries)
		{
			yield return entry;
		}
	}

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
