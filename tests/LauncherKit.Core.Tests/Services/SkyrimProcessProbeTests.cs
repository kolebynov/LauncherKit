using LauncherKit.Core.Models;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Infrastructure;
using LauncherKit.TestSupport;

namespace LauncherKit.Core.Tests.Services;

[TestFixture]
public sealed class SkyrimProcessProbeTests
{
	private const string SkyrimDirectory = @"C:\Skyrim";
	private static readonly string GamePath = Path.Combine(SkyrimDirectory, "SkyrimSE.exe");
	private static readonly string LoaderPath = Path.Combine(SkyrimDirectory, "skse64_loader.exe");
	private static readonly string ModOrganizerPath = Path.Combine(SkyrimDirectory, "Example MO", "ModOrganizer.exe");
	private static readonly string CommandPromptPath = Path.GetFullPath(
		Path.Combine(Environment.ExpandEnvironmentVariables("%windir%"), "System32", "cmd.exe"));
	private static readonly DateTime RootCreated = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
	private static readonly ProcessIdentity Root = new(100, RootCreated);
	private static readonly SkyrimRelativePath LoaderProgram = new("skse64_loader.exe");

	[Test]
	public void FindGame_DirectModOrganizerChain_ReturnsOpenedGame()
	{
		// Arrange
		var mocker = CreateMocker();
		var game = mocker.GetMock<ISkyrimGameProcess>();
		var snapshot = mocker.GetMock<IWindowsProcessSnapshotSource>();
		SetupSnapshot(snapshot,
			Observation(100, 1, ModOrganizerPath, RootCreated),
			Observation(200, 100, LoaderPath, RootCreated.AddSeconds(1)),
			Observation(300, 200, GamePath, RootCreated.AddSeconds(2)));
		snapshot.Setup(x => x.TryOpenGameProcess(300, RootCreated.AddSeconds(2), GamePath)).Returns(game.Object);
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(Root, LoaderProgram);

		// Assert
		Assert.That(result, Is.SameAs(game.Object));
	}

	[Test]
	public void FindGame_CommandPromptEnvironmentChain_ReturnsOpenedGame()
	{
		// Arrange
		var mocker = CreateMocker();
		var game = mocker.GetMock<ISkyrimGameProcess>();
		var snapshot = mocker.GetMock<IWindowsProcessSnapshotSource>();
		var root = new ProcessIdentity(50, RootCreated);
		SetupSnapshot(snapshot,
			Observation(50, 1, CommandPromptPath, RootCreated),
			Observation(60, 50, ModOrganizerPath, RootCreated.AddSeconds(1)),
			Observation(70, 60, LoaderPath, RootCreated.AddSeconds(2)),
			Observation(80, 70, GamePath, RootCreated.AddSeconds(3)));
		snapshot.Setup(x => x.TryOpenGameProcess(80, RootCreated.AddSeconds(3), GamePath)).Returns(game.Object);
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(root, LoaderProgram);

		// Assert
		Assert.That(result, Is.SameAs(game.Object));
	}

	[Test]
	public void FindGame_IntermediatesBetweenChainNodes_AllowsThem()
	{
		// Arrange
		var mocker = CreateMocker();
		var game = mocker.GetMock<ISkyrimGameProcess>();
		var snapshot = mocker.GetMock<IWindowsProcessSnapshotSource>();
		SetupSnapshot(snapshot,
			Observation(100, 1, ModOrganizerPath, RootCreated),
			Observation(110, 100, @"C:\Program Files\Helper\helper.exe", RootCreated.AddSeconds(1)),
			Observation(200, 110, LoaderPath, RootCreated.AddSeconds(2)),
			Observation(210, 200, @"C:\Program Files\Helper\launcher-helper.exe", RootCreated.AddSeconds(3)),
			Observation(300, 210, GamePath, RootCreated.AddSeconds(4)));
		snapshot.Setup(x => x.TryOpenGameProcess(300, RootCreated.AddSeconds(4), GamePath)).Returns(game.Object);
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(Root, LoaderProgram);

		// Assert
		Assert.That(result, Is.SameAs(game.Object));
	}

	[Test]
	public void FindGame_PathComparison_IsCaseInsensitive()
	{
		// Arrange
		var mocker = CreateMocker();
		var game = mocker.GetMock<ISkyrimGameProcess>();
		var snapshot = mocker.GetMock<IWindowsProcessSnapshotSource>();
		SetupSnapshot(snapshot,
			Observation(100, 1, ModOrganizerPath.ToUpperInvariant(), RootCreated),
			Observation(200, 100, @"c:\skyrim\SKSE64_LOADER.EXE", RootCreated.AddSeconds(1)),
			Observation(300, 200, @"C:\SKYRIM\skyrimse.EXE", RootCreated.AddSeconds(2)));
		snapshot.Setup(x => x.TryOpenGameProcess(300, RootCreated.AddSeconds(2), GamePath)).Returns(game.Object);
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(Root, LoaderProgram);

		// Assert
		Assert.That(result, Is.SameAs(game.Object));
	}

