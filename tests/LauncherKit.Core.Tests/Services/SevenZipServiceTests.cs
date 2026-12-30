using System.Diagnostics;
using LauncherKit.Core.Models;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Core.Utils;
using LauncherKit.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LauncherKit.Core.Tests.Services;

[TestFixture]
public sealed class SevenZipServiceTests
{
	private const string ExtractSwitches = "-y -bb0 -bt -bsp1 -bso1 -bse2 -sccUTF-8";

	[Test]
	public async Task ExtractArchive_ArchiveAndDestination_ChecksSpaceAndExtractsWithConsoleSevenZip()
	{
		// Arrange
		var mocker = CreateMocker();
		var runner = mocker.GetMock<IProcessRunner>();
		SetupListing(runner, "l -slt \"archive.7z\"  -sccUTF-8", 1024);
		SetupExtraction(runner, $"x \"archive.7z\" -o\"destination\" {ExtractSwitches}");
		mocker.GetMock<IDiskSpaceChecker>().Setup(x => x.CheckAvailableDiskSpace("destination", 1024));
		var sut = mocker.CreateInstance<SevenZipService>();

		// Act
		await sut.ExtractArchive("archive.7z", "destination", null, CancellationToken.None);

		// Assert
		mocker.VerifyAll();
	}

	[Test]
	public async Task ExtractArchiveExcept_ArchiveAndExcludedEntry_ExtractsWithoutEntry()
	{
		// Arrange
		var mocker = CreateMocker();
		var runner = mocker.GetMock<IProcessRunner>();
		SetupListing(runner, "l -slt \"archive.7z\"  -sccUTF-8", 1024);
		SetupExtraction(runner, $"x \"archive.7z\" -o\"destination\" \"-x!version.txt\" {ExtractSwitches}");
		mocker.GetMock<IDiskSpaceChecker>().Setup(x => x.CheckAvailableDiskSpace("destination", 1024));
		var sut = mocker.CreateInstance<SevenZipService>();

		// Act
		await sut.ExtractArchiveExcept("archive.7z", "destination", "version.txt", null, CancellationToken.None);

		// Assert
		mocker.VerifyAll();
	}

	[TestCase(false, "e")]
	[TestCase(true, "x")]
	public async Task ExtractEntriesFromArchive_RequestedEntries_ExtractsOnlyThemWithCommandByPathMode(
		bool preserveFullPath, string expectedCommand)
	{
		// Arrange
		var mocker = CreateMocker();
		var runner = mocker.GetMock<IProcessRunner>();
		SetupListing(runner, "l -slt -spd \"archive.7z\" \"FOMOD/ModuleConfig.xml\" -sccUTF-8", 1024);
		SetupExtraction(runner,
			$"{expectedCommand} \"archive.7z\" -o\"destination\" -spd \"FOMOD/ModuleConfig.xml\" {ExtractSwitches}");
		mocker.GetMock<IDiskSpaceChecker>().Setup(x => x.CheckAvailableDiskSpace("destination", 1024));
		var sut = mocker.CreateInstance<SevenZipService>();

		// Act
		await sut.ExtractEntriesFromArchive(["FOMOD/ModuleConfig.xml"], "archive.7z", "destination", preserveFullPath, null,
			CancellationToken.None);

		// Assert
		mocker.VerifyAll();
	}

	[Test]
	public void ExtractEntriesFromArchive_NoEntries_RejectsBeforeListingOrExtraction()
	{
		// Arrange
		var mocker = CreateMocker();
		var sut = mocker.CreateInstance<SevenZipService>();

		// Act
		// Assert
		Assert.That(async () => await sut.ExtractEntriesFromArchive([], "archive.7z", "destination", true, null,
			CancellationToken.None), Throws.ArgumentException.With.Property("ParamName").EqualTo("entryPathsInArchive"));
		mocker.VerifyAll();
		mocker.GetMock<IProcessRunner>().VerifyNoOtherCalls();
	}

