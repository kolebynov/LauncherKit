using System.Diagnostics;
using System.IO.Compression;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LauncherKit.Core.Models;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Infrastructure;
using LauncherKit.TestSupport;

namespace LauncherKit.Core.Tests.Services;

[TestFixture]
public sealed class SavesServiceTests
{
	private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

	[TestCase(1, new[] { "Alpha.ess", "Alpha.skse" })]
	[TestCase(3, new[] { "Alpha.ess", "Alpha.skse", "Zeta.ess", "zeta.SKSE", "Mid.ess" })]
	[TestCase(10, new[] { "Alpha.ess", "Alpha.skse", "Zeta.ess", "zeta.SKSE", "Mid.ess", "Beta.ess" })]
	public async Task CollectSaves_LocalSaves_ArchivesNewestSavesWithTheirCoSavesAndOpensItsDirectory(int count, string[] expected)
	{
		// Arrange
		using var temp = new TempDirectory();
		var savesDirectory = Directory.CreateDirectory(Path.Combine(temp.Path, "saves")).FullName;
		// Names sort opposite to write times; a co-save older than its save still goes with it.
		CreateFile(savesDirectory, "Alpha.ess", Start.AddHours(4));
		CreateFile(savesDirectory, "Alpha.skse", Start);
		CreateFile(savesDirectory, "Zeta.ess", Start.AddHours(3));
		CreateFile(savesDirectory, "zeta.SKSE", Start.AddHours(3));
		// Equal write times: the descending name decides.
		CreateFile(savesDirectory, "Beta.ess", Start.AddHours(2));
		CreateFile(savesDirectory, "Mid.ess", Start.AddHours(2));
		// Newer than every save, but not saves of this directory.
		CreateFile(savesDirectory, "Orphan.skse", Start.AddHours(10));
		CreateFile(savesDirectory, "Alpha.ess.bak", Start.AddHours(10));
		Directory.CreateDirectory(Path.Combine(savesDirectory, "Nested"));
		CreateFile(Path.Combine(savesDirectory, "Nested"), "Nested.ess", Start.AddHours(10));
		var outputDirectory = Directory.CreateDirectory(Path.Combine(temp.Path, "output")).FullName;
		var mocker = CreateMocker(new SavesLocation("Second", savesDirectory, true));
		mocker.GetMock<ITempStorageService>().Setup(x => x.CreateTempDirectory())
			.Returns(new TempStorageService.TempDirectoryHandle(outputDirectory, mocker.Get<IFileSystemUtils>()));
		mocker.GetMock<IProcessRunner>()
			.Setup(x => x.StartProcess(It.Is<ProcessStartInfo>(info => info.FileName == outputDirectory && info.UseShellExecute),
				CancellationToken.None, null, null))
			.ReturnsAsync(0);
		var sut = mocker.CreateInstance<SavesService>();

		// Act
		var result = await sut.CollectSaves(count, CancellationToken.None);

		// Assert
		var archivePath = Path.Combine(outputDirectory, SavesService.ArchiveName);
		using (Assert.EnterMultipleScope())
		{
			Assert.That(result.Value, Is.EqualTo(new CollectSavesResult.Collected(archivePath, expected.Count(x => x.EndsWith(".ess", StringComparison.Ordinal)))));
			using var archive = ZipFile.OpenRead(archivePath);
			Assert.That(archive.Entries.Select(x => x.FullName), Is.EqualTo(expected));
			foreach (var entry in archive.Entries)
			{
				using var reader = new StreamReader(entry.Open());
				Assert.That(await reader.ReadToEndAsync(), Is.EqualTo(entry.FullName));
			}

			Assert.That(Directory.EnumerateFiles(savesDirectory).Count(), Is.EqualTo(8));
			Assert.That(File.ReadAllText(Path.Combine(savesDirectory, "Alpha.ess")), Is.EqualTo("Alpha.ess"));
		}

		mocker.VerifyAll();
	}

	[Test]
	public async Task CollectSaves_LocalSavesDisabled_ReturnsDisabledWithoutWritingAnything()
	{
		// Arrange
		using var temp = new TempDirectory();
		CreateFile(temp.Path, "Save.ess", Start);
		var mocker = CreateMocker(new SavesLocation("Second", temp.Path, false));
		var sut = mocker.CreateInstance<SavesService>();

		// Act
		var result = await sut.CollectSaves(5, CancellationToken.None);

		// Assert
		Assert.That(result.Value, Is.EqualTo(new CollectSavesResult.LocalSavesDisabled("Second")));
	}