	[Test]
	public void FindGame_GameAtAnotherDirectory_ReturnsNull()
	{
		// Arrange
		var mocker = CreateMocker();
		var snapshot = SetupChainedSnapshot(mocker, gamePath: @"C:\Other Skyrim\SkyrimSE.exe");
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(Root, LoaderProgram);

		// Assert
		Assert.That(result, Is.Null);
		snapshot.Verify(x => x.TryOpenGameProcess(It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<string>()), Times.Never);
	}

	[Test]
	public void FindGame_ChainUnderAnotherRoot_ReturnsNull()
	{
		// Arrange
		var mocker = CreateMocker();
		var snapshot = mocker.GetMock<IWindowsProcessSnapshotSource>();
		var foreignRootTime = RootCreated.AddMinutes(1);
		SetupSnapshot(snapshot,
			// The launched root exists, but the game chain descends from a different process.
			Observation(100, 1, ModOrganizerPath, RootCreated),
			Observation(900, 1, ModOrganizerPath, foreignRootTime),
			Observation(910, 900, LoaderPath, foreignRootTime.AddSeconds(1)),
			Observation(920, 910, GamePath, foreignRootTime.AddSeconds(2)));
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(Root, LoaderProgram);

		// Assert
		Assert.That(result, Is.Null);
		snapshot.Verify(x => x.TryOpenGameProcess(It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<string>()), Times.Never);
	}

	[Test]
	public void FindGame_RootCreationTimeDiffers_RejectsReusedProcessId()
	{
		// Arrange
		var mocker = CreateMocker();
		var snapshot = mocker.GetMock<IWindowsProcessSnapshotSource>();
		var actualRootCreated = RootCreated.AddSeconds(5);
		SetupSnapshot(snapshot,
			Observation(100, 1, ModOrganizerPath, actualRootCreated),
			Observation(200, 100, LoaderPath, actualRootCreated.AddSeconds(1)),
			Observation(300, 200, GamePath, actualRootCreated.AddSeconds(2)));
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(Root, LoaderProgram);

		// Assert
		Assert.That(result, Is.Null);
		snapshot.Verify(x => x.TryOpenGameProcess(It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<string>()), Times.Never);
	}

	[Test]
	public void FindGame_MissingParentLink_ReturnsNull()
	{
		// Arrange
		var mocker = CreateMocker();
		var snapshot = mocker.GetMock<IWindowsProcessSnapshotSource>();
		SetupSnapshot(snapshot,
			Observation(100, 1, ModOrganizerPath, RootCreated),
			// The loader is absent, so the game's parent link is missing.
			Observation(300, 200, GamePath, RootCreated.AddSeconds(2)));
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(Root, LoaderProgram);

		// Assert
		Assert.That(result, Is.Null);
	}

	[Test]
	public void FindGame_ParentLinksCycle_ReturnsNull()
	{
		// Arrange
		var mocker = CreateMocker();
		var snapshot = mocker.GetMock<IWindowsProcessSnapshotSource>();
		SetupSnapshot(snapshot,
			Observation(100, 1, ModOrganizerPath, RootCreated),
			Observation(200, 300, LoaderPath, RootCreated.AddSeconds(1)),
			Observation(300, 200, GamePath, RootCreated.AddSeconds(2)));
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(Root, LoaderProgram);

		// Assert
		Assert.That(result, Is.Null);
	}

	[Test]
	public void FindGame_ParentCreatedAfterChild_ReturnsNull()
	{
		// Arrange
		var mocker = CreateMocker();
		var snapshot = mocker.GetMock<IWindowsProcessSnapshotSource>();
		SetupSnapshot(snapshot,
			Observation(100, 1, ModOrganizerPath, RootCreated),
			Observation(200, 100, LoaderPath, RootCreated.AddSeconds(20)),
			Observation(300, 200, GamePath, RootCreated.AddSeconds(10)));
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(Root, LoaderProgram);

		// Assert
		Assert.That(result, Is.Null);
	}

	[Test]
	public void FindGame_MissingPlayLoader_ReturnsNull()
	{
		// Arrange
		var mocker = CreateMocker();
		var snapshot = mocker.GetMock<IWindowsProcessSnapshotSource>();
		SetupSnapshot(snapshot,
			Observation(100, 1, ModOrganizerPath, RootCreated),
			Observation(300, 100, GamePath, RootCreated.AddSeconds(1)));
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(Root, LoaderProgram);

		// Assert
		Assert.That(result, Is.Null);
	}

	[Test]
	public void FindGame_ChainWithoutModOrganizer_ReturnsNull()
	{
		// Arrange
		var mocker = CreateMocker();
		var snapshot = mocker.GetMock<IWindowsProcessSnapshotSource>();
		var root = new ProcessIdentity(50, RootCreated);
		SetupSnapshot(snapshot,
			Observation(50, 1, CommandPromptPath, RootCreated),
			Observation(200, 50, LoaderPath, RootCreated.AddSeconds(1)),
			Observation(300, 200, GamePath, RootCreated.AddSeconds(2)));
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(root, LoaderProgram);

		// Assert
		Assert.That(result, Is.Null);
	}