	[TestCase("")]
	[TestCase("   ")]
	[TestCase("*")]
	[TestCase("Folder*")]
	[TestCase("Folder?")]
	[TestCase("-spd")]
	[TestCase("@listfile")]
	[TestCase("bad\"quote")]
	[TestCase("/rooted")]
	public void ExtractEntriesFromArchive_NonLiteralEntry_RejectsBeforeListingOrExtraction(string entryPath)
	{
		// Arrange
		var mocker = CreateMocker();
		var sut = mocker.CreateInstance<SevenZipService>();

		// Act
		// Assert
		Assert.That(async () => await sut.ExtractEntriesFromArchive([entryPath], "archive.7z", "destination", true, null,
			CancellationToken.None), Throws.ArgumentException.With.Property("ParamName").EqualTo("entryPathsInArchive"));
		mocker.VerifyAll();
		mocker.GetMock<IProcessRunner>().VerifyNoOtherCalls();
	}

	[Test]
	public async Task ExtractArchive_ProgressFrames_ReportsIncreasingFractionsAndOneOnlyAfterSuccess()
	{
		// Arrange
		var mocker = CreateMocker();
		var runner = mocker.GetMock<IProcessRunner>();
		SetupListing(runner, "l -slt \"archive.7z\"  -sccUTF-8", 1024);
		var reported = new List<double>();
		var reportedBeforeExit = 0;
		// The output 7-Zip redraws with carriage returns, split into lines as the process runner delivers them.
		SetupExtraction(runner, $"x \"archive.7z\" -o\"destination\" {ExtractSwitches}", output =>
		{
			foreach (var line in new[]
			         {
				         "7-Zip 26.06 (x64) : Copyright (c) 1999-2026 Igor Pavlov : 2026-05-01", "", "  0M Scan", "         ",
				         "  0%", "    ", " 12% 3 - Data\\50% done.esp", "    ", " 12%", "  7%", "100%", "101%", "Everything is Ok",
				         "Kernel  Time =     0.015 =   40%", null,
			         })
			{
				output(line);
			}

			reportedBeforeExit = reported.Count;
		});
		mocker.GetMock<IDiskSpaceChecker>().Setup(x => x.CheckAvailableDiskSpace("destination", 1024));
		var sut = mocker.CreateInstance<SevenZipService>();

		// Act
		await sut.ExtractArchive("archive.7z", "destination", reported.Add, CancellationToken.None);

		// Assert
		using (Assert.EnterMultipleScope())
		{
			Assert.That(reported, Is.EqualTo(new[] { 0, 0.12, 1 }));
			Assert.That(reportedBeforeExit, Is.EqualTo(2));
		}
	}

	[Test]
	public void ExtractArchive_SevenZipFails_PropagatesFailureWithoutReportingCompletion()
	{
		// Arrange
		var mocker = CreateMocker();
		var runner = mocker.GetMock<IProcessRunner>();
		SetupListing(runner, "l -slt \"archive.7z\"  -sccUTF-8", 1024);
		runner.Setup(x => x.StartProcessAndAssertSuccess(
				It.Is<ProcessStartInfo>(info => info.Arguments.StartsWith("x ", StringComparison.Ordinal)),
				true, CancellationToken.None, It.IsAny<Action<string?>?>()))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?>((_, _, _, output) => output!(" 40%"))
			.ThrowsAsync(new InvalidOperationException("Process 7z.exe exited with code 2"));
		mocker.GetMock<IDiskSpaceChecker>().Setup(x => x.CheckAvailableDiskSpace("destination", 1024));
		var sut = mocker.CreateInstance<SevenZipService>();
		var reported = new List<double>();

		// Act
		// Assert
		Assert.That(async () => await sut.ExtractArchive("archive.7z", "destination", reported.Add, CancellationToken.None),
			Throws.InvalidOperationException.With.Message.EqualTo("Process 7z.exe exited with code 2"));
		Assert.That(reported, Is.EqualTo(new[] { 0.4 }));
	}

