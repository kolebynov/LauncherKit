using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LauncherKit.Infrastructure;
using LauncherKit.TestSupport;

namespace LauncherKit.LogsCollector.Core.Tests;

[TestFixture]
public sealed class SystemInfoReportTests
{
	[Test]
	public async Task CollectLogs_AllProbesSucceed_ArchiveContainsReportAndLogsWithoutDuplicateReportEntry()
	{
		// Arrange
		using var temp = new TempDirectory();
		var log = temp.CreateFile("app.log", "application");
		var fakeReport = temp.CreateFile("system-info.txt", "stale");
		var mocker = CreateMocker(temp, [new LogFile(log, "app.log"), new LogFile(fakeReport, "system-info.txt")]);
		var probe = mocker.GetMock<ISystemInfoProbe>();
		probe.Setup(x => x.GetOperatingSystem()).Returns(new OperatingSystemInfo("Microsoft Windows 10.0.26100", Architecture.X64));
		probe.Setup(x => x.GetCpu()).Returns(new CpuInfo("Test CPU 9000", 16));
		probe.Setup(x => x.GetGpus()).Returns([
			new GpuInfo("Test GPU", 8589934592, false),
			new GpuInfo("Microsoft Basic Render Driver", 0, true),
		]);
		probe.Setup(x => x.GetMemory()).Returns(new MemoryInfo(34359738368, 17179869184, 20000000000, 40000000000));
		probe.Setup(x => x.GetPageFiles()).Returns([new PageFileInfo("C:", 4294967296, 1048576, 2097152)]);
		probe.Setup(x => x.GetDriveNames()).Returns([@"C:\", @"E:\"]);
		probe.Setup(x => x.GetDriveSpace(@"C:\")).Returns(new DriveSpaceInfo(1000000000000, 250000000000));
		probe.Setup(x => x.GetDriveSpace(@"E:\")).Returns((DriveSpaceInfo?)null);
		var sut = mocker.CreateInstance<LogsCollector>();
		var output = temp.Combine("output");

		// Act
		var exception = await sut.CollectLogs(output, null, CancellationToken.None);

		// Assert
		Assert.That(exception, Is.Null);
		using var archive = ZipFile.OpenRead(Path.Combine(output, "collected_logs.zip"));
		Assert.That(archive.Entries.Select(x => x.FullName),
			Is.EquivalentTo(new[] { "app.log", "system-info.txt", "logs-collector.log" }));
		Assert.That(await ReadEntry(archive, "system-info.txt"), Is.EqualTo(Lines(
			"Operating system",
			"  Version: Microsoft Windows 10.0.26100",
			"  Architecture: x64",
			"",
			"CPU",
			"  Model: Test CPU 9000",
			"  Logical processors: 16",
			"",
			"GPU",
			"  Test GPU, dedicated video memory 8589934592 bytes",
			"  Microsoft Basic Render Driver (software adapter)",
			"",
			"Memory",
			"  Physical total: 34359738368 bytes",
			"  Physical available: 17179869184 bytes",
			"  Virtual (commit) used: 20000000000 bytes",
			"  Virtual (commit) limit: 40000000000 bytes",
			"",
			"Page files",
			"  C: size 4294967296 bytes, in use 1048576 bytes, peak 2097152 bytes",
			"",
			"Drives",
			@"  C:\: total 1000000000000 bytes, available to user 250000000000 bytes",
			@"  E:\: Not ready",
			"")));
	}

	[Test]
	public async Task CollectLogs_ProbesFail_FailedSectionsUnavailableAndOthersKept()
	{
		// Arrange
		using var temp = new TempDirectory();
		var log = temp.CreateFile("app.log", "application");
		var mocker = CreateMocker(temp, [new LogFile(log, "app.log")]);
		var probe = mocker.GetMock<ISystemInfoProbe>();
		probe.Setup(x => x.GetOperatingSystem()).Throws(new InvalidOperationException("os"));
		probe.Setup(x => x.GetCpu()).Returns(new CpuInfo("Test CPU", 4));
		probe.Setup(x => x.GetGpus()).Throws(new InvalidOperationException("dxgi"));
		probe.Setup(x => x.GetMemory()).Throws(new DllNotFoundException("psapi"));
		probe.Setup(x => x.GetPageFiles()).Throws(new InvalidOperationException("page files"));
		probe.Setup(x => x.GetDriveNames()).Returns([@"C:\", @"D:\"]);
		probe.Setup(x => x.GetDriveSpace(@"C:\")).Throws(new UnauthorizedAccessException("denied"));
		probe.Setup(x => x.GetDriveSpace(@"D:\")).Returns(new DriveSpaceInfo(500, 100));
		var sut = mocker.CreateInstance<LogsCollector>();
		var output = temp.Combine("output");

		// Act
		var exception = await sut.CollectLogs(output, null, CancellationToken.None);

		// Assert
		Assert.That(exception, Is.Null);
		using var archive = ZipFile.OpenRead(Path.Combine(output, "collected_logs.zip"));
		Assert.That(await ReadEntry(archive, "app.log"), Is.EqualTo("application"));
		Assert.That(await ReadEntry(archive, "system-info.txt"), Is.EqualTo(Lines(
			"Operating system",
			"  Unavailable",
			"",
			"CPU",
			"  Model: Test CPU",
			"  Logical processors: 4",
			"",
			"GPU",
			"  Unavailable",
			"",
			"Memory",
			"  Unavailable",
			"",
			"Page files",
			"  Unavailable",
			"",
			"Drives",
			@"  C:\: Unavailable",
			@"  D:\: total 500 bytes, available to user 100 bytes",
			"")));
	}

	[Test]
	public async Task CollectLogs_NoPageFilesAndAdapters_ReportsNone()
	{
		// Arrange
		using var temp = new TempDirectory();
		var mocker = CreateMocker(temp, []);
		var probe = mocker.GetMock<ISystemInfoProbe>();
		probe.Setup(x => x.GetOperatingSystem()).Returns(new OperatingSystemInfo("Windows", Architecture.Arm64));
		probe.Setup(x => x.GetCpu()).Returns(new CpuInfo("CPU", 1));
		probe.Setup(x => x.GetGpus()).Returns([]);
		probe.Setup(x => x.GetMemory()).Returns(new MemoryInfo(1, 1, 1, 1));
		probe.Setup(x => x.GetPageFiles()).Returns([]);
		probe.Setup(x => x.GetDriveNames()).Returns([]);
		var sut = mocker.CreateInstance<LogsCollector>();
		var output = temp.Combine("output");

		// Act
		var exception = await sut.CollectLogs(output, null, CancellationToken.None);

		// Assert
		Assert.That(exception, Is.Null);
		using var archive = ZipFile.OpenRead(Path.Combine(output, "collected_logs.zip"));
		var report = await ReadEntry(archive, "system-info.txt");
		Assert.Multiple(() =>
		{
			Assert.That(report, Does.Contain(Lines("GPU", "  None", "")));
			Assert.That(report, Does.Contain(Lines("Page files", "  None", "")));
			Assert.That(report, Does.Contain("  Architecture: Arm64"));
		});
	}

	private static AutoMocker CreateMocker(TempDirectory temp, IEnumerable<LogFile> files)
	{
		var output = temp.Combine("output");
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.GetMock<IFileSystemUtils>().Setup(x => x.EnsureDirectoryExists(output, true))
			.Callback(() => Directory.CreateDirectory(output));
		mocker.Use<IEnumerable<ILogsSource>>([new FixedSource(files)]);
		mocker.Use<ILogger<LogsCollector>>(NullLogger<LogsCollector>.Instance);
		mocker.Use<TimeProvider>(TimeProvider.System);
		return mocker;
	}

	private static string Lines(params string[] lines) => string.Concat(lines.Select(x => x + Environment.NewLine));

	private static async Task<string> ReadEntry(ZipArchive archive, string name)
	{
		using var reader = new StreamReader(archive.GetEntry(name)!.Open(), Encoding.UTF8);
		return await reader.ReadToEndAsync();
	}

	private sealed class FixedSource(IEnumerable<LogFile> files) : ILogsSource
	{
		public IEnumerable<LogFile> GetFiles(string? modOrganizerDirectory, ILogger logger) => files;
	}
}