	[Test]
	public void FindGame_RootIsNeitherModOrganizerNorCommandPrompt_ReturnsNull()
	{
		// Arrange
		var mocker = CreateMocker();
		var snapshot = mocker.GetMock<IWindowsProcessSnapshotSource>();
		var unrelatedRoot = Path.Combine(SkyrimDirectory, "Example MO", "Other.exe");
		SetupSnapshot(snapshot,
			Observation(100, 1, unrelatedRoot, RootCreated),
			Observation(200, 100, LoaderPath, RootCreated.AddSeconds(1)),
			Observation(300, 200, GamePath, RootCreated.AddSeconds(2)));
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(Root, LoaderProgram);

		// Assert
		Assert.That(result, Is.Null);
	}

	[Test]
	public void FindGame_AncestorDetailsUnavailable_ReturnsNull()
	{
		// Arrange
		var mocker = CreateMocker();
		var snapshot = mocker.GetMock<IWindowsProcessSnapshotSource>();
		snapshot.Setup(x => x.GetProcessEntries()).Returns(
		[
			new WindowsProcessEntry(100, 1, "ModOrganizer.exe"),
			new WindowsProcessEntry(200, 100, "skse64_loader.exe"),
			new WindowsProcessEntry(300, 200, "SkyrimSE.exe"),
		]);
		snapshot.Setup(x => x.TryGetProcessDetails(300)).Returns(new WindowsProcessDetails(GamePath, RootCreated.AddSeconds(2)));
		snapshot.Setup(x => x.TryGetProcessDetails(200)).Returns(new WindowsProcessDetails(LoaderPath, RootCreated.AddSeconds(1)));
		snapshot.Setup(x => x.TryGetProcessDetails(100)).Returns((WindowsProcessDetails?)null);
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(Root, LoaderProgram);

		// Assert
		Assert.That(result, Is.Null);
	}

	[Test]
	public void FindGame_GameExitsBeforeHandleOpens_ReturnsNull()
	{
		// Arrange
		var mocker = CreateMocker();
		var snapshot = SetupChainedSnapshot(mocker);
		snapshot.Setup(x => x.TryOpenGameProcess(300, RootCreated.AddSeconds(2), GamePath))
			.Returns((ISkyrimGameProcess?)null);
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(Root, LoaderProgram);

		// Assert
		Assert.That(result, Is.Null);
	}

	[Test]
	public void FindGame_NoSkyrimConfigured_ReturnsNullWithoutSnapshotting()
	{
		// Arrange
		var mocker = ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings());
		var snapshot = mocker.GetMock<IWindowsProcessSnapshotSource>();
		var sut = mocker.CreateInstance<SkyrimProcessProbe>(enablePrivate: true);

		// Act
		var result = sut.FindGame(Root, LoaderProgram);

		// Assert
		Assert.That(result, Is.Null);
		snapshot.VerifyNoOtherCalls();
	}

	private static AutoMocker CreateMocker()
	{
		var mocker = ProductTestSupport.CreateMocker(MockBehavior.Strict);
		OptionsStubs.Snapshot(mocker, new AppSettings { SkyrimDirectory = SkyrimDirectory });
		return mocker;
	}

	private static Mock<IWindowsProcessSnapshotSource> SetupChainedSnapshot(AutoMocker mocker, string? gamePath = null)
	{
		var snapshot = mocker.GetMock<IWindowsProcessSnapshotSource>();
		SetupSnapshot(snapshot,
			Observation(100, 1, ModOrganizerPath, RootCreated),
			Observation(200, 100, LoaderPath, RootCreated.AddSeconds(1)),
			Observation(300, 200, gamePath ?? GamePath, RootCreated.AddSeconds(2)));
		return snapshot;
	}

	private static void SetupSnapshot(Mock<IWindowsProcessSnapshotSource> snapshot, params ProcessObservation[] observations)
	{
		snapshot.Setup(x => x.GetProcessEntries()).Returns(
			observations.Select(x => new WindowsProcessEntry(x.ProcessId, x.ParentProcessId, Path.GetFileName(x.ImagePath)))
				.ToArray());
		snapshot.Setup(x => x.TryGetProcessDetails(It.IsAny<int>())).Returns((int processId) =>
		{
			var observation = observations.FirstOrDefault(x => x.ProcessId == processId);
			return observation is null
				? (WindowsProcessDetails?)null
				: new WindowsProcessDetails(observation.ImagePath, observation.Created);
		});
	}

	private static ProcessObservation Observation(int processId, int parentProcessId, string imagePath, DateTime created) =>
		new(processId, parentProcessId, imagePath, created);

	private sealed record ProcessObservation(int ProcessId, int ParentProcessId, string ImagePath, DateTime Created);
}