	[Test]
	public void ExtractArchive_Cancelled_PropagatesCancellationAndIgnoresLateFrames()
	{
		// Arrange
		using var cancellation = new CancellationTokenSource();
		var mocker = CreateMocker();
		var runner = mocker.GetMock<IProcessRunner>();
		runner.Setup(x => x.StartProcessAndAssertSuccess(
				It.Is<ProcessStartInfo>(info => info.Arguments.StartsWith("l ", StringComparison.Ordinal)),
				true, cancellation.Token, It.IsAny<Action<string?>?>()))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?>((_, _, _, output) => WriteListing(output!, 1024))
			.Returns(Task.CompletedTask);
		Action<string?>? extractionOutput = null;
		runner.Setup(x => x.StartProcessAndAssertSuccess(
				It.Is<ProcessStartInfo>(info => info.Arguments.StartsWith("x ", StringComparison.Ordinal)),
				true, cancellation.Token, It.IsAny<Action<string?>?>()))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?>((_, _, _, output) =>
			{
				extractionOutput = output;
				output!(" 30%");
				cancellation.Cancel();
			})
			.ThrowsAsync(new OperationCanceledException(cancellation.Token));
		mocker.GetMock<IDiskSpaceChecker>().Setup(x => x.CheckAvailableDiskSpace("destination", 1024));
		var sut = mocker.CreateInstance<SevenZipService>();
		var reported = new List<double>();

		// Act
		Assert.That(async () => await sut.ExtractArchive("archive.7z", "destination", reported.Add, cancellation.Token),
			Throws.InstanceOf<OperationCanceledException>());
		extractionOutput!(" 60%");

		// Assert
		Assert.That(reported, Is.EqualTo(new[] { 0.3 }));
	}

	[Test]
	public void ExtractArchive_ListingFails_PropagatesFailureBeforeExtraction()
	{
		// Arrange
		var mocker = CreateMocker();
		mocker.GetMock<IProcessRunner>()
			.Setup(x => x.StartProcessAndAssertSuccess(
				It.Is<ProcessStartInfo>(info => info.FileName.EndsWith("7z.exe", StringComparison.Ordinal)),
				true,
				CancellationToken.None,
				It.IsAny<Action<string?>?>()))
			.ThrowsAsync(new InvalidOperationException("listing failed"));
		var sut = mocker.CreateInstance<SevenZipService>();

		// Act
		// Assert
		Assert.That(async () => await sut.ExtractArchive("archive.7z", "destination", null, CancellationToken.None),
			Throws.InvalidOperationException.With.Message.EqualTo("listing failed"));
	}

	[TestCase(true)]
	[TestCase(false)]
	public async Task ContainsEntry_ListingOfRequestedEntry_ReturnsWhetherEntryWasListed(bool isListed)
	{
		// Arrange
		var mocker = CreateMocker();
		mocker.GetMock<IProcessRunner>()
			.Setup(x => x.StartProcessAndAssertSuccess(
				It.Is<ProcessStartInfo>(info => info.FileName.EndsWith("7z.exe", StringComparison.Ordinal) &&
					info.Arguments == "l -slt -spd \"archive.7z\" \"FOMOD/ModuleConfig.xml\" -sccUTF-8"),
				true,
				CancellationToken.None,
				It.IsAny<Action<string?>?>()))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?>((_, _, _, output) =>
			{
				output!("----------");
				if (isListed)
				{
					output("Path = fomod\\ModuleConfig.xml");
					output("Size = 4");
					output("Folder = -");
					output("Symbolic Link = ");
					output("Hard Link = ");
					output("");
				}
			})
			.Returns(Task.CompletedTask);
		var sut = mocker.CreateInstance<SevenZipService>();

		// Act
		var result = await sut.ContainsEntry("archive.7z", "FOMOD/ModuleConfig.xml", CancellationToken.None);

		// Assert
		Assert.That(result, Is.EqualTo(isListed));
	}