	[Test]
	public async Task CollectSaves_OnlyCoSavesOrMissingDirectory_ReturnsNoSavesWithoutWritingAnything()
	{
		// Arrange
		using var temp = new TempDirectory();
		CreateFile(temp.Path, "Orphan.skse", Start);
		var mocker = CreateMocker(new SavesLocation("Second", temp.Path, true));
		var sut = mocker.CreateInstance<SavesService>();
		var missingMocker = CreateMocker(new SavesLocation("Second", Path.Combine(temp.Path, "missing"), true));
		var missingSut = missingMocker.CreateInstance<SavesService>();

		// Act
		var result = await sut.CollectSaves(5, CancellationToken.None);
		var missingResult = await missingSut.CollectSaves(5, CancellationToken.None);

		// Assert
		using (Assert.EnterMultipleScope())
		{
			Assert.That(result.Value, Is.EqualTo(CollectSavesResult.NoSaves.Instance));
			Assert.That(missingResult.Value, Is.EqualTo(CollectSavesResult.NoSaves.Instance));
			Assert.That(Directory.Exists(Path.Combine(temp.Path, "missing")), Is.False);
		}
	}

	[Test]
	public async Task CollectSaves_SaveCannotBeRead_DeletesPartialOutputAndDoesNotOpenIt()
	{
		// Arrange
		using var temp = new TempDirectory();
		var savesDirectory = Directory.CreateDirectory(Path.Combine(temp.Path, "saves")).FullName;
		CreateFile(savesDirectory, "Save.ess", Start);
		var outputDirectory = Directory.CreateDirectory(Path.Combine(temp.Path, "output")).FullName;
		var mocker = CreateMocker(new SavesLocation("Second", savesDirectory, true));
		var fileSystem = mocker.GetMock<IFileSystemUtils>();
		fileSystem.Setup(x => x.SafeDeleteDirectory(outputDirectory)).Returns(() =>
		{
			Directory.Delete(outputDirectory, true);
			return FileSystemUtils.SafeDeleteResult.Success.Instance;
		});
		mocker.GetMock<ITempStorageService>().Setup(x => x.CreateTempDirectory())
			.Returns(new TempStorageService.TempDirectoryHandle(outputDirectory, fileSystem.Object));
		var sut = mocker.CreateInstance<SavesService>();
		await using var locked = new FileStream(Path.Combine(savesDirectory, "Save.ess"), FileMode.Open, FileAccess.Read, FileShare.None);

		// Act
		// Assert
		Assert.That(async () => await sut.CollectSaves(5, CancellationToken.None), Throws.InstanceOf<IOException>());
		Assert.That(Directory.Exists(outputDirectory), Is.False);
	}

	[Test]
	public async Task OpenSavesDirectory_DirectoryExists_OpensIt()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = CreateMocker(new SavesLocation("Second", temp.Path, false));
		mocker.GetMock<IProcessRunner>()
			.Setup(x => x.StartProcess(It.Is<ProcessStartInfo>(info => info.FileName == temp.Path && info.UseShellExecute),
				CancellationToken.None, null, null))
			.ReturnsAsync(0);
		var sut = mocker.CreateInstance<SavesService>();

		// Act
		var result = await sut.OpenSavesDirectory(CancellationToken.None);

		// Assert
		Assert.That(result.Value, Is.EqualTo(new OpenSavesDirectoryResult.Opened(temp.Path)));
		mocker.VerifyAll();
	}

	[Test]
	public async Task OpenSavesDirectory_DirectoryMissing_ReturnsMissingWithoutCreatingOrOpeningIt()
	{
		// Arrange
		using var temp = new TempDirectory();
		var missing = Path.Combine(temp.Path, "Saves");
		var mocker = CreateMocker(new SavesLocation("Second", missing, false));
		var sut = mocker.CreateInstance<SavesService>();

		// Act
		var result = await sut.OpenSavesDirectory(CancellationToken.None);

		// Assert
		using (Assert.EnterMultipleScope())
		{
			Assert.That(result.Value, Is.EqualTo(new OpenSavesDirectoryResult.Missing(missing)));
			Assert.That(Directory.Exists(missing), Is.False);
		}
	}

	private static AutoMocker CreateMocker(SavesLocation location)
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<ILogger<SavesService>>(NullLogger<SavesService>.Instance);
		mocker.GetMock<IModOrganizerService>().Setup(x => x.GetSavesLocation(It.IsAny<CancellationToken>())).ReturnsAsync(location);
		return mocker;
	}

	/// <summary>Creates a file whose content is its own name.</summary>
	private static void CreateFile(string directory, string name, DateTime lastWriteTimeUtc)
	{
		var path = Path.Combine(directory, name);
		File.WriteAllText(path, name);
		File.SetLastWriteTimeUtc(path, lastWriteTimeUtc);
	}
}
