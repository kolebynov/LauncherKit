using System.Diagnostics;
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
		SetupListing(runner, "l \"archive.7z\"  -sccUTF-8", 1024);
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
		SetupListing(runner, "l \"archive.7z\"  -sccUTF-8", 1024);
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
		SetupListing(runner, "l \"archive.7z\" \"FOMOD/ModuleConfig.xml\" -sccUTF-8", 1024);
		SetupExtraction(runner,
			$"{expectedCommand} \"archive.7z\" -o\"destination\" \"FOMOD/ModuleConfig.xml\" {ExtractSwitches}");
		mocker.GetMock<IDiskSpaceChecker>().Setup(x => x.CheckAvailableDiskSpace("destination", 1024));
		var sut = mocker.CreateInstance<SevenZipService>();

		// Act
		await sut.ExtractEntriesFromArchive(["FOMOD/ModuleConfig.xml"], "archive.7z", "destination", preserveFullPath, null,
			CancellationToken.None);

		// Assert
		mocker.VerifyAll();
	}

	[Test]
	public async Task ExtractArchive_ProgressFrames_ReportsIncreasingFractionsAndOneOnlyAfterSuccess()
	{
		// Arrange
		var mocker = CreateMocker();
		var runner = mocker.GetMock<IProcessRunner>();
		SetupListing(runner, "l \"archive.7z\"  -sccUTF-8", 1024);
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
		SetupListing(runner, "l \"archive.7z\"  -sccUTF-8", 1024);
		runner.Setup(x => x.StartProcessAndAssertSuccess(
				It.Is<ProcessStartInfo>(info => info.Arguments.StartsWith("x ", StringComparison.Ordinal)),
				true, CancellationToken.None, It.IsAny<Action<string?>?>(), It.IsAny<Action<ProcessIdentity>?>()))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?, Action<ProcessIdentity>?>((_, _, _, output, _) => output!(" 40%"))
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
				true, cancellation.Token, It.IsAny<Action<string?>?>(), It.IsAny<Action<ProcessIdentity>?>()))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?, Action<ProcessIdentity>?>((_, _, _, output, _) => WriteListing(output!, 1024))
			.Returns(Task.CompletedTask);
		Action<string?>? extractionOutput = null;
		runner.Setup(x => x.StartProcessAndAssertSuccess(
				It.Is<ProcessStartInfo>(info => info.Arguments.StartsWith("x ", StringComparison.Ordinal)),
				true, cancellation.Token, It.IsAny<Action<string?>?>(), It.IsAny<Action<ProcessIdentity>?>()))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?, Action<ProcessIdentity>?>((_, _, _, output, _) =>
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
				It.IsAny<Action<string?>?>(), It.IsAny<Action<ProcessIdentity>?>()))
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
					info.Arguments == "l \"archive.7z\" \"FOMOD/ModuleConfig.xml\" -sccUTF-8"),
				true,
				CancellationToken.None,
				It.IsAny<Action<string?>?>(), It.IsAny<Action<ProcessIdentity>?>()))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?, Action<ProcessIdentity>?>((_, _, _, output, _) =>
			{
				output!("------------------- ----- ------------ ------------  ------------------------");
				if (isListed)
				{
					output("2026-09-26 16:00:36 ....A            4            8  fomod\\ModuleConfig.xml");
				}

				output("------------------- ----- ------------ ------------  ------------------------");
			})
			.Returns(Task.CompletedTask);
		var sut = mocker.CreateInstance<SevenZipService>();

		// Act
		var result = await sut.ContainsEntry("archive.7z", "FOMOD/ModuleConfig.xml", CancellationToken.None);

		// Assert
		Assert.That(result, Is.EqualTo(isListed));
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
				It.IsAny<Action<string?>?>(), It.IsAny<Action<ProcessIdentity>?>()))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?, Action<ProcessIdentity>?>((_, _, _, output, _) => writeOutput?.Invoke(output!))
			.Returns(Task.CompletedTask);

	private static void WriteListing(Action<string?> output, long extractedSize)
	{
		output("------------------- ----- ------------ ------------  ------------------------");
		if (extractedSize > 0)
		{
			output($"2026-09-26 16:00:36 ....A {extractedSize,12} {extractedSize,12}  payload.bin");
		}

		output("------------------- ----- ------------ ------------  ------------------------");
	}

	private static void SetupListing(Mock<IProcessRunner> runner, string expectedArguments, long extractedSize)
	{
		runner.Setup(x => x.StartProcessAndAssertSuccess(
			It.Is<ProcessStartInfo>(info => info.FileName.EndsWith("7z.exe", StringComparison.Ordinal) &&
				info.Arguments == expectedArguments),
			true,
			CancellationToken.None,
			It.IsAny<Action<string?>?>(), It.IsAny<Action<ProcessIdentity>?>()))
			.Callback<ProcessStartInfo, bool, CancellationToken, Action<string?>?, Action<ProcessIdentity>?>((_, _, _, output, _) =>
				WriteListing(output!, extractedSize))
			.Returns(Task.CompletedTask);
	}
}