	[Test]
	public async Task ListArchiveEntries_Real7zAttributes_ReportsDirectoriesAndFiles()
	{
		var entries = await ListEntriesFromListing(
			"----------",
			"Path = Previews",
			"Size = 0",
			"Packed Size = 0",
			"Attributes = D",
			"",
			"Path = Previews\\Alpha.png",
			"Size = 46873",
			"Packed Size = 46873",
			"Attributes = A",
			"");

		Assert.Multiple(() =>
		{
			Assert.That(entries, Has.Count.EqualTo(2));
			Assert.That(entries[0], Is.EqualTo(new ArchiveEntry("Previews", 0, true, false)));
			Assert.That(entries[1], Is.EqualTo(new ArchiveEntry("Previews\\Alpha.png", 46873, false, false)));
		});
	}

	[Test]
	public async Task ListArchiveEntries_RealZipAttributes_ReportsDirectoryAndPosixOrReparseLinks()
	{
		var entries = await ListEntriesFromListing(
			"----------",
			"Path = folder\\",
			"Folder = +",
			"Size = 0",
			"Attributes = DvPUM 41A40000",
			"",
			"Path = folder\\link.png",
			"Folder = -",
			"Size = 8",
			"Attributes =  lrwxrwxrwx",
			"",
			"Path = folder\\reparse.png",
			"Folder = -",
			"Size = 4",
			"Attributes = L",
			"");

		Assert.Multiple(() =>
		{
			Assert.That(entries, Has.Count.EqualTo(3));
			Assert.That(entries[0].IsDirectory, Is.True);
			Assert.That(entries[1].IsDirectory, Is.False);
			Assert.That(entries[1].IsLink, Is.True);
			Assert.That(entries[2].IsLink, Is.True);
		});
	}

	[Test]
	public async Task ListArchiveEntries_RealTarModes_ReportsDirectoryAndPosixLinkWithoutLinkFields()
	{
		var entries = await ListEntriesFromListing(
			"----------",
			"Path = folder",
			"Folder = +",
			"Size = 0",
			"Mode = drwxr-xr-x",
			"",
			"Path = folder\\mode-link.png",
			"Folder = -",
			"Size = 8",
			"Mode = lrwxr-xr-x",
			"Symbolic Link = ",
			"Hard Link = ",
			"");

		Assert.Multiple(() =>
		{
			Assert.That(entries[0].IsDirectory, Is.True);
			Assert.That(entries[1].IsDirectory, Is.False);
			Assert.That(entries[1].IsLink, Is.True);
		});
	}

	[Test]
	public async Task ListArchiveEntries_FolderAndLinkFields_ReportsMetadata()
	{
		// Arrange
		var mocker = CreateMocker();
		mocker.GetMock<IProcessRunner>()
			.Setup(x => x.StartProcessAndAssertSuccess(
				It.Is<ProcessStartInfo>(info => info.FileName.EndsWith("7z.exe", StringComparison.Ordinal) &&
					info.Arguments == "l -slt \"archive.7z\"  -sccUTF-8"),
				true,
				CancellationToken.None,
				It.IsAny<Action<string?>?>()))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?>((_, _, _, output) =>
			{
				output!("----------");
				output("Path = folder");
				output("Size = 0");
				output("Folder = +");
				output("Symbolic Link = ");
				output("Hard Link = ");
				output("");
				output("Path = folder\\file.txt");
				output("Size = 2");
				output("Folder = -");
				output("Symbolic Link = ");
				output("Hard Link = ");
				output("");
				output("Path = folder\\symbolic.png");
				output("Size = 8");
				output("Folder = -");
				output("Symbolic Link = file.txt");
				output("Hard Link = ");
				output("");
				output("Path = folder\\hard.png");
				output("Size = 4");
				output("Folder = -");
				output("Symbolic Link = ");
				output("Hard Link = file.txt");
			})
			.Returns(Task.CompletedTask);
		var sut = mocker.CreateInstance<SevenZipService>();
		var entries = new List<ArchiveEntry>();

		// Act
		await foreach (var entry in sut.ListArchiveEntries("archive.7z", CancellationToken.None))
		{
			entries.Add(entry);
		}

		// Assert
		mocker.VerifyAll();
		Assert.Multiple(() =>
		{
			Assert.That(entries, Has.Count.EqualTo(4));
			Assert.That(entries[0], Is.EqualTo(new ArchiveEntry("folder", 0, true, false)));
			Assert.That(entries[1], Is.EqualTo(new ArchiveEntry("folder\\file.txt", 2, false, false)));
			Assert.That(entries[2], Is.EqualTo(new ArchiveEntry("folder\\symbolic.png", 8, false, true)));
			Assert.That(entries[3], Is.EqualTo(new ArchiveEntry("folder\\hard.png", 4, false, true)));
		});
	}

