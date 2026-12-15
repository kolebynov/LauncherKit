using System.Runtime.InteropServices;

namespace LauncherKit.LogsCollector.Core;

/// <summary>
/// Reads the hardware and operating system facts written to the logs archive's <c>system-info.txt</c>.
/// Each method reads one section and throws when it cannot be read; the report then shows that section as unavailable.
/// </summary>
public interface ISystemInfoProbe
{
	OperatingSystemInfo GetOperatingSystem();

	CpuInfo GetCpu();

	/// <summary>Graphics adapters exposed by DXGI, including software adapters.</summary>
	IReadOnlyList<GpuInfo> GetGpus();

	MemoryInfo GetMemory();

	/// <summary>Paging files in use; empty when the system has none.</summary>
	IReadOnlyList<PageFileInfo> GetPageFiles();

	/// <summary>Root names of local fixed and removable lettered drives (e.g. <c>C:\</c>); network drives are excluded.</summary>
	IReadOnlyList<string> GetDriveNames();

	/// <summary>Space of one drive from <see cref="GetDriveNames"/>, or <c>null</c> when the drive is not ready.</summary>
	DriveSpaceInfo? GetDriveSpace(string driveName);
}

public sealed record OperatingSystemInfo(string Description, Architecture Architecture);

/// <summary>The processor model and the number of active logical processors in the system.</summary>
public sealed record CpuInfo(string Model, int LogicalProcessors);

public sealed record GpuInfo(string Description, ulong DedicatedVideoMemory, bool IsSoftware);

/// <summary>Physical memory and system-wide commit (virtual memory) in bytes.</summary>
public sealed record MemoryInfo(ulong PhysicalTotal, ulong PhysicalAvailable, ulong CommitUsed, ulong CommitLimit);

/// <summary>A paging file's volume (e.g. <c>C:</c>, never the full path), allocated size, current use and peak use in bytes.</summary>
public sealed record PageFileInfo(string Volume, ulong Size, ulong InUse, ulong Peak);

/// <summary>Drive size and free space in bytes as available to the current user (both limited by disk quotas).</summary>
public sealed record DriveSpaceInfo(ulong TotalSize, ulong AvailableFreeSpace);
