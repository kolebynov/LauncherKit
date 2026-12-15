using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;

namespace LauncherKit.LogsCollector.Core;

/// <summary>Builds the text of <see cref="EntryName"/>; a section the probe cannot read is shown as unavailable.</summary>
internal static class SystemInfoReport
{
	public const string EntryName = "system-info.txt";

	private const string Unavailable = "Unavailable";

	public static string Create(ISystemInfoProbe probe, ILogger logger, CancellationToken cancellationToken)
	{
		var builder = new StringBuilder(1024);
		AppendSection(builder, "Operating system", probe.GetOperatingSystem, (b, os) =>
		{
			AppendLine(b, $"Version: {os.Description}");
			AppendLine(b, $"Architecture: {FormatArchitecture(os.Architecture)}");
		}, logger, cancellationToken);
		AppendSection(builder, "CPU", probe.GetCpu, (b, cpu) =>
		{
			AppendLine(b, $"Model: {cpu.Model}");
			AppendLine(b, $"Logical processors: {cpu.LogicalProcessors}");
		}, logger, cancellationToken);
		AppendSection(builder, "GPU", probe.GetGpus, (b, gpus) =>
		{
			if (gpus.Count == 0)
				AppendLine(b, "None");

			foreach (var gpu in gpus)
			{
				AppendLine(b, gpu.IsSoftware
					? $"{gpu.Description} (software adapter)"
					: $"{gpu.Description}, dedicated video memory {gpu.DedicatedVideoMemory} bytes");
			}
		}, logger, cancellationToken);
		AppendSection(builder, "Memory", probe.GetMemory, (b, memory) =>
		{
			AppendLine(b, $"Physical total: {memory.PhysicalTotal} bytes");
			AppendLine(b, $"Physical available: {memory.PhysicalAvailable} bytes");
			AppendLine(b, $"Virtual (commit) used: {memory.CommitUsed} bytes");
			AppendLine(b, $"Virtual (commit) limit: {memory.CommitLimit} bytes");
		}, logger, cancellationToken);
		AppendSection(builder, "Page files", probe.GetPageFiles, (b, pageFiles) =>
		{
			if (pageFiles.Count == 0)
				AppendLine(b, "None");

			foreach (var pageFile in pageFiles)
			{
				AppendLine(b, $"{pageFile.Volume} size {pageFile.Size} bytes, in use {pageFile.InUse} bytes, peak {pageFile.Peak} bytes");
			}
		}, logger, cancellationToken);
		AppendSection(builder, "Drives", probe.GetDriveNames, (b, drives) =>
		{
			foreach (var drive in drives)
			{
				cancellationToken.ThrowIfCancellationRequested();
				AppendLine(b, $"{drive}: {GetDriveText(probe, drive, logger)}");
			}
		}, logger, cancellationToken);

		return builder.ToString();
	}

	private static string GetDriveText(ISystemInfoProbe probe, string drive, ILogger logger)
	{
		try
		{
			return probe.GetDriveSpace(drive) is { } space
				? $"total {space.TotalSize} bytes, available to user {space.AvailableFreeSpace} bytes"
				: "Not ready";
		}
		catch (Exception e)
		{
			logger.LogWarning(e, "Failed to read space of drive {Drive}", drive);
			return Unavailable;
		}
	}

	private static void AppendSection<T>(StringBuilder builder, string title, Func<T> read, Action<StringBuilder, T> append,
		ILogger logger, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		builder.AppendLine(title);
		T value;
		try
		{
			value = read();
		}
		catch (Exception e)
		{
			// Best effort diagnostics: any failure of one probe (Win32, COM, I/O, missing API) must not lose the rest.
			logger.LogWarning(e, "Failed to read system information section {Section}", title);
			AppendLine(builder, Unavailable);
			builder.AppendLine();
			return;
		}

		append(builder, value);
		builder.AppendLine();
	}

	private static string FormatArchitecture(Architecture architecture) => architecture switch
	{
		Architecture.X86 => "x86",
		Architecture.X64 => "x64",
		Architecture.Arm => "Arm",
		Architecture.Arm64 => "Arm64",
		_ => ((int)architecture).ToString(CultureInfo.InvariantCulture),
	};

	private static void AppendLine(StringBuilder builder, string line) =>
		builder.Append("  ").AppendLine(line);
}
