using System.Collections.Concurrent;
using System.Diagnostics;
using IniParser;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NuGet.Versioning;
using LauncherKit.Core.Backups;
using LauncherKit.Core.Exceptions;
using LauncherKit.Core.Feed.Mods;
using LauncherKit.Core.Models;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Infrastructure;
using LauncherKit.TestSupport;

namespace LauncherKit.Core.Tests.Services;

[TestFixture]
public sealed class ModOrganizerServiceTests
{
	[Test]
	public void InstalledMods_ModAndSeparatorDirectories_ReturnsOnlyMods()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = temp.Path });
		mocker.Use<Microsoft.Extensions.Logging.ILogger<ModOrganizerService>>(NullLogger<ModOrganizerService>.Instance);
		mocker.Use(new FileIniDataParser());
		var sut = mocker.CreateInstance<ModOrganizerService>();
		Directory.CreateDirectory(sut.ModsDirectory);
		Directory.CreateDirectory(Path.Combine(sut.ModsDirectory, "Useful Mod"));
		Directory.CreateDirectory(Path.Combine(sut.ModsDirectory, "Utilities_separator"));

		// Act
		var mods = sut.InstalledMods.Select(x => x.Name).ToArray();

		// Assert
		Assert.That(mods, Is.EqualTo(new[] { "Useful Mod" }));
	}

	[Test]
	public async Task InstallMod_ExistingMod_StagesOnModsVolumeReplacesStaleContentAndLogsOneWarning()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var logger = new RecordingLogger<ModOrganizerService>();
		SetupWithRealModListEdits(mocker, temp.Path, logger);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modDirectory = Path.Combine(sut.ModsDirectory, "Existing");
		temp.CreateDirectory(Path.GetRelativePath(temp.Path, modDirectory));
		temp.CreateFile(Path.Combine(Path.GetRelativePath(temp.Path, modDirectory), "stale.txt"), "stale");
		var modListPath = SetupInstallProfile(temp.Path);
		var calls = new List<string>();
		string? stagingDirectory = null;
		string? extractedTo = null;
		var stagingExists = false;
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.DirectoryExists(It.IsAny<string>()))
			.Returns((string path) => path == modDirectory || (path == stagingDirectory && stagingExists));
		fileSystem.Setup(x => x.IsDirectoryEmpty(modDirectory)).Returns(false);
		fileSystem.Setup(x => x.EnsureDirectoryExists(It.IsAny<string>(), It.IsAny<bool>()))
			.Callback<string, bool>((path, _) =>
			{
				stagingDirectory = path;
				stagingExists = true;
				calls.Add("ensure staging");
			});
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ExtractArchive("archive.7z", It.IsAny<string>(), null, CancellationToken.None))
			.Callback<string, string, Action<double>?, CancellationToken>((_, destination, _, _) =>
			{
				extractedTo = destination;
				calls.Add("extract");
			})
			.Returns(Task.CompletedTask);
		var deleted = new List<string>();
		fileSystem.Setup(x => x.SafeDeleteDirectory(It.IsAny<string>()))
			.Returns((string path) =>
			{
				calls.Add("delete");
				if (path == modDirectory)
				{
					deleted.Add(path);
					return FileSystemUtils.SafeDeleteResult.Success.Instance;
				}

				if (!stagingExists)
				{
					return FileSystemUtils.SafeDeleteResult.NotExist.Instance;
				}

				deleted.Add(path);
				stagingExists = false;
				return FileSystemUtils.SafeDeleteResult.Success.Instance;
			});
		fileSystem.Setup(x => x.MoveDirectory(It.IsAny<string>(), modDirectory))
			.Callback<string, string>((_, _) =>
			{
				stagingExists = false;
				calls.Add("move");
			});
		mocker.GetMock<IProcessRunner>()
			.Setup(x => x.StartProcessAndAssertSuccess(It.IsAny<ProcessStartInfo>(), true, CancellationToken.None, null))
			.Returns(Task.CompletedTask);

		// Act
		await sut.InstallMod("Existing", "archive.7z", null, null, CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(stagingDirectory, Is.Not.Null.And.Not.EqualTo(modDirectory));
			Assert.That(extractedTo, Is.EqualTo(stagingDirectory));
			Assert.That(Path.GetPathRoot(extractedTo), Is.EqualTo(Path.GetPathRoot(sut.ModsDirectory)));
			Assert.That(Path.GetRelativePath(sut.ModsDirectory, extractedTo!), Does.StartWith(".."));
			Assert.That(calls, Is.EqualTo(new[] { "ensure staging", "extract", "delete", "move", "delete" }));
			Assert.That(deleted, Is.EqualTo(new[] { modDirectory }));
			Assert.That(stagingExists, Is.False);
			Assert.That(File.ReadAllLines(modListPath), Has.Some.EqualTo("+Existing"));
			var warnings = logger.Entries.Where(x => x.Level == LogLevel.Warning).ToArray();
			Assert.That(warnings, Has.Length.EqualTo(1));
			Assert.That(warnings[0].Message, Does.Contain("Existing"));
		});
		fileSystem.Verify(x => x.MoveDirectory(stagingDirectory!, modDirectory), Times.Once);
		mocker.GetMock<ISevenZipService>().VerifyAll();
	}

	[Test]
	public async Task InstallMod_NewMod_ExtractsDirectlyIntoModDirectoryWithoutWarning()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var logger = new RecordingLogger<ModOrganizerService>();
		SetupWithRealModListEdits(mocker, temp.Path, logger);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modDirectory = Path.Combine(sut.ModsDirectory, "Fresh");
		SetupInstallProfile(temp.Path);
		var extracted = false;
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.DirectoryExists(modDirectory)).Returns(() => extracted);
		fileSystem.Setup(x => x.IsDirectoryEmpty(modDirectory)).Returns(false);
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ExtractArchive("archive.7z", modDirectory, null, CancellationToken.None))
			.Callback(() =>
			{
				extracted = true;
				temp.CreateFile(Path.Combine(Path.GetRelativePath(temp.Path, modDirectory), "payload.txt"), "payload");
			})
			.Returns(Task.CompletedTask);
		mocker.GetMock<IProcessRunner>()
			.Setup(x => x.StartProcessAndAssertSuccess(It.IsAny<ProcessStartInfo>(), true, CancellationToken.None, null))
			.Returns(Task.CompletedTask);

		// Act
		await sut.InstallMod("Fresh", "archive.7z", null, null, CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(extracted, Is.True);
			Assert.That(sut.InstalledMods.Select(x => x.Name), Does.Contain("Fresh"));
			Assert.That(logger.Entries.Where(x => x.Level == LogLevel.Warning), Is.Empty);
		});
		fileSystem.Verify(x => x.MoveDirectory(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
		fileSystem.Verify(x => x.SafeDeleteDirectory(It.IsAny<string>()), Times.Never);
	}

	[Test]
	public async Task InstallMod_ExistingModExtractionFails_KeepsPreviousModAndRemovesStaging()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var logger = new RecordingLogger<ModOrganizerService>();
		SetupForInstall(mocker, temp.Path, logger);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modDirectory = Path.Combine(sut.ModsDirectory, "Existing");
		temp.CreateDirectory(Path.GetRelativePath(temp.Path, modDirectory));
		temp.CreateFile(Path.Combine(Path.GetRelativePath(temp.Path, modDirectory), "stale.txt"), "stale");
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		var stagingExists = false;
		string? stagingDirectory = null;
		var extractedTo = default(string);
		fileSystem.Setup(x => x.DirectoryExists(It.IsAny<string>()))
			.Returns((string path) => path == modDirectory || (path == stagingDirectory && stagingExists));
		fileSystem.Setup(x => x.IsDirectoryEmpty(modDirectory)).Returns(false);
		fileSystem.Setup(x => x.EnsureDirectoryExists(It.IsAny<string>(), It.IsAny<bool>()))
			.Callback<string, bool>((path, _) =>
			{
				stagingDirectory = path;
				stagingExists = true;
			});
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ExtractArchive("archive.7z", It.IsAny<string>(), null, CancellationToken.None))
			.Callback<string, string, Action<double>?, CancellationToken>((_, destination, _, _) =>
			{
				extractedTo = destination;
				throw new IOException("extract failed");
			})
			.Returns(Task.CompletedTask);
		var deleted = new List<string>();
		fileSystem.Setup(x => x.SafeDeleteDirectory(It.IsAny<string>()))
			.Callback<string>(path =>
			{
				deleted.Add(path);
				stagingExists = false;
			})
			.Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);

		// Act
		// Assert
		Assert.That(async () => await sut.InstallMod("Existing", "archive.7z", null, null, CancellationToken.None),
			Throws.TypeOf<IOException>());
		Assert.Multiple(() =>
		{
			Assert.That(stagingDirectory, Is.Not.Null.And.Not.EqualTo(modDirectory));
			Assert.That(extractedTo, Is.EqualTo(stagingDirectory));
			Assert.That(stagingExists, Is.False);
			Assert.That(deleted, Is.EqualTo(new[] { stagingDirectory! }));
			Assert.That(logger.Entries.Where(x => x.Level == LogLevel.Warning), Is.Empty);
		});
		fileSystem.Verify(x => x.SafeDeleteDirectory(modDirectory), Times.Never);
		fileSystem.Verify(x => x.MoveDirectory(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
	}

	[Test]
	public void InstallMod_ExistingModCancelledAfterExtraction_KeepsPreviousModWithoutReplacing()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var logger = new RecordingLogger<ModOrganizerService>();
		SetupForInstall(mocker, temp.Path, logger);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modDirectory = Path.Combine(sut.ModsDirectory, "Existing");
		using var cancellation = new CancellationTokenSource();
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		var stagingExists = false;
		string? stagingDirectory = null;
		var extractedTo = default(string);
		fileSystem.Setup(x => x.DirectoryExists(It.IsAny<string>()))
			.Returns((string path) => path == modDirectory || (path == stagingDirectory && stagingExists));
		fileSystem.Setup(x => x.IsDirectoryEmpty(modDirectory)).Returns(false);
		fileSystem.Setup(x => x.EnsureDirectoryExists(It.IsAny<string>(), It.IsAny<bool>()))
			.Callback<string, bool>((path, _) =>
			{
				stagingDirectory = path;
				stagingExists = true;
			});
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ExtractArchive("archive.7z", It.IsAny<string>(), null, cancellation.Token))
			.Callback<string, string, Action<double>?, CancellationToken>((_, destination, _, _) =>
			{
				extractedTo = destination;
				stagingExists = true;
				cancellation.Cancel();
			})
			.Returns(Task.CompletedTask);
		var deleted = new List<string>();
		fileSystem.Setup(x => x.SafeDeleteDirectory(It.IsAny<string>()))
			.Callback<string>(path =>
			{
				deleted.Add(path);
				stagingExists = false;
			})
			.Returns(FileSystemUtils.SafeDeleteResult.Success.Instance);

		// Act
		// Assert
		Assert.That(async () => await sut.InstallMod("Existing", "archive.7z", null, null, cancellation.Token),
			Throws.InstanceOf<OperationCanceledException>());
		Assert.Multiple(() =>
		{
			Assert.That(stagingDirectory, Is.Not.Null.And.Not.EqualTo(modDirectory));
			Assert.That(extractedTo, Is.EqualTo(stagingDirectory));
			Assert.That(stagingExists, Is.False);
			Assert.That(deleted, Is.EqualTo(new[] { stagingDirectory! }));
			Assert.That(logger.Entries.Where(x => x.Level == LogLevel.Warning), Is.Empty);
		});
		fileSystem.Verify(x => x.SafeDeleteDirectory(modDirectory), Times.Never);
		fileSystem.Verify(x => x.MoveDirectory(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
	}

	[Test]
	public async Task InstallMod_DeletingExistingModFails_ThrowsModDeletionExceptionWithoutMergingStagedFiles()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var logger = new RecordingLogger<ModOrganizerService>();
		SetupForInstall(mocker, temp.Path, logger);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modDirectory = Path.Combine(sut.ModsDirectory, "Existing");
		temp.CreateDirectory(Path.GetRelativePath(temp.Path, modDirectory));
		temp.CreateFile(Path.Combine(Path.GetRelativePath(temp.Path, modDirectory), "stale.txt"), "stale");
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		var stagingExists = false;
		string? stagingDirectory = null;
		var extractedTo = default(string);
		fileSystem.Setup(x => x.DirectoryExists(It.IsAny<string>()))
			.Returns((string path) => path == modDirectory || (path == stagingDirectory && stagingExists));
		fileSystem.Setup(x => x.IsDirectoryEmpty(modDirectory)).Returns(false);
		fileSystem.Setup(x => x.EnsureDirectoryExists(It.IsAny<string>(), It.IsAny<bool>()))
			.Callback<string, bool>((path, _) =>
			{
				stagingDirectory = path;
				stagingExists = true;
			});
		mocker.GetMock<ISevenZipService>()
			.Setup(x => x.ExtractArchive("archive.7z", It.IsAny<string>(), null, CancellationToken.None))
			.Callback<string, string, Action<double>?, CancellationToken>((_, destination, _, _) =>
			{
				extractedTo = destination;
				stagingExists = true;
			})
			.Returns(Task.CompletedTask);
		var deletionError = new IOException("locked");
		var deleted = new List<string>();
		fileSystem.Setup(x => x.SafeDeleteDirectory(It.IsAny<string>()))
			.Returns((string path) =>
			{
				deleted.Add(path);
				if (path == modDirectory)
				{
					return new FileSystemUtils.SafeDeleteResult.Error(deletionError);
				}

				stagingExists = false;
				return FileSystemUtils.SafeDeleteResult.Success.Instance;
			});

		// Act
		var exception = await Assert.ThrowsAsync<ModDeletionException>(
			() => sut.InstallMod("Existing", "archive.7z", null, null, CancellationToken.None));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(exception.ModName, Is.EqualTo("Existing"));
			Assert.That(exception.InnerException, Is.SameAs(deletionError));
			Assert.That(stagingDirectory, Is.Not.Null.And.Not.EqualTo(modDirectory));
			Assert.That(extractedTo, Is.EqualTo(stagingDirectory));
			Assert.That(stagingExists, Is.False);
			Assert.That(deleted, Is.EqualTo(new[] { modDirectory, stagingDirectory! }));
			Assert.That(logger.Entries.Count(x => x.Level == LogLevel.Warning), Is.EqualTo(1));
		});
		fileSystem.Verify(x => x.MoveDirectory(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
	}

	[Test]
	public async Task UninstallMod_DeletionFails_ThrowsModDeletionExceptionWithoutStartingModOrganizer()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = temp.Path });
		mocker.Use<ILogger<ModOrganizerService>>(NullLogger<ModOrganizerService>.Instance);
		mocker.Use(new FileIniDataParser());
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modDirectory = Path.Combine(sut.ModsDirectory, "Mod");
		temp.CreateDirectory(Path.GetRelativePath(temp.Path, modDirectory));
		temp.CreateFile(Path.Combine(Path.GetRelativePath(temp.Path, modDirectory), "file.txt"), "content");
		var deletionError = new IOException("locked");
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.DirectoryExists(modDirectory)).Returns(true);
		fileSystem.Setup(x => x.IsDirectoryEmpty(modDirectory)).Returns(false);
		fileSystem.Setup(x => x.SafeDeleteDirectory(modDirectory))
			.Returns(new FileSystemUtils.SafeDeleteResult.Error(deletionError));

		// Act
		var exception = await Assert.ThrowsAsync<ModDeletionException>(
			() => sut.UninstallMod("Mod", CancellationToken.None));

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(exception.ModName, Is.EqualTo("Mod"));
			Assert.That(exception.InnerException, Is.SameAs(deletionError));
		});
		fileSystem.Verify(x => x.SafeDeleteDirectory(modDirectory), Times.Once);
		mocker.GetMock<IProcessRunner>().VerifyNoOtherCalls();
	}

	[TestCase("../Outside")]
	[TestCase("nested/Mod")]
	[TestCase("..")]
	[TestCase("")]
	[TestCase("Library.")]
	[TestCase("Library ")]
	[TestCase("Library. ")]
	public void ModPathOperations_UnsafeModName_RejectBeforeFilesystemChanges(string modName)
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = temp.Path });
		mocker.Use<ILogger<ModOrganizerService>>(NullLogger<ModOrganizerService>.Instance);
		mocker.Use(new FileIniDataParser());
		var sut = mocker.CreateInstance<ModOrganizerService>();

		// Act
		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(() => sut.IsModInstalled(modName),
				Throws.ArgumentException.With.Property("ParamName").EqualTo("modName"));
			Assert.That(async () => await sut.InstallMod(modName, "archive.7z", null, null, CancellationToken.None),
				Throws.ArgumentException.With.Property("ParamName").EqualTo("modName"));
			Assert.That(async () => await sut.UninstallMod(modName, CancellationToken.None),
				Throws.ArgumentException.With.Property("ParamName").EqualTo("modName"));
		});
		mocker.GetMock<ISevenZipService>().VerifyNoOtherCalls();
		mocker.GetMock<IFileSystemUtils>().VerifyNoOtherCalls();
		mocker.GetMock<IProcessRunner>().VerifyNoOtherCalls();
	}

	[TestCase(false)]
	[TestCase(true)]
	public void StartModOrganizer_ExecutableMissing_ThrowsWithoutStartingProcess(bool withEnvironment)
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var skyrimDirectory = Path.Combine(Path.GetTempPath(), "Skyrim");
		var expectedPath = Path.Combine(skyrimDirectory, "Example MO", "ModOrganizer.exe");
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = skyrimDirectory });
		mocker.Use<Microsoft.Extensions.Logging.ILogger<ModOrganizerService>>(NullLogger<ModOrganizerService>.Instance);
		mocker.Use(new FileIniDataParser());
		mocker.GetMock<IFileSystemUtils>().Setup(x => x.FileExists(expectedPath)).Returns(false);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var environment = withEnvironment ? new Dictionary<string, string> { ["EXAMPLE"] = "1" } : null;

		// Act
		// Assert
		Assert.That(async () => await sut.StartModOrganizer(new SkyrimRelativePath("skse64_loader.exe"), null, environment,
				false, CancellationToken.None),
			Throws.TypeOf<ModOrganizerExecutableNotFoundException>()
				.With.Property(nameof(ModOrganizerExecutableNotFoundException.Path)).EqualTo(expectedPath));
		mocker.GetMock<IProcessRunner>().VerifyNoOtherCalls();
	}

	[TestCase("skse64_loader.exe")]
	[TestCase("SKSE64_LOADER.EXE")]
	public async Task StartModOrganizer_RootLoader_StartsModOrganizerElevatedWithoutEnvironmentWrapper(string loaderName)
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var skyrimDirectory = Path.Combine(Path.GetTempPath(), "Skyrim");
		var modOrganizerDirectory = Path.Combine(skyrimDirectory, "Example MO");
		var modOrganizerExecutable = Path.Combine(modOrganizerDirectory, "ModOrganizer.exe");
		var programPath = new SkyrimRelativePath(loaderName).ToAbsolute(skyrimDirectory);

		// Act
		var startInfo = await StartModOrganizerInternalAsync(mocker, skyrimDirectory, programPath);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(startInfo.FileName, Is.EqualTo(modOrganizerExecutable));
			Assert.That(startInfo.Arguments, Is.EqualTo($"\"{programPath}\""));
			Assert.That(startInfo.UseShellExecute, Is.True);
			Assert.That(startInfo.Verb, Is.EqualTo("runas"));
			Assert.That(startInfo.WorkingDirectory, Is.EqualTo(modOrganizerDirectory));
		});
	}

	[Test]
	public async Task StartModOrganizer_RootLoaderWithEnvironment_WrapsModOrganizerInElevatedHiddenCmd()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var skyrimDirectory = Path.Combine(Path.GetTempPath(), "Skyrim");
		var modOrganizerDirectory = Path.Combine(skyrimDirectory, "Example MO");
		var modOrganizerExecutable = Path.Combine(modOrganizerDirectory, "ModOrganizer.exe");
		var programPath = new SkyrimRelativePath("skse64_loader.exe").ToAbsolute(skyrimDirectory);
		var environment = new Dictionary<string, string>
		{
			["EXAMPLE_PLAYER"] = "player-token",
			["EXAMPLE_LOCALE"] = "ru",
		};
		var expectedArguments = $"/D /V:OFF /C cd /D \"{modOrganizerDirectory}\"&& set \"EXAMPLE_PLAYER=player-token\"&& " +
		                       $"set \"EXAMPLE_LOCALE=ru\"&& \"{modOrganizerExecutable}\" \"{programPath}\"";

		// Act
		var startInfo = await StartModOrganizerInternalAsync(mocker, skyrimDirectory, programPath,
			environment: environment);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(startInfo.FileName, Is.EqualTo(ModOrganizerService.CmdPath));
			Assert.That(startInfo.Arguments, Is.EqualTo(expectedArguments));
			Assert.That(startInfo.WindowStyle, Is.EqualTo(ProcessWindowStyle.Hidden));
			Assert.That(startInfo.UseShellExecute, Is.True);
			Assert.That(startInfo.Verb, Is.EqualTo("runas"));
			Assert.That(startInfo.WorkingDirectory, Is.EqualTo(modOrganizerDirectory));
		});
	}

	[TestCase(null, "runas")]
	[TestCase("nested/skse64_loader.exe", "")]
	[TestCase("BethINI Standalone/BethINI.exe", "")]
	public async Task StartModOrganizer_StandaloneOrTool_RequestsElevationOnlyForStandalone(string? relativePath, string verb)
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var skyrimDirectory = Path.Combine(Path.GetTempPath(), "Skyrim");
		var modOrganizerDirectory = Path.Combine(skyrimDirectory, "Example MO");
		var modOrganizerExecutable = Path.Combine(modOrganizerDirectory, "ModOrganizer.exe");
		var programPath = relativePath is null ? null : new SkyrimRelativePath(relativePath).ToAbsolute(skyrimDirectory);
		var expectedArguments = programPath is null ? string.Empty : $"\"{programPath}\"";

		// Act
		var startInfo = await StartModOrganizerInternalAsync(mocker, skyrimDirectory, programPath);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(startInfo.FileName, Is.EqualTo(modOrganizerExecutable));
			Assert.That(startInfo.Arguments, Is.EqualTo(expectedArguments));
			Assert.That(startInfo.UseShellExecute, Is.True);
			Assert.That(startInfo.Verb, Is.EqualTo(verb));
			Assert.That(startInfo.WorkingDirectory, Is.EqualTo(modOrganizerDirectory));
		});
	}

	[Test]
	public async Task StartModOrganizer_NonGameProgramWithEnvironment_WrapsModOrganizerInHiddenCmdWithoutElevation()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var skyrimDirectory = Path.Combine(Path.GetTempPath(), "Skyrim");
		var modOrganizerDirectory = Path.Combine(skyrimDirectory, "Example MO");
		var modOrganizerExecutable = Path.Combine(modOrganizerDirectory, "ModOrganizer.exe");
		var programPath = new SkyrimRelativePath(Path.Combine("BethINI Standalone", "BethINI.exe"))
			.ToAbsolute(skyrimDirectory);
		var environment = new Dictionary<string, string> { ["EXAMPLE_PLAYER"] = "player-token" };
		var expectedArguments = $"/D /V:OFF /C cd /D \"{modOrganizerDirectory}\"&& set \"EXAMPLE_PLAYER=player-token\"&& " +
		                       $"\"{modOrganizerExecutable}\" \"{programPath}\"";

		// Act
		var startInfo = await StartModOrganizerInternalAsync(mocker, skyrimDirectory, programPath,
			environment: environment);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(startInfo.FileName, Is.EqualTo(ModOrganizerService.CmdPath));
			Assert.That(startInfo.Arguments, Is.EqualTo(expectedArguments));
			Assert.That(startInfo.WindowStyle, Is.EqualTo(ProcessWindowStyle.Hidden));
			Assert.That(startInfo.UseShellExecute, Is.True);
			Assert.That(startInfo.Verb, Is.Empty);
			Assert.That(startInfo.WorkingDirectory, Is.EqualTo(modOrganizerDirectory));
		});
	}

	[Test]
	public async Task OneShotStartModOrganizer_Refresh_RunsLauncherSevenZipWithoutElevation()
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var skyrimDirectory = Path.Combine(Path.GetTempPath(), "Skyrim");
		var modOrganizerDirectory = Path.Combine(skyrimDirectory, "Example MO");
		var modOrganizerExecutable = Path.Combine(modOrganizerDirectory, "ModOrganizer.exe");
		var root = Path.Combine(Path.GetTempPath(), "Launcher Root");
		mocker.GetMock<ILaunchersRootDirectoryManager>().SetupGet(x => x.Directory).Returns(root);
		var sevenZip = Path.Combine(root, "Tools", "7-Zip", "7z.exe");
		ProcessStartInfo? startInfo = null;
		mocker.GetMock<IProcessRunner>()
			.Setup(x => x.StartProcessAndAssertSuccess(It.IsAny<ProcessStartInfo>(), true, CancellationToken.None, null))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?>((info, _, _, _) => startInfo = info)
			.Returns(Task.CompletedTask);
		var sut = CreateStartSut(mocker, skyrimDirectory);

		// Act
		await sut.OneShotStartModOrganizer(CancellationToken.None);

		// Assert
		Assert.That(startInfo, Is.Not.Null);
		Assert.Multiple(() =>
		{
			Assert.That(startInfo.FileName, Is.EqualTo(modOrganizerExecutable));
			Assert.That(startInfo.Arguments, Is.EqualTo($"\"{sevenZip}\" -h"));
			Assert.That(startInfo.UseShellExecute, Is.True);
			Assert.That(startInfo.Verb, Is.Empty);
			Assert.That(startInfo.WorkingDirectory, Is.EqualTo(modOrganizerDirectory));
		});
	}

	[TestCase("", "value")]
	[TestCase("A=B", "value")]
	[TestCase("A", "value\"")]
	[TestCase("A", "value%")]
	[TestCase("A", "line\nbreak")]
	[TestCase("A", "value\0")]
	public void StartModOrganizer_InvalidEnvironment_ThrowsWithoutStartingProcess(string name, string value)
	{
		// Arrange
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var skyrimDirectory = Path.Combine(Path.GetTempPath(), "Skyrim");
		var programPath = new SkyrimRelativePath(Path.Combine("nested", "skse64_loader.exe"))
			.ToAbsolute(skyrimDirectory);
		var sut = CreateStartSut(mocker, skyrimDirectory);

		// Act
		// Assert
		Assert.That(async () => await sut.StartModOrganizerInternal(programPath, null,
				new Dictionary<string, string> { [name] = value }, false, CancellationToken.None),
			Throws.ArgumentException.With.Property(nameof(ArgumentException.ParamName)).EqualTo("environment"));
		mocker.GetMock<IProcessRunner>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task PlaceMod_ExistingSeparator_MovesModToEndOfItsGroupKeepingState()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealModListEdits(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modListPath = CreateModList(temp.Path,
			"# header", "+Mod", "+Top", "-First_separator", "+Grouped", "-Second_separator", "+Bottom");
		Directory.CreateDirectory(Path.Combine(sut.ModsDirectory, "Second_separator"));
		File.WriteAllText(Path.Combine(sut.ModsDirectory, "Second_separator", "meta.ini"), "[General]\nmodid=0\n");

		// Act
		await sut.PlaceMod("Mod", new ModPlacement.UnderSeparator("Second"), CancellationToken.None);

		// Assert
		// Mod Organizer shows the list bottom-up, so Mod is shown last under Second, after Grouped.
		Assert.That(File.ReadAllLines(modListPath),
			Is.EqualTo(new[] { "# header", "+Top", "-First_separator", "+Mod", "+Grouped", "-Second_separator", "+Bottom" }));
	}

	[Test]
	public async Task PlaceMod_MissingSeparatorWithoutUserModsSeparator_CreatesItAtEndOfListWithModUnderIt()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealModListEdits(mocker, temp.Path);
		SetupSeparatorDirectoryCreation(mocker, temp);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modListPath = CreateModList(temp.Path, "# header", "+Other", "-First_separator");

		// Act
		await sut.PlaceMod("Mod", new ModPlacement.UnderSeparator("New"), CancellationToken.None);

		// Assert
		using (Assert.EnterMultipleScope())
		{
			Assert.That(File.ReadAllLines(modListPath),
				Is.EqualTo(new[] { "# header", "-Mod", "-New_separator", "+Other", "-First_separator" }));
			mocker.GetMock<IFileSystemUtils>().Verify(
				x => x.WriteAllText(Path.Combine(sut.ModsDirectory, "New_separator", "meta.ini"),
					It.Is<string>(content => content.Contains("gameName=", StringComparison.Ordinal)), CancellationToken.None),
				Times.Once);
			Assert.That(sut.InstalledMods, Is.Empty);
		}
	}

	[Test]
	public async Task PlaceMod_MissingSeparator_CreatesItRightAboveUserModsSeparatorWithModUnderIt()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealModListEdits(mocker, temp.Path);
		SetupSeparatorDirectoryCreation(mocker, temp);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modListPath = CreateModList(temp.Path,
			"# header", "+User Mod", "-USER MODS_separator", "+Interface", "-ИНТЕРФЕЙС_separator");

		// Act
		await sut.PlaceMod("Mod", new ModPlacement.UnderSeparator("New"), CancellationToken.None);

		// Assert
		// Shown bottom-up: ИНТЕРФЕЙС, Interface, New, Mod, USER MODS, User Mod.
		Assert.That(File.ReadAllLines(modListPath), Is.EqualTo(new[]
		{
			"# header", "+User Mod", "-USER MODS_separator", "-Mod", "-New_separator", "+Interface", "-ИНТЕРФЕЙС_separator",
		}));
	}

	// Shown bottom-up, so Below (higher priority) is the line before the neighbor and Above the line after it.
	[TestCase(ModListSide.Below, new[] { "# header", "+Top", "+Mod", "+Neighbor", "+Bottom" })]
	[TestCase(ModListSide.Above, new[] { "# header", "+Top", "+Neighbor", "+Mod", "+Bottom" })]
	public async Task PlaceMod_NextToListedMod_MovesModDirectlyBesideItKeepingState(ModListSide side, string[] expected)
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealModListEdits(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modListPath = CreateModList(temp.Path, "# header", "+Mod", "+Top", "+Neighbor", "+Bottom");

		// Act
		await sut.PlaceMod("Mod", new ModPlacement.NextToMod("Neighbor", side), CancellationToken.None);

		// Assert
		Assert.That(File.ReadAllLines(modListPath), Is.EqualTo(expected));
	}

	[Test]
	public async Task PlaceMod_NextToModNotListed_LeavesModListUnchanged()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealModListEdits(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modListPath = CreateModList(temp.Path, "# header", "+Mod", "+Other");

		// Act
		await sut.PlaceMod("Mod", new ModPlacement.NextToMod("Missing", ModListSide.Below), CancellationToken.None);

		// Assert
		Assert.That(File.ReadAllLines(modListPath), Is.EqualTo(new[] { "# header", "+Mod", "+Other" }));
	}

	[Test]
	public void PlaceMod_UnderSeparatorOutsideMods_RejectsBeforeCreatingDirectory()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealModListEdits(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modListPath = CreateModList(temp.Path, "# header");
		var escapedDirectory = Path.GetFullPath(Path.Combine(sut.ModsDirectory, "../Outside_separator"));

		// Act
		// Assert
		Assert.That(async () => await sut.PlaceMod("Mod", new ModPlacement.UnderSeparator("../Outside"),
				CancellationToken.None),
			Throws.ArgumentException);
		Assert.That(Directory.Exists(escapedDirectory), Is.False);
		Assert.That(File.ReadAllLines(modListPath), Is.EqualTo(new[] { "# header" }));
	}

	[Test]
	public async Task ActivatePlugins_ActivateWithMissingPlugin_RunsModOrganizerOnceAndActivatesDiscoveredPlugin()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealModListEdits(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var profileDirectory = Path.GetDirectoryName(CreateProfile(temp.Path, "Profile", "LocalSaves=true"))!;
		var pluginsPath = Path.Combine(profileDirectory, "plugins.txt");
		File.WriteAllLines(pluginsPath, ["# header", "*Existing.esp", "Inactive.esp"]);
		mocker.GetMock<IProcessRunner>()
			.Setup(x => x.StartProcessAndAssertSuccess(It.IsAny<ProcessStartInfo>(), true, CancellationToken.None, null))
			.Callback(() => File.WriteAllLines(pluginsPath, ["# header", "*Existing.esp", "Inactive.esp", "NewPlugin.esp"]))
			.Returns(Task.CompletedTask);

		// Act
		await sut.ActivatePlugins(["Inactive.esp", "NewPlugin.esp"], true, CancellationToken.None);

		// Assert
		using (Assert.EnterMultipleScope())
		{
			Assert.That(File.ReadAllLines(pluginsPath),
				Is.EqualTo(new[] { "# header", "*Existing.esp", "*Inactive.esp", "*NewPlugin.esp" }));
			mocker.GetMock<IProcessRunner>().Verify(
				x => x.StartProcessAndAssertSuccess(It.IsAny<ProcessStartInfo>(), true, CancellationToken.None, null),
				Times.Once);
		}
	}

	[Test]
	public async Task ActivatePlugins_ActivateWithPluginStillMissingAfterRefresh_LogsWarningAndActivatesFoundPlugins()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var logger = new RecordingLogger<ModOrganizerService>();
		SetupWithRealModListEdits(mocker, temp.Path, logger);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var profileDirectory = Path.GetDirectoryName(CreateProfile(temp.Path, "Profile", "LocalSaves=true"))!;
		var pluginsPath = Path.Combine(profileDirectory, "plugins.txt");
		File.WriteAllLines(pluginsPath, ["# header", "Existing.esp"]);
		mocker.GetMock<IProcessRunner>()
			.Setup(x => x.StartProcessAndAssertSuccess(It.IsAny<ProcessStartInfo>(), true, CancellationToken.None, null))
			.Returns(Task.CompletedTask);

		// Act
		await sut.ActivatePlugins(["Existing.esp", "StillMissing.esp"], true, CancellationToken.None);

		// Assert
		var warnings = logger.Entries.Where(x => x.Level == LogLevel.Warning).ToArray();
		using (Assert.EnterMultipleScope())
		{
			Assert.That(File.ReadAllLines(pluginsPath), Is.EqualTo(new[] { "# header", "*Existing.esp" }));
			Assert.That(warnings, Has.Length.EqualTo(1));
			Assert.That(warnings[0].Message, Does.Contain("StillMissing.esp"));
			mocker.GetMock<IProcessRunner>().Verify(
				x => x.StartProcessAndAssertSuccess(It.IsAny<ProcessStartInfo>(), true, CancellationToken.None, null),
				Times.Once);
		}
	}

	[Test]
	public async Task ActivatePlugins_ActivateWhenAllPluginsAlreadyPresent_DoesNotRunModOrganizer()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealModListEdits(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var profileDirectory = Path.GetDirectoryName(CreateProfile(temp.Path, "Profile", "LocalSaves=true"))!;
		var pluginsPath = Path.Combine(profileDirectory, "plugins.txt");
		File.WriteAllLines(pluginsPath, ["# header", "*AlreadyActive.esp", "Inactive.esp"]);

		// Act
		await sut.ActivatePlugins(["AlreadyActive.esp", "Inactive.esp"], true, CancellationToken.None);

		// Assert
		Assert.That(File.ReadAllLines(pluginsPath),
			Is.EqualTo(new[] { "# header", "*AlreadyActive.esp", "*Inactive.esp" }));
		mocker.GetMock<IProcessRunner>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task ActivatePlugins_DeactivateWithMissingPlugin_DoesNotRunModOrganizerAndLogsWarning()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var logger = new RecordingLogger<ModOrganizerService>();
		SetupWithRealModListEdits(mocker, temp.Path, logger);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var profileDirectory = Path.GetDirectoryName(CreateProfile(temp.Path, "Profile", "LocalSaves=true"))!;
		var pluginsPath = Path.Combine(profileDirectory, "plugins.txt");
		File.WriteAllLines(pluginsPath, ["# header", "*Active.esp"]);

		// Act
		await sut.ActivatePlugins(["Active.esp", "Missing.esp"], false, CancellationToken.None);

		// Assert
		var warnings = logger.Entries.Where(x => x.Level == LogLevel.Warning).ToArray();
		using (Assert.EnterMultipleScope())
		{
			Assert.That(File.ReadAllLines(pluginsPath), Is.EqualTo(new[] { "# header", "Active.esp" }));
			Assert.That(warnings, Has.Length.EqualTo(1));
			Assert.That(warnings[0].Message, Does.Contain("Missing.esp"));
		}
		mocker.GetMock<IProcessRunner>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task ActivatePlugins_EmptyPluginList_DoesNothing()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupForInstall(mocker, temp.Path, NullLogger<ModOrganizerService>.Instance);
		var sut = mocker.CreateInstance<ModOrganizerService>();

		// Act
		await sut.ActivatePlugins([], true, CancellationToken.None);

		// Assert
		mocker.GetMock<IFileSystemUtils>().VerifyNoOtherCalls();
		mocker.GetMock<IProcessRunner>().VerifyNoOtherCalls();
	}

	[Test]
	public void ActivatePlugins_RefreshFails_PropagatesExceptionWithoutWritingPluginsTxt()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealModListEdits(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var profileDirectory = Path.GetDirectoryName(CreateProfile(temp.Path, "Profile", "LocalSaves=true"))!;
		var pluginsPath = Path.Combine(profileDirectory, "plugins.txt");
		File.WriteAllLines(pluginsPath, ["Existing.esp"]);
		mocker.GetMock<IProcessRunner>()
			.Setup(x => x.StartProcessAndAssertSuccess(It.IsAny<ProcessStartInfo>(), true, CancellationToken.None, null))
			.ThrowsAsync(new InvalidOperationException("MO2 failed"));

		// Act
		// Assert
		Assert.That(async () => await sut.ActivatePlugins(["Existing.esp", "New.esp"], true, CancellationToken.None),
			Throws.InvalidOperationException);
		Assert.That(File.ReadAllLines(pluginsPath), Is.EqualTo(new[] { "Existing.esp" }));
		mocker.GetMock<IFileSystemUtils>().Verify(
			x => x.WriteAllLines(pluginsPath, It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()),
			Times.Never);
	}

	[Test]
	public async Task ActivateMod_ActivatingModWithPluginMissingFromPluginsTxt_RunsModOrganizerOnlyOnce()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		var logger = new RecordingLogger<ModOrganizerService>();
		SetupWithRealModListEdits(mocker, temp.Path, logger);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modListPath = SetupInstallProfile(temp.Path);
		var pluginsPath = Path.Combine(Path.GetDirectoryName(modListPath)!, "plugins.txt");
		var modDirectory = Directory.CreateDirectory(Path.Combine(sut.ModsDirectory, "MyMod")).FullName;
		await File.WriteAllTextAsync(Path.Combine(modDirectory, "MyMod.esp"), string.Empty);
		await File.WriteAllTextAsync(Path.Combine(modDirectory, "Missing.esp"), string.Empty);
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.DirectoryExists(modDirectory)).Returns(true);
		fileSystem.Setup(x => x.IsDirectoryEmpty(modDirectory)).Returns(false);
		mocker.GetMock<IProcessRunner>()
			.Setup(x => x.StartProcessAndAssertSuccess(It.IsAny<ProcessStartInfo>(), true, CancellationToken.None, null))
			.Callback(() => File.WriteAllLines(pluginsPath, ["MyMod.esp"]))
			.Returns(Task.CompletedTask);

		// Act
		await sut.ActivateMod("MyMod", true, true, CancellationToken.None);

		// Assert
		var warnings = logger.Entries.Where(x => x.Level == LogLevel.Warning).ToArray();
		using (Assert.EnterMultipleScope())
		{
			Assert.That(File.ReadAllLines(modListPath), Has.Some.EqualTo("+MyMod"));
			Assert.That(File.ReadAllLines(pluginsPath), Is.EqualTo(new[] { "*MyMod.esp" }));
			Assert.That(warnings, Has.Length.EqualTo(1));
			Assert.That(warnings[0].Message, Does.Contain("Missing.esp"));
			mocker.GetMock<IProcessRunner>().Verify(
				x => x.StartProcessAndAssertSuccess(It.IsAny<ProcessStartInfo>(), true, CancellationToken.None, null),
				Times.Once);
		}
	}

	[Test]
	public async Task MergePlugins_PartialPluginsFile_MergesItIntoPluginsAndRebuildsLoadOrder()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealModListEdits(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var profileDirectory = Path.GetDirectoryName(CreateProfile(temp.Path, "Profile", "LocalSaves=true"))!;
		var pluginsPath = Path.Combine(profileDirectory, "plugins.txt");
		var loadOrderPath = Path.Combine(profileDirectory, "loadorder.txt");
		File.WriteAllLines(pluginsPath, ["# header", "*Base.esp", "*Other.esp", "Patch.esp"]);
		File.WriteAllLines(loadOrderPath, ["# header", "Skyrim.esm", "Base.esp", "Other.esp", "Patch.esp"]);
		var mergedPath = Path.Combine(temp.Path, "merged plugins.txt");
		File.WriteAllLines(mergedPath, ["*Base.esp", "*Patch.esp", "*New.esp"]);

		// Act
		await sut.MergePlugins(mergedPath, null, CancellationToken.None);

		// Assert
		using (Assert.EnterMultipleScope())
		{
			Assert.That(File.ReadAllLines(pluginsPath),
				Is.EqualTo(new[] { "# header", "*Base.esp", "*Other.esp", "*Patch.esp", "*New.esp" }));
			Assert.That(File.ReadAllLines(loadOrderPath),
				Is.EqualTo(new[] { "# header", "Skyrim.esm", "Base.esp", "Other.esp", "Patch.esp", "New.esp" }));
		}
	}

	[Test]
	public async Task MergePlugins_WithBackup_BacksUpProfileAndListsBeforeChangingThem()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealModListEdits(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var profileDirectory = Path.GetDirectoryName(CreateProfile(temp.Path, "Profile", "LocalSaves=true"))!;
		var pluginsPath = Path.Combine(profileDirectory, "plugins.txt");
		File.WriteAllLines(pluginsPath, ["*Base.esp"]);
		var mergedPath = Path.Combine(temp.Path, "merged plugins.txt");
		File.WriteAllLines(mergedPath, ["*New.esp"]);
		var backup = InstallBackupId.ForMod("Mod").ForAction(0, 0);
		PluginsMergeBackup? pluginsBackup = null;
		string[]? pluginsWhenBackedUp = null;
		mocker.GetMock<IInstallBackupService>()
			.Setup(x => x.BackupPluginsBeforeMerge(backup, It.IsAny<PluginsMergeBackup>(), CancellationToken.None))
			.Callback((InstallActionBackup _, PluginsMergeBackup value, CancellationToken _) =>
			{
				pluginsBackup = value;
				pluginsWhenBackedUp = File.ReadAllLines(pluginsPath);
			})
			.Returns(Task.CompletedTask);

		// Act
		await sut.MergePlugins(mergedPath, backup, CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(pluginsBackup?.Profile, Is.EqualTo("Profile"));
			Assert.That(pluginsBackup?.PreviousLines, Is.EqualTo(new[] { "*Base.esp" }));
			Assert.That(pluginsBackup?.MergedLines, Is.EqualTo(new[] { "*New.esp" }));
			Assert.That(pluginsWhenBackedUp, Is.EqualTo(new[] { "*Base.esp" }));
			Assert.That(File.ReadAllLines(pluginsPath), Is.EqualTo(new[] { "*Base.esp", "*New.esp" }));
		});
	}

	[Test]
	public async Task RevertPluginsMerge_Backup_RevertsMergeInBackedUpProfileAndDeletesBackup()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealModListEdits(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var selectedProfileDirectory = Path.GetDirectoryName(CreateProfile(temp.Path, "Selected", "LocalSaves=true"))!;
		var profileDirectory = Directory.CreateDirectory(
			Path.Combine(Path.GetDirectoryName(selectedProfileDirectory)!, "Graph pack")).FullName;
		var pluginsPath = Path.Combine(profileDirectory, "plugins.txt");
		var loadOrderPath = Path.Combine(profileDirectory, "loadorder.txt");
		File.WriteAllLines(pluginsPath, ["*Base.esp", "*New.esp", "*User.esp", "Patch.esp"]);
		File.WriteAllLines(loadOrderPath, ["Skyrim.esm", "Base.esp", "New.esp", "User.esp", "Patch.esp"]);
		var backup = InstallBackupId.ForMod("Mod").ForAction(0, 0);
		var backups = mocker.GetMock<IInstallBackupService>();
		backups.Setup(x => x.ReadPluginsMergeBackup(backup, CancellationToken.None))
			.ReturnsAsync(new PluginsMergeBackup("Graph pack", ["*Base.esp", "*Patch.esp"], ["*New.esp", "Patch.esp"]));
		backups.Setup(x => x.Delete(backup));

		// Act
		var reverted = await sut.RevertPluginsMerge(backup, CancellationToken.None);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(reverted, Is.True);
			Assert.That(File.ReadAllLines(pluginsPath), Is.EqualTo(new[] { "*Base.esp", "*Patch.esp", "*User.esp" }));
			Assert.That(File.ReadAllLines(loadOrderPath),
				Is.EqualTo(new[] { "Skyrim.esm", "Base.esp", "Patch.esp", "User.esp" }));
			backups.Verify(x => x.Delete(backup), Times.Once);
		});
	}

	[Test]
	public async Task CreateOrUpdateMetaIniFile_CommentsNotEmpty_KeepsCommentsAndUpdatesVersion()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = temp.Path });
		mocker.Use<Microsoft.Extensions.Logging.ILogger<ModOrganizerService>>(NullLogger<ModOrganizerService>.Instance);
		mocker.Use(new FileIniDataParser());
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modDirectory = Directory.CreateDirectory(Path.Combine(sut.ModsDirectory, "Mod"));
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.DirectoryExists(modDirectory.FullName)).Returns(true);
		fileSystem.Setup(x => x.IsDirectoryEmpty(modDirectory.FullName)).Returns(false);
		await File.WriteAllTextAsync(Path.Combine(modDirectory.FullName, "meta.ini"),
			"[General]\ncomments=User note\nversion=1.0.0\n");

		// Act
		await sut.CreateOrUpdateMetaIniFile("Mod", "mod.7z", new NuGetVersion(2, 0, 0), "Feed name", CancellationToken.None);

		// Assert
		var mod = sut.InstalledMods.Single();
		using (Assert.EnterMultipleScope())
		{
			Assert.That(mod.Description, Is.EqualTo("User note"));
			Assert.That(mod.Version, Is.EqualTo("2.0.0"));
		}
	}

	[Test]
	public async Task CreateOrUpdateMetaIniFile_CommentsEmpty_WritesComments()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = temp.Path });
		mocker.Use<Microsoft.Extensions.Logging.ILogger<ModOrganizerService>>(NullLogger<ModOrganizerService>.Instance);
		mocker.Use(new FileIniDataParser());
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modDirectory = Directory.CreateDirectory(Path.Combine(sut.ModsDirectory, "Mod"));
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.DirectoryExists(modDirectory.FullName)).Returns(true);
		fileSystem.Setup(x => x.IsDirectoryEmpty(modDirectory.FullName)).Returns(false);
		await File.WriteAllTextAsync(Path.Combine(modDirectory.FullName, "meta.ini"), "[General]\ncomments=\n");

		// Act
		await sut.CreateOrUpdateMetaIniFile("Mod", "mod.7z", new NuGetVersion(2, 0, 0), "Feed name", CancellationToken.None);

		// Assert
		Assert.That(sut.InstalledMods.Single().Description, Is.EqualTo("Feed name"));
	}

	[TestCase(@"C:\Downloads\new.7z", "C:/Downloads/new.7z")]
	[TestCase(null, "C:/Downloads/old.7z")]
	public async Task CreateOrUpdateMetaIniFile_InstallationFile_WritesItOrKeepsRecordedOneWhenUnknown(
		string? installationFile, string expected)
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = temp.Path });
		mocker.Use<Microsoft.Extensions.Logging.ILogger<ModOrganizerService>>(NullLogger<ModOrganizerService>.Instance);
		var parser = new FileIniDataParser();
		mocker.Use(parser);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modDirectory = Directory.CreateDirectory(Path.Combine(sut.ModsDirectory, "Mod"));
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.DirectoryExists(modDirectory.FullName)).Returns(true);
		fileSystem.Setup(x => x.IsDirectoryEmpty(modDirectory.FullName)).Returns(false);
		var metaIniPath = Path.Combine(modDirectory.FullName, "meta.ini");
		await File.WriteAllTextAsync(metaIniPath, "[General]\ninstallationFile=C:/Downloads/old.7z\nversion=1.0.0\n");

		// Act
		await sut.CreateOrUpdateMetaIniFile("Mod", installationFile, new NuGetVersion(1, 0, 1), "Mod", CancellationToken.None);

		// Assert
		Assert.That(parser.ReadFile(metaIniPath)["General"]["installationFile"], Is.EqualTo(expected));
	}

	[Test]
	public async Task DeleteOldSaves_MoreSavesThanKept_DeletesOldestSavesWithTheirCoSavesAndReportsTheirSize()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealFileDeletion(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var savesDirectory = CreateProfile(temp.Path, "Profile", "LocalSaves=true");
		var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		for (var i = 1; i <= 4; i++)
		{
			// Names sort opposite to write times, so only the write time can pick the newest saves.
			CreateSave(savesDirectory, $"Save {5 - i}", start.AddHours(i), saveSize: i * 100, coSaveSize: i * 10);
		}

		// Written after the oldest kept save, so it stays.
		CreateCoSave(savesDirectory, "Orphan", start.AddHours(5), size: 1000);

		// Act
		var deleted = await sut.DeleteOldSaves(2, CancellationToken.None);

		// Assert
		var remaining = Directory.EnumerateFiles(savesDirectory).Select(Path.GetFileName).Order(StringComparer.Ordinal);
		using (Assert.EnterMultipleScope())
		{
			// Saves 4 and 3 (i = 1, 2): 100 + 10 + 200 + 20 bytes; the kept saves and the orphan co-save do not count.
			Assert.That(deleted, Is.EqualTo(new DeletedSavesInfo(2, 330, null)));
			Assert.That(remaining,
				Is.EqualTo(new[] { "Orphan.skse", "Save 1.ess", "Save 1.skse", "Save 2.ess", "Save 2.skse" }));
		}
	}

	[Test]
	public async Task DeleteOldSaves_OrphanCoSavesAroundOldestKeptSave_DeletesOnlyThoseWrittenBeforeIt()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealFileDeletion(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var savesDirectory = CreateProfile(temp.Path, "Profile", "LocalSaves=true");
		var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		CreateSave(savesDirectory, "Newest", start.AddHours(5), saveSize: 300, coSaveSize: 30);
		// The kept save's co-save is older than its game file, so it sets the boundary.
		CreateSave(savesDirectory, "Kept", start.AddHours(4), saveSize: 200, coSaveSize: 20,
			coSaveWriteOffset: TimeSpan.FromHours(-2));
		CreateSave(savesDirectory, "Old", start.AddHours(1), saveSize: 100, coSaveSize: 10);
		CreateCoSave(savesDirectory, "Renamed old", start.AddHours(2).AddSeconds(-1), size: 1000);
		CreateCoSave(savesDirectory, "Renamed at boundary", start.AddHours(2), size: 2000);

		// Act
		var deleted = await sut.DeleteOldSaves(2, CancellationToken.None);

		// Assert
		var remaining = Directory.EnumerateFiles(savesDirectory).Select(Path.GetFileName).Order(StringComparer.Ordinal);
		using (Assert.EnterMultipleScope())
		{
			// Old with its co-save and the orphan written before the boundary: 100 + 10 + 1000 bytes.
			Assert.That(deleted, Is.EqualTo(new DeletedSavesInfo(1, 1110, null)));
			Assert.That(remaining, Is.EqualTo(new[]
			{
				"Kept.ess", "Kept.skse", "Newest.ess", "Newest.skse", "Renamed at boundary.skse",
			}));
		}
	}

	[Test]
	public async Task DeleteOldSaves_NoneKept_DeletesEverySaveAndOrphanCoSave()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealFileDeletion(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var savesDirectory = CreateProfile(temp.Path, "Profile", "LocalSaves=true");
		File.WriteAllBytes(Path.Combine(savesDirectory, "Save 1.ess"), new byte[50]);
		File.WriteAllBytes(Path.Combine(savesDirectory, "Orphan.skse"), new byte[7]);

		// Act
		var deleted = await sut.DeleteOldSaves(0, CancellationToken.None);

		// Assert
		using (Assert.EnterMultipleScope())
		{
			Assert.That(deleted, Is.EqualTo(new DeletedSavesInfo(1, 57, null)));
			Assert.That(Directory.EnumerateFiles(savesDirectory), Is.Empty);
		}
	}

	[Test]
	public async Task DeleteOldSaves_CoSaveCannotBeDeleted_ReturnsSavesDeletedBeforeTheErrorWithIt()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealFileDeletion(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var savesDirectory = CreateProfile(temp.Path, "Profile", "LocalSaves=true");
		var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		CreateSave(savesDirectory, "Newest", start.AddHours(3), saveSize: 300, coSaveSize: 30);
		CreateSave(savesDirectory, "Locked", start.AddHours(2), saveSize: 200, coSaveSize: 20);
		CreateSave(savesDirectory, "Oldest", start.AddHours(1), saveSize: 100, coSaveSize: 10);
		var lockError = new IOException("locked");
		mocker.GetMock<IFileSystemUtils>()
			.Setup(x => x.SafeDeleteFile(Path.Combine(savesDirectory, "Locked.skse")))
			.Returns(new FileSystemUtils.SafeDeleteResult.Error(lockError));

		// Act
		var deleted = await sut.DeleteOldSaves(0, CancellationToken.None);

		// Assert
		var remaining = Directory.EnumerateFiles(savesDirectory).Select(Path.GetFileName).Order(StringComparer.Ordinal);
		using (Assert.EnterMultipleScope())
		{
			// Newest and Locked lost their game files; Locked's co-save stays and is not counted.
			Assert.That(deleted.Count, Is.EqualTo(2));
			Assert.That(deleted.FreedBytes, Is.EqualTo(530));
			Assert.That(deleted.Error, Is.InstanceOf<SaveDeletionException>()
				.With.Property(nameof(SaveDeletionException.FileName)).EqualTo("Locked.skse")
				.With.Property(nameof(Exception.InnerException)).SameAs(lockError));
			Assert.That(remaining, Is.EqualTo(new[] { "Locked.skse", "Oldest.ess", "Oldest.skse" }));
		}
	}

	[Test]
	public void DeleteOldSaves_LocalSavesDisabled_ThrowsWithoutDeleting()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealFileDeletion(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var savesDirectory = CreateProfile(temp.Path, "Profile", "LocalSaves=false");
		File.WriteAllText(Path.Combine(savesDirectory, "Save 1.ess"), string.Empty);

		// Act
		// Assert
		Assert.That(async () => await sut.DeleteOldSaves(0, CancellationToken.None),
			Throws.TypeOf<LocalSavesDisabledException>()
				.With.Property(nameof(LocalSavesDisabledException.Profile)).EqualTo("Profile"));
		Assert.That(File.Exists(Path.Combine(savesDirectory, "Save 1.ess")), Is.True);
	}

	[TestCase("LocalSaves=true", true)]
	[TestCase("LocalSaves=false", false)]
	[TestCase("", false)]
	public async Task GetSavesLocation_SelectedProfile_ReturnsItsLocalOrTheSharedSavesDirectory(string generalSetting, bool isLocal)
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealFileDeletion(mocker, temp.Path);
		var documents = Path.Combine(temp.Path, "Documents");
		mocker.GetMock<IFileSystemUtils>().Setup(x => x.GetSpecialFolderPath(Environment.SpecialFolder.MyDocuments)).Returns(documents);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		CreateProfile(temp.Path, "STB", "LocalSaves=true");
		// Created last, so it is the selected profile; its stale local saves directory exists either way.
		var savesDirectory = CreateProfile(temp.Path, "Second", generalSetting);

		// Act
		var location = await sut.GetSavesLocation(CancellationToken.None);

		// Assert
		var expectedDirectory = isLocal
			? savesDirectory
			: Path.Combine(documents, "My Games", "Skyrim Special Edition", "Saves");
		Assert.That(location, Is.EqualTo(new SavesLocation("Second", expectedDirectory, isLocal)));
	}

	[TestCase("Missing")]
	[TestCase("..")]
	[TestCase("")]
	public void GetSavesLocation_SelectedProfileNotFound_Throws(string selected)
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = LauncherKit.TestSupport.ProductTestSupport.CreateMocker(MockBehavior.Strict);
		SetupWithRealFileDeletion(mocker, temp.Path);
		var sut = mocker.CreateInstance<ModOrganizerService>();
		var modOrganizerDirectory = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
			CreateProfile(temp.Path, "STB", "LocalSaves=true"))))!;
		File.WriteAllText(Path.Combine(modOrganizerDirectory, "ModOrganizer.ini"),
			$"[General]\nselected_profile=@ByteArray({selected})\n");

		// Act
		// Assert
		Assert.That(async () => await sut.GetSavesLocation(CancellationToken.None),
			Throws.TypeOf<ProfileNotFoundException>().With.Property(nameof(ProfileNotFoundException.Profile)).EqualTo(selected));
	}

	private static void SetupSeparatorDirectoryCreation(AutoMocker mocker, TempDirectory temp)
	{
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.EnsureDirectoryExists(It.IsAny<string>(), It.IsAny<bool>()))
			.Callback<string, bool>((path, _) => temp.CreateDirectory(Path.GetRelativePath(temp.Path, path)));
		fileSystem.Setup(x => x.WriteAllText(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.Callback<string, string, CancellationToken>((path, contents, _) =>
				temp.CreateFile(Path.GetRelativePath(temp.Path, path), contents))
			.Returns(Task.CompletedTask);
	}

	private static ModOrganizerService CreateStartSut(AutoMocker mocker, string skyrimDirectory)
	{
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = skyrimDirectory });
		mocker.Use<Microsoft.Extensions.Logging.ILogger<ModOrganizerService>>(NullLogger<ModOrganizerService>.Instance);
		mocker.Use(new FileIniDataParser());
		return mocker.CreateInstance<ModOrganizerService>();
	}

	private static async Task<ProcessStartInfo> StartModOrganizerInternalAsync(AutoMocker mocker, string skyrimDirectory,
		string? programPath, IReadOnlyDictionary<string, string>? environment = null)
	{
		ProcessStartInfo? captured = null;
		mocker.GetMock<IProcessRunner>()
			.Setup(x => x.StartProcessAndAssertSuccess(It.IsAny<ProcessStartInfo>(), false, CancellationToken.None, null))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?>((startInfo, _, _, _) => captured = startInfo)
			.Returns(Task.CompletedTask);
		var sut = CreateStartSut(mocker, skyrimDirectory);
		await sut.StartModOrganizerInternal(programPath, null, environment, false, CancellationToken.None);
		return captured!;
	}

	private static void SetupForInstall(AutoMocker mocker, string skyrimDirectory, ILogger<ModOrganizerService> logger)
	{
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = skyrimDirectory });
		mocker.GetMock<ILaunchersRootDirectoryManager>().SetupGet(x => x.Directory).Returns(skyrimDirectory);
		mocker.Use<ILogger<ModOrganizerService>>(logger);
		mocker.Use(new FileIniDataParser());
	}

	private static string SetupInstallProfile(string skyrimDirectory)
	{
		var profileDirectory = Path.GetDirectoryName(CreateProfile(skyrimDirectory, "Profile", "LocalSaves=true"))!;
		var modListPath = Path.Combine(profileDirectory, "modlist.txt");
		File.WriteAllLines(modListPath, ["# header"]);
		File.WriteAllText(Path.Combine(profileDirectory, "plugins.txt"), string.Empty);
		return modListPath;
	}

	private static void SetupWithRealModListEdits(AutoMocker mocker, string skyrimDirectory,
		ILogger<ModOrganizerService>? logger = null)
	{
		SetupForInstall(mocker, skyrimDirectory, logger ?? NullLogger<ModOrganizerService>.Instance);
		mocker.GetMock<IFileSystemUtils>()
			.Setup(x => x.ModifyFileLines(It.IsAny<string>(), It.IsAny<Func<string[], IEnumerable<string>>>(),
				It.IsAny<CancellationToken>()))
			.Returns((string path, Func<string[], IEnumerable<string>> modify, CancellationToken cancellationToken) =>
				File.WriteAllLinesAsync(path, modify(File.ReadAllLines(path)), cancellationToken));
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.FileExists(It.IsAny<string>())).Returns((string path) => File.Exists(path));
		fileSystem.Setup(x => x.ReadAllLines(It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.Returns((string path, CancellationToken cancellationToken) => File.ReadAllLinesAsync(path, cancellationToken));
		fileSystem.Setup(x => x.WriteAllLines(It.IsAny<string>(), It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
			.Returns((string path, IEnumerable<string> lines, CancellationToken cancellationToken) =>
				File.WriteAllLinesAsync(path, lines, cancellationToken));
	}

	/// <summary>Creates the selected profile <c>Profile</c> with the given mod list and returns its path.</summary>
	private static string CreateModList(string skyrimDirectory, params string[] lines)
	{
		var profileDirectory = Path.GetDirectoryName(CreateProfile(skyrimDirectory, "Profile", "LocalSaves=true"))!;
		var modListPath = Path.Combine(profileDirectory, "modlist.txt");
		File.WriteAllLines(modListPath, lines);
		return modListPath;
	}

	private static void SetupWithRealFileDeletion(AutoMocker mocker, string skyrimDirectory)
	{
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = skyrimDirectory });
		mocker.Use<Microsoft.Extensions.Logging.ILogger<ModOrganizerService>>(NullLogger<ModOrganizerService>.Instance);
		mocker.Use(new FileIniDataParser());
		mocker.GetMock<IFileSystemUtils>()
			.Setup(x => x.SafeDeleteFile(It.IsAny<string>()))
			.Returns((string path) =>
			{
				if (!File.Exists(path))
				{
					return FileSystemUtils.SafeDeleteResult.NotExist.Instance;
				}

				File.Delete(path);
				return FileSystemUtils.SafeDeleteResult.Success.Instance;
			});
	}

	/// <summary>Creates the selected profile with the given <c>[General]</c> setting and returns its saves directory.</summary>
	private static string CreateProfile(string skyrimDirectory, string profile, string generalSetting)
	{
		var modOrganizerDirectory = new AppSettings { SkyrimDirectory = skyrimDirectory }.GetModOrganizerDirectory(ProductTestSupport.CreateProduct())!;
		var profileDirectory = Path.Combine(modOrganizerDirectory, "profiles", profile);
		var savesDirectory = Directory.CreateDirectory(Path.Combine(profileDirectory, "saves")).FullName;
		File.WriteAllText(Path.Combine(modOrganizerDirectory, "ModOrganizer.ini"),
			$"[General]\nselected_profile=@ByteArray({profile})\n");
		File.WriteAllText(Path.Combine(profileDirectory, "settings.ini"), $"[General]\n{generalSetting}\n");
		return savesDirectory;
	}

	private static void CreateSave(string savesDirectory, string name, DateTime lastWriteTimeUtc, int saveSize,
		int coSaveSize, TimeSpan coSaveWriteOffset = default)
	{
		var savePath = Path.Combine(savesDirectory, $"{name}.ess");
		File.WriteAllBytes(savePath, new byte[saveSize]);
		File.SetLastWriteTimeUtc(savePath, lastWriteTimeUtc);
		CreateCoSave(savesDirectory, name, lastWriteTimeUtc + coSaveWriteOffset, coSaveSize);
	}

	private static void CreateCoSave(string savesDirectory, string name, DateTime lastWriteTimeUtc, int size)
	{
		var coSavePath = Path.Combine(savesDirectory, $"{name}.skse");
		File.WriteAllBytes(coSavePath, new byte[size]);
		File.SetLastWriteTimeUtc(coSavePath, lastWriteTimeUtc);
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