	private static async Task<IReadOnlyList<ArchiveEntry>> ListEntriesFromListing(params string[] lines)
	{
		var mocker = CreateMocker();
		mocker.GetMock<IProcessRunner>()
			.Setup(x => x.StartProcessAndAssertSuccess(
				It.Is<ProcessStartInfo>(info => info.FileName.EndsWith("7z.exe", StringComparison.Ordinal) &&
					info.Arguments == "l -slt \"archive.7z\"  -sccUTF-8"),
				true,
				CancellationToken.None,
				It.IsAny<Action<string?>?>()))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?>((_, _, _, output) =>
			{
				foreach (var line in lines)
				{
					output!(line);
				}
			})
			.Returns(Task.CompletedTask);
		var sut = mocker.CreateInstance<SevenZipService>();
		var entries = new List<ArchiveEntry>();
		await foreach (var entry in sut.ListArchiveEntries("archive.7z", CancellationToken.None))
		{
			entries.Add(entry);
		}

		mocker.VerifyAll();
		return entries;
	}

	private static AutoMocker CreateMocker()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<ILaunchersRootDirectoryManager>().SetupGet(x => x.Directory).Returns(@"C:\Launcher");
		mocker.Use<ILogger<SevenZipService>>(NullLogger<SevenZipService>.Instance);
		return mocker;
	}

	private static void SetupExtraction(Mock<IProcessRunner> runner, string expectedArguments,
		Action<Action<string?>>? writeOutput = null) =>
		runner.Setup(x => x.StartProcessAndAssertSuccess(
				It.Is<ProcessStartInfo>(info => info.FileName == @"C:\Launcher\Tools\7-Zip\7z.exe" &&
					info.CreateNoWindow && !info.UseShellExecute && info.Arguments == expectedArguments),
				true,
				CancellationToken.None,
				It.IsAny<Action<string?>?>()))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?>((_, _, _, output) => writeOutput?.Invoke(output!))
			.Returns(Task.CompletedTask);

	private static void WriteListing(Action<string?> output, long extractedSize)
	{
		output("----------");
		if (extractedSize > 0)
		{
			output("Path = payload.bin");
			output($"Size = {extractedSize}");
			output("Folder = -");
			output("Symbolic Link = ");
			output("Hard Link = ");
			output("");
		}
	}

	private static void SetupListing(Mock<IProcessRunner> runner, string expectedArguments, long extractedSize)
	{
		runner.Setup(x => x.StartProcessAndAssertSuccess(
			It.Is<ProcessStartInfo>(info => info.FileName.EndsWith("7z.exe", StringComparison.Ordinal) &&
				info.Arguments == expectedArguments),
			true,
			CancellationToken.None,
			It.IsAny<Action<string?>?>()))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?>((_, _, _, output) =>
				WriteListing(output!, extractedSize))
			.Returns(Task.CompletedTask);
	}
}
