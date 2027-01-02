using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using R3;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Core.Utils;
using LauncherKit.Infrastructure;
using LauncherKit.TestSupport;

namespace LauncherKit.Core.Tests.Services;

[TestFixture]
public sealed class DirectoryPreparationServiceTests
{
	private static readonly string SkyrimDirectory = Path.Combine("C:", "Games", "Skyrim");
	private static readonly string SkyrimLocalDataDirectory = Path.Combine(SkyrimDirectory, ".ExampleLauncher");
	private static readonly string AppDataDirectory = Path.Combine("D:", "LauncherData");
	private static readonly string DownloadsDirectory = Path.Combine(AppDataDirectory, "Downloads");
	private static readonly string TempDirectory = Path.Combine(AppDataDirectory, "Temp");

	[Test]
	public void PrepareConfiguredDirectories_ValidDirectories_NormalizesSkyrimAndCreatesAllFolders()
	{
		// Arrange
		var mocker = CreateMocker();
		var created = SetupFileSystem(mocker, new Dictionary<string, Exception>(), new Dictionary<string, string>
		{
			["relative-skyrim"] = SkyrimDirectory,
		});
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var settings = new AppSettings { SkyrimDirectory = "relative-skyrim", AppDataDirectory = AppDataDirectory };

		// Act
		var result = sut.PrepareConfiguredDirectories(settings);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result is DirectoryPreparationResult.Success, Is.True);
			Assert.That(settings.SkyrimDirectory, Is.EqualTo(SkyrimDirectory));
			Assert.That(settings.AppDataDirectory, Is.EqualTo(AppDataDirectory));
			Assert.That(sut.StartupFailures, Is.Empty);
			Assert.That(created, Is.EqualTo(new[]
			{
				SkyrimDirectory, SkyrimLocalDataDirectory, AppDataDirectory, DownloadsDirectory, TempDirectory,
			}));
		});
	}

	[Test]
	public void PrepareConfiguredDirectories_UnsetDirectories_LeavesThemUnsetAndCreatesNothing()
	{
		// Arrange
		var mocker = CreateMocker();
		var created = SetupFileSystem(mocker, new Dictionary<string, Exception>());
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var settings = new AppSettings();

		// Act
		var result = sut.PrepareConfiguredDirectories(settings);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result is DirectoryPreparationResult.Success, Is.True);
			Assert.That(settings.SkyrimDirectory, Is.Null);
			Assert.That(settings.AppDataDirectory, Is.Null);
			Assert.That(sut.StartupFailures, Is.Empty);
			Assert.That(created, Is.Empty);
		});
	}

	[Test]
	public void PrepareConfiguredDirectories_SkyrimRootFails_ClearsOnlySkyrimAndContinuesWithAppData()
	{
		// Arrange
		var mocker = CreateMocker();
		var created = SetupFileSystem(mocker, new Dictionary<string, Exception>
		{
			[SkyrimDirectory] = new UnauthorizedAccessException("denied"),
		});
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var settings = new AppSettings { SkyrimDirectory = SkyrimDirectory, AppDataDirectory = AppDataDirectory };

		// Act
		var result = sut.PrepareConfiguredDirectories(settings);

		// Assert
		var failures = new[] { new DirectoryFailure(DirectorySetting.SkyrimDirectory, SkyrimDirectory) };
		Assert.Multiple(() =>
		{
			Assert.That(FailuresOf(result), Is.EqualTo(failures));
			Assert.That(settings.SkyrimDirectory, Is.Null);
			Assert.That(settings.AppDataDirectory, Is.EqualTo(AppDataDirectory));
			Assert.That(sut.StartupFailures, Is.EqualTo(failures));
			Assert.That(created, Is.EqualTo(new[]
			{
				SkyrimDirectory, AppDataDirectory, DownloadsDirectory, TempDirectory,
			}));
		});
	}

	[Test]
	public void PrepareConfiguredDirectories_SkyrimLocalDataFails_ClearsSkyrimAndReportsChildPath()
	{
		// Arrange
		var mocker = CreateMocker();
		var created = SetupFileSystem(mocker, new Dictionary<string, Exception>
		{
			[SkyrimLocalDataDirectory] = new IOException("disk unavailable"),
		});
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var settings = new AppSettings { SkyrimDirectory = SkyrimDirectory, AppDataDirectory = AppDataDirectory };

		// Act
		var result = sut.PrepareConfiguredDirectories(settings);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(FailuresOf(result), Is.EqualTo(new[]
			{
				new DirectoryFailure(DirectorySetting.SkyrimDirectory, SkyrimLocalDataDirectory),
			}));
			Assert.That(settings.SkyrimDirectory, Is.Null);
			Assert.That(settings.AppDataDirectory, Is.EqualTo(AppDataDirectory));
			Assert.That(created, Does.Contain(SkyrimLocalDataDirectory).And.Contain(TempDirectory));
		});
	}

	[Test]
	public void PrepareConfiguredDirectories_AppDataRootFails_ClearsOnlyAppData()
	{
		// Arrange
		var mocker = CreateMocker();
		var created = SetupFileSystem(mocker, new Dictionary<string, Exception>
		{
			[AppDataDirectory] = new IOException("disk unavailable"),
		});
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var settings = new AppSettings { SkyrimDirectory = SkyrimDirectory, AppDataDirectory = AppDataDirectory };

		// Act
		var result = sut.PrepareConfiguredDirectories(settings);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(FailuresOf(result), Is.EqualTo(new[]
			{
				new DirectoryFailure(DirectorySetting.AppDataDirectory, AppDataDirectory),
			}));
			Assert.That(settings.SkyrimDirectory, Is.EqualTo(SkyrimDirectory));
			Assert.That(settings.AppDataDirectory, Is.Null);
			Assert.That(created, Is.EqualTo(new[] { SkyrimDirectory, SkyrimLocalDataDirectory, AppDataDirectory }));
		});
	}

	[Test]
	public void PrepareConfiguredDirectories_DownloadsFails_ClearsAppDataAndStillChecksTemp()
	{
		// Arrange
		var mocker = CreateMocker();
		var created = SetupFileSystem(mocker, new Dictionary<string, Exception>
		{
			[DownloadsDirectory] = new UnauthorizedAccessException("denied"),
		});
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var settings = new AppSettings { SkyrimDirectory = SkyrimDirectory, AppDataDirectory = AppDataDirectory };

		// Act
		var result = sut.PrepareConfiguredDirectories(settings);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(FailuresOf(result), Is.EqualTo(new[]
			{
				new DirectoryFailure(DirectorySetting.AppDataDirectory, DownloadsDirectory),
			}));
			Assert.That(settings.SkyrimDirectory, Is.EqualTo(SkyrimDirectory));
			Assert.That(settings.AppDataDirectory, Is.Null);
			Assert.That(created, Does.Contain(DownloadsDirectory).And.Contain(TempDirectory));
		});
	}

	[Test]
	public void PrepareConfiguredDirectories_TempFails_ClearsAppDataAndReportsTempPath()
	{
		// Arrange
		var mocker = CreateMocker();
		SetupFileSystem(mocker, new Dictionary<string, Exception>
		{
			[TempDirectory] = new IOException("disk unavailable"),
		});
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var settings = new AppSettings { SkyrimDirectory = SkyrimDirectory, AppDataDirectory = AppDataDirectory };

		// Act
		var result = sut.PrepareConfiguredDirectories(settings);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(FailuresOf(result), Is.EqualTo(new[]
			{
				new DirectoryFailure(DirectorySetting.AppDataDirectory, TempDirectory),
			}));
			Assert.That(settings.SkyrimDirectory, Is.EqualTo(SkyrimDirectory));
			Assert.That(settings.AppDataDirectory, Is.Null);
		});
	}

	[Test]
	public void PrepareConfiguredDirectories_BothSettingsFail_ClearsBothAndReturnsAllFailures()
	{
		// Arrange
		var mocker = CreateMocker();
		SetupFileSystem(mocker, new Dictionary<string, Exception>
		{
			[SkyrimDirectory] = new UnauthorizedAccessException("denied"),
			[AppDataDirectory] = new UnauthorizedAccessException("denied"),
		});
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var settings = new AppSettings { SkyrimDirectory = SkyrimDirectory, AppDataDirectory = AppDataDirectory };

		// Act
		var result = sut.PrepareConfiguredDirectories(settings);

		// Assert
		var failures = new[]
		{
			new DirectoryFailure(DirectorySetting.SkyrimDirectory, SkyrimDirectory),
			new DirectoryFailure(DirectorySetting.AppDataDirectory, AppDataDirectory),
		};
		Assert.Multiple(() =>
		{
			Assert.That(FailuresOf(result), Is.EqualTo(failures));
			Assert.That(settings.SkyrimDirectory, Is.Null);
			Assert.That(settings.AppDataDirectory, Is.Null);
			Assert.That(sut.StartupFailures, Is.EqualTo(failures));
		});
	}

	[Test]
	public void PrepareConfiguredDirectories_InvalidSkyrimPath_ClearsSkyrimAndDoesNotCreateAnything()
	{
		// Arrange
		var invalidPath = string.Concat("C:", Path.DirectorySeparatorChar, "bad", '\0', "path");
		var mocker = CreateMocker();
		var created = SetupFileSystem(mocker, new Dictionary<string, Exception>(), invalidPaths: [invalidPath]);
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var settings = new AppSettings { SkyrimDirectory = invalidPath };

		// Act
		var result = sut.PrepareConfiguredDirectories(settings);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(FailuresOf(result), Is.EqualTo(new[]
			{
				new DirectoryFailure(DirectorySetting.SkyrimDirectory, invalidPath),
			}));
			Assert.That(settings.SkyrimDirectory, Is.Null);
			Assert.That(created, Is.Empty);
		});
	}

	[Test]
	public void PrepareConfiguredDirectories_UnexpectedFilesystemFailure_Propagates()
	{
		// Arrange
		var mocker = CreateMocker();
		SetupFileSystem(mocker, new Dictionary<string, Exception>
		{
			[SkyrimDirectory] = new InvalidOperationException("unexpected"),
		});
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var settings = new AppSettings { SkyrimDirectory = SkyrimDirectory };

		// Act + Assert
		Assert.That(() => sut.PrepareConfiguredDirectories(settings),
			Throws.TypeOf<InvalidOperationException>().With.Message.EqualTo("unexpected"));
	}

	[Test]
	public void PrepareConfiguredDirectories_SubsequentSuccess_ReplacesStartupFailures()
	{
		// Arrange
		var mocker = CreateMocker();
		var failures = new Dictionary<string, Exception>
		{
			[SkyrimDirectory] = new UnauthorizedAccessException("denied"),
		};
		SetupFileSystem(mocker, failures);
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		Assert.That(sut.PrepareConfiguredDirectories(new AppSettings { SkyrimDirectory = SkyrimDirectory })
			is DirectoryPreparationResult.Failed, Is.True);

		// Act
		failures.Clear();
		var result = sut.PrepareConfiguredDirectories(new AppSettings { SkyrimDirectory = SkyrimDirectory });

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result is DirectoryPreparationResult.Success, Is.True);
			Assert.That(sut.StartupFailures, Is.Empty);
		});
	}

	[Test]
	public void PrepareChosenDirectories_ValidDirectories_PreparesThemWithoutReportingRejection()
	{
		// Arrange
		var mocker = CreateMocker();
		var created = SetupFileSystem(mocker, new Dictionary<string, Exception>());
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var rejected = new List<IReadOnlyList<DirectoryFailure>>();
		using var subscription = sut.ChosenDirectoriesRejected.Subscribe(rejected.Add);

		// Act
		var result = sut.PrepareChosenDirectories(SkyrimDirectory, AppDataDirectory);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result is DirectoryPreparationResult.Success, Is.True);
			Assert.That(rejected, Is.Empty);
			Assert.That(created, Is.EqualTo(new[]
			{
				SkyrimDirectory, SkyrimLocalDataDirectory, AppDataDirectory, DownloadsDirectory, TempDirectory,
			}));
		});
	}

	[Test]
	public void PrepareChosenDirectories_UnsetDirectories_SucceedsWithoutPreparing()
	{
		// Arrange
		var mocker = CreateMocker();
		var created = SetupFileSystem(mocker, new Dictionary<string, Exception>());
		var sut = mocker.CreateInstance<DirectoryPreparationService>();

		// Act
		var result = sut.PrepareChosenDirectories(null, "");

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result is DirectoryPreparationResult.Success, Is.True);
			Assert.That(created, Is.Empty);
		});
	}

	[Test]
	public void PrepareChosenDirectories_MultipleFailures_ReturnsAllFailuresAndPublishesOnce()
	{
		// Arrange
		var mocker = CreateMocker();
		SetupFileSystem(mocker, new Dictionary<string, Exception>
		{
			[SkyrimLocalDataDirectory] = new IOException("unavailable"),
			[DownloadsDirectory] = new UnauthorizedAccessException("denied"),
		});
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var rejected = new List<IReadOnlyList<DirectoryFailure>>();
		using var subscription = sut.ChosenDirectoriesRejected.Subscribe(rejected.Add);

		// Act
		var result = sut.PrepareChosenDirectories(SkyrimDirectory, AppDataDirectory);

		// Assert
		var failures = new[]
		{
			new DirectoryFailure(DirectorySetting.SkyrimDirectory, SkyrimLocalDataDirectory),
			new DirectoryFailure(DirectorySetting.AppDataDirectory, DownloadsDirectory),
		};
		Assert.Multiple(() =>
		{
			Assert.That(FailuresOf(result), Is.EqualTo(failures));
			Assert.That(rejected, Has.Count.EqualTo(1));
			Assert.That(rejected[0], Is.EqualTo(failures));
		});
	}

	[Test]
	public void PrepareChosenDirectories_InvalidSkyrimPath_FailsAndPublishesWithoutPreparing()
	{
		// Arrange
		var invalidPath = string.Concat("C:", Path.DirectorySeparatorChar, "bad", '\0', "path");
		var mocker = CreateMocker();
		var created = SetupFileSystem(mocker, new Dictionary<string, Exception>(), invalidPaths: [invalidPath]);
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var rejected = new List<IReadOnlyList<DirectoryFailure>>();
		using var subscription = sut.ChosenDirectoriesRejected.Subscribe(rejected.Add);

		// Act
		var result = sut.PrepareChosenDirectories(invalidPath, null);

		// Assert
		var failures = new[] { new DirectoryFailure(DirectorySetting.SkyrimDirectory, invalidPath) };
		Assert.Multiple(() =>
		{
			Assert.That(FailuresOf(result), Is.EqualTo(failures));
			Assert.That(rejected, Has.Count.EqualTo(1));
			Assert.That(rejected[0], Is.EqualTo(failures));
			Assert.That(created, Is.Empty);
		});
	}

	[Test]
	public void PrepareChosenDirectories_RepeatedRejection_PublishesAgain()
	{
		// Arrange
		var mocker = CreateMocker();
		SetupFileSystem(mocker, new Dictionary<string, Exception>
		{
			[AppDataDirectory] = new IOException("unavailable"),
		});
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var rejected = new List<IReadOnlyList<DirectoryFailure>>();
		using var subscription = sut.ChosenDirectoriesRejected.Subscribe(rejected.Add);

		// Act
		sut.PrepareChosenDirectories(null, AppDataDirectory);
		sut.PrepareChosenDirectories(null, AppDataDirectory);

		// Assert
		Assert.That(rejected, Has.Count.EqualTo(2));
	}

	[Test]
	public void PrepareChosenDirectories_RejectedCallback_RunsOutsideThePreparationLock()
	{
		// Arrange
		var mocker = CreateMocker();
		SetupFileSystem(mocker, new Dictionary<string, Exception>
		{
			[AppDataDirectory] = new IOException("unavailable"),
		});
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var callbackStarted = 0;
		var otherThreadSucceeded = false;
		using var subscription = sut.ChosenDirectoriesRejected.Subscribe(_ =>
		{
			if (Interlocked.Exchange(ref callbackStarted, 1) != 0)
			{
				return;
			}

			// A preparation on another thread must be able to enter while the callback is still running.
			var otherPreparation = Task.Run(() => sut.PrepareChosenDirectories(null, AppDataDirectory));
			otherThreadSucceeded = otherPreparation.Wait(TimeSpan.FromSeconds(5));
		});

		// Act
		var result = sut.PrepareChosenDirectories(null, AppDataDirectory);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result is DirectoryPreparationResult.Failed, Is.True);
			Assert.That(callbackStarted, Is.EqualTo(1));
			Assert.That(otherThreadSucceeded, Is.True, "The rejection callback must run outside the preparation lock.");
		});
	}

	[TestCase(LauncherEdition.Standard)]
	[TestCase(LauncherEdition.Community)]
	public void PrepareConfiguredDirectories_Skyrim_DoesNotCheckExecutableAndPreparesAllFolders(LauncherEdition edition)
	{
		// Arrange
		var mocker = CreateMocker(edition);
		var created = SetupFileSystem(mocker, new Dictionary<string, Exception>());
		var checker = mocker.GetMock<ISkyrimInstallationChecker>();
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var settings = new AppSettings { SkyrimDirectory = SkyrimDirectory, AppDataDirectory = AppDataDirectory };

		// Act
		var result = sut.PrepareConfiguredDirectories(settings);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result is DirectoryPreparationResult.Success, Is.True);
			Assert.That(settings.SkyrimDirectory, Is.EqualTo(SkyrimDirectory));
			Assert.That(settings.AppDataDirectory, Is.EqualTo(AppDataDirectory));
			Assert.That(sut.StartupFailures, Is.Empty);
			Assert.That(created, Is.EqualTo(new[]
			{
				SkyrimDirectory, SkyrimLocalDataDirectory, AppDataDirectory, DownloadsDirectory, TempDirectory,
			}));
		});
		checker.Verify(x => x.CheckSkyrimInstallation(It.IsAny<string?>()), Times.Never);
	}

	[TestCase(LauncherEdition.Standard, true)]
	[TestCase(LauncherEdition.Standard, false)]
	[TestCase(LauncherEdition.Community, true)]
	[TestCase(LauncherEdition.Community, false)]
	public void PrepareConfiguredDirectories_SavedInvalidSkyrim_KeepsPathAndPreparesAllFolders(
		LauncherEdition edition, bool missing)
	{
		// Arrange
		var detectedVersion = new Version(1, 6, 1170, 0);
		var requiredVersion = new Version(1, 5, 97, 0);
		var mocker = CreateMocker(edition);
		var created = SetupFileSystem(mocker, new Dictionary<string, Exception>());
		SkyrimInstallationCheckResult checkResult = missing
			? new SkyrimInstallationCheckResult.Missing(requiredVersion)
			: new SkyrimInstallationCheckResult.VersionMismatch(detectedVersion, requiredVersion);
		var checker = mocker.GetMock<ISkyrimInstallationChecker>();
		checker.Setup(x => x.CheckSkyrimInstallation(SkyrimDirectory)).Returns(checkResult);
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var settings = new AppSettings { SkyrimDirectory = SkyrimDirectory, AppDataDirectory = AppDataDirectory };

		// Act
		var result = sut.PrepareConfiguredDirectories(settings);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result is DirectoryPreparationResult.Success, Is.True);
			Assert.That(settings.SkyrimDirectory, Is.EqualTo(SkyrimDirectory));
			Assert.That(settings.AppDataDirectory, Is.EqualTo(AppDataDirectory));
			Assert.That(sut.StartupFailures, Is.Empty);
			Assert.That(created, Is.EqualTo(new[]
			{
				SkyrimDirectory, SkyrimLocalDataDirectory, AppDataDirectory, DownloadsDirectory, TempDirectory,
			}));
		});
		checker.Verify(x => x.CheckSkyrimInstallation(It.IsAny<string?>()), Times.Never);
	}

	[TestCase(true)]
	[TestCase(false)]
	public void PrepareChosenDirectories_CommunityInvalidSkyrim_FailsBeforeCreatingFolders(bool missing)
	{
		// Arrange
		var detectedVersion = new Version(1, 6, 1170, 0);
		var requiredVersion = new Version(1, 5, 97, 0);
		var mocker = CreateMocker(LauncherEdition.Community);
		var created = SetupFileSystem(mocker, new Dictionary<string, Exception>());
		var checker = mocker.GetMock<ISkyrimInstallationChecker>();
		if (missing)
		{
			checker.Setup(x => x.CheckSkyrimInstallation(SkyrimDirectory))
				.Returns(new SkyrimInstallationCheckResult.Missing(requiredVersion));
		}
		else
		{
			checker.Setup(x => x.CheckSkyrimInstallation(SkyrimDirectory))
				.Returns(new SkyrimInstallationCheckResult.VersionMismatch(detectedVersion, requiredVersion));
		}

		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var rejected = new List<IReadOnlyList<DirectoryFailure>>();
		using var subscription = sut.ChosenDirectoriesRejected.Subscribe(rejected.Add);

		// Act
		var result = sut.PrepareChosenDirectories(SkyrimDirectory, AppDataDirectory);

		// Assert
		DirectoryFailureReason expectedReason = missing
			? new DirectoryFailureReason.SkyrimMissing(requiredVersion)
			: new DirectoryFailureReason.SkyrimVersionMismatch(detectedVersion, requiredVersion);
		var failures = new[] { new DirectoryFailure(DirectorySetting.SkyrimDirectory, SkyrimDirectory, expectedReason) };
		Assert.Multiple(() =>
		{
			Assert.That(FailuresOf(result), Is.EqualTo(failures));
			Assert.That(rejected, Has.Count.EqualTo(1));
			Assert.That(rejected[0], Is.EqualTo(failures));
			Assert.That(created, Is.EqualTo(new[] { AppDataDirectory, DownloadsDirectory, TempDirectory }));
		});
	}

	[Test]
	public void PrepareChosenDirectories_StandardVersionMismatch_FailsBeforeCreatingSkyrimFolders()
	{
		// Arrange
		var detectedVersion = new Version(1, 6, 1170, 0);
		var requiredVersion = new Version(1, 5, 97, 0);
		var mocker = CreateMocker();
		var created = SetupFileSystem(mocker, new Dictionary<string, Exception>());
		var checker = mocker.GetMock<ISkyrimInstallationChecker>();
		checker.Setup(x => x.CheckSkyrimInstallation(SkyrimDirectory))
			.Returns(new SkyrimInstallationCheckResult.VersionMismatch(detectedVersion, requiredVersion));
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var rejected = new List<IReadOnlyList<DirectoryFailure>>();
		using var subscription = sut.ChosenDirectoriesRejected.Subscribe(rejected.Add);

		// Act
		var result = sut.PrepareChosenDirectories(SkyrimDirectory, AppDataDirectory);

		// Assert
		var failures = new[]
		{
			new DirectoryFailure(DirectorySetting.SkyrimDirectory, SkyrimDirectory,
				new DirectoryFailureReason.SkyrimVersionMismatch(detectedVersion, requiredVersion)),
		};
		Assert.Multiple(() =>
		{
			Assert.That(FailuresOf(result), Is.EqualTo(failures));
			Assert.That(rejected, Has.Count.EqualTo(1));
			Assert.That(rejected[0], Is.EqualTo(failures));
			Assert.That(created, Is.EqualTo(new[] { AppDataDirectory, DownloadsDirectory, TempDirectory }));
		});
	}

	[Test]
	public void PrepareChosenDirectories_StandardMissingSkyrim_PreparesInstallTarget()
	{
		// Arrange
		var requiredVersion = new Version(1, 5, 97, 0);
		var mocker = CreateMocker();
		var created = SetupFileSystem(mocker, new Dictionary<string, Exception>());
		var checker = mocker.GetMock<ISkyrimInstallationChecker>();
		checker.Setup(x => x.CheckSkyrimInstallation(SkyrimDirectory))
			.Returns(new SkyrimInstallationCheckResult.Missing(requiredVersion));
		var sut = mocker.CreateInstance<DirectoryPreparationService>();
		var rejected = new List<IReadOnlyList<DirectoryFailure>>();
		using var subscription = sut.ChosenDirectoriesRejected.Subscribe(rejected.Add);

		// Act
		var result = sut.PrepareChosenDirectories(SkyrimDirectory, null);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(result is DirectoryPreparationResult.Success, Is.True);
			Assert.That(rejected, Is.Empty);
			Assert.That(created, Is.EqualTo(new[] { SkyrimDirectory, SkyrimLocalDataDirectory }));
		});
	}

	private static AutoMocker CreateMocker(LauncherEdition edition = LauncherEdition.Standard)
	{
		var mocker = ProductTestSupport.CreateMocker();
		if (edition != LauncherEdition.Standard)
		{
			OptionsStubs.Options(mocker, ProductTestSupport.CreateProduct(edition: edition));
		}

		mocker.GetMock<ISkyrimInstallationChecker>()
			.Setup(x => x.CheckSkyrimInstallation(It.IsAny<string?>()))
			.Returns(SkyrimInstallationCheckResult.Installed.Instance);
		mocker.Use<ILogger<DirectoryPreparationService>>(NullLogger<DirectoryPreparationService>.Instance);
		return mocker;
	}

	private static IReadOnlyList<DirectoryFailure> FailuresOf(DirectoryPreparationResult result) =>
		result is DirectoryPreparationResult.Failed(var failures)
			? failures
			: throw new AssertionException("Expected a failed directory preparation");

	private static List<string> SetupFileSystem(AutoMocker mocker, Dictionary<string, Exception> failingPaths,
		Dictionary<string, string>? fullPaths = null, IReadOnlyCollection<string>? invalidPaths = null)
	{
		var created = new List<string>();
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.GetFullPath(It.IsAny<string>(), It.IsAny<string>()))
			.Returns((string path, string _) =>
			{
				if (invalidPaths?.Contains(path) == true)
				{
					throw new ArgumentException("Invalid path", nameof(path));
				}

				return fullPaths?.GetValueOrDefault(path, path) ?? path;
			});
		fileSystem.Setup(x => x.EnsureDirectoryExists(It.IsAny<string>(), It.IsAny<bool>()))
			.Callback<string, bool>((path, _) =>
			{
				created.Add(path);
				if (failingPaths.TryGetValue(path, out var exception))
				{
					throw exception;
				}
			});
		return created;
	}
}
