﻿using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using LauncherKit.Core.Extensions;
using LauncherKit.Core.Models;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Core.Utils;
using LauncherKit.Infrastructure;
using Microsoft.Extensions.Logging;

namespace LauncherKit.Core.Services;

public sealed class SevenZipService : ISevenZipService
{
	private const string WindowsAttributeCharacters = "RHS8DAdNTsLCOIEVvX.PUMB";
	private const string PosixPermissionCharacters = "rwxstST-";

	private static readonly SearchValues<char> InvalidSelectorCharacters = SearchValues.Create("*?\"");

	private readonly IProcessRunner _processRunner;
	private readonly IDiskSpaceChecker _diskSpaceChecker;
	private readonly ILogger<SevenZipService> _logger;
	private readonly string _sevenZipPath;

	public SevenZipService(IProcessRunner processRunner, ILaunchersRootDirectoryManager launchersRootDirectoryManager,
		IDiskSpaceChecker diskSpaceChecker, ILogger<SevenZipService> logger)
	{
		_processRunner = processRunner;
		_diskSpaceChecker = diskSpaceChecker;
		_logger = logger;
		_sevenZipPath = launchersRootDirectoryManager.SevenZipExePath;
	}

	public async Task ExtractArchive(string archivePath, string destinationDirectory, Action<double>? progress,
		CancellationToken cancellationToken)
	{
		ArgumentException.ThrowIfNullOrEmpty(archivePath);
		ArgumentException.ThrowIfNullOrEmpty(destinationDirectory);

		await CheckAvailableDiskSpace(archivePath, destinationDirectory, null, cancellationToken);
		await ExecuteExtractSevenZip($"x \"{archivePath}\" -o\"{destinationDirectory}\"", progress, cancellationToken);
	}

	public async Task ExtractArchiveExcept(string archivePath, string destinationDirectory, string excludedEntryPath,
		Action<double>? progress, CancellationToken cancellationToken)
	{
		ArgumentException.ThrowIfNullOrEmpty(archivePath);
		ArgumentException.ThrowIfNullOrEmpty(destinationDirectory);
		ArgumentException.ThrowIfNullOrEmpty(excludedEntryPath);

		// The excluded entry is at most one file, so checking space for the whole archive is close enough.
		await CheckAvailableDiskSpace(archivePath, destinationDirectory, null, cancellationToken);
		await ExecuteExtractSevenZip($"x \"{archivePath}\" -o\"{destinationDirectory}\" \"-x!{excludedEntryPath}\"",
			progress, cancellationToken);
	}

	public async Task ExtractEntriesFromArchive(IEnumerable<string> entryPathsInArchive, string archivePath,
		string destinationDirectory, bool preserveFullPath, Action<double>? progress, CancellationToken cancellationToken)
	{
		ArgumentException.ThrowIfNullOrEmpty(archivePath);
		ArgumentException.ThrowIfNullOrEmpty(destinationDirectory);

		var entries = entryPathsInArchive.ToArray();
		if (entries.Length == 0 || entries.Any(entry => !IsLiteralEntryPath(entry)))
		{
			throw new ArgumentException("Archive entry paths must be nonblank literal paths", nameof(entryPathsInArchive));
		}

		var pathsInArchive = string.Join(' ', entries.Select(x => $"\"{x}\""));
		await CheckAvailableDiskSpace(archivePath, destinationDirectory, pathsInArchive, cancellationToken);
		var command = preserveFullPath ? 'x' : 'e';

		await ExecuteExtractSevenZip($"{command} \"{archivePath}\" -o\"{destinationDirectory}\" -spd {pathsInArchive}",
			progress, cancellationToken);
	}

	public async Task<bool> ContainsEntry(string archivePath, string entryPathInArchive, CancellationToken cancellationToken)
	{
		ArgumentException.ThrowIfNullOrEmpty(archivePath);
		ArgumentException.ThrowIfNullOrEmpty(entryPathInArchive);

		return await ListArchiveContent(archivePath, $"\"{entryPathInArchive}\"", cancellationToken)
			.AnyAsync(cancellationToken);
	}

	public IAsyncEnumerable<ArchiveEntry> ListArchiveEntries(string archivePath, CancellationToken cancellationToken)
	{
		ArgumentException.ThrowIfNullOrEmpty(archivePath);

		return ListArchiveContent(archivePath, null, cancellationToken);
	}

	/// <summary>
	/// Runs an extraction with the console 7-Zip, which redraws its progress on standard output (<c>-bsp1</c>) as frames
	/// starting with a left-padded percentage. Each frame with a higher percentage below 100 is reported as a fraction;
	/// 1 is reported only after 7-Zip exits successfully. Other output is logged. Frames 7-Zip still delivers after
	/// cancellation are not reported; the process runner completes only after 7-Zip has exited and its output is drained,
	/// and fails the extraction with any exception the progress callback throws.
	/// </summary>
	private async Task ExecuteExtractSevenZip(string arguments, Action<double>? progress, CancellationToken cancellationToken)
	{
		var lastPercent = -1;
		await ExecuteSevenZip(
			$"{arguments} -y -bb0 -bt -bsp1 -bso1 -bse2",
			line =>
			{
				if (cancellationToken.IsCancellationRequested || string.IsNullOrWhiteSpace(line))
				{
					return;
				}

				if (!TryParseProgressPercent(line, out var percent))
				{
					_logger.LogInformation("[7-Zip] {Output}", line);
					return;
				}

				if (percent > lastPercent && percent < 100)
				{
					lastPercent = percent;
					progress?.Invoke(percent / 100d);
				}
			},
			cancellationToken);

		progress?.Invoke(1);
	}

	/// <summary>Parses a progress frame: optional spaces, then a 0-100 integer followed by <c>%</c>.</summary>
	private static bool TryParseProgressPercent(string line, out int percent)
	{
		var span = line.AsSpan().TrimStart(' ');
		var percentIndex = span.IndexOf('%');
		percent = 0;
		return percentIndex is > 0 and <= 3 &&
			int.TryParse(span[..percentIndex], NumberStyles.None, CultureInfo.InvariantCulture, out percent) &&
			percent <= 100 &&
			(span.Length == percentIndex + 1 || span[percentIndex + 1] == ' ');
	}

	private async Task CheckAvailableDiskSpace(string archivePath, string destinationDirectory, string? pathsInArchive,
		CancellationToken cancellationToken)
	{
		var extractedSize = await ListArchiveContent(archivePath, pathsInArchive, cancellationToken)
			.Select(x => x.Size)
			.SumAsync(cancellationToken);
		_diskSpaceChecker.CheckAvailableDiskSpace(destinationDirectory, extractedSize);
	}

	private IAsyncEnumerable<ArchiveEntry> ListArchiveContent(
		string archivePath, string? pathsInArchive, CancellationToken cancellationToken)
	{
		var channel = Channel.CreateUnbounded<ArchiveEntry>(new UnboundedChannelOptions
		{
			SingleReader = true,
			SingleWriter = true,
		});

		var isListingContents = false;
		string? entryPath = null;
		long entrySize = 0;
		var isDirectory = false;
		var isLink = false;

		void FlushEntry()
		{
			if (entryPath is null)
			{
				return;
			}

			channel.Writer.TryWrite(new ArchiveEntry(entryPath, entrySize, isDirectory, isLink));
			entryPath = null;
			entrySize = 0;
			isDirectory = false;
			isLink = false;
		}

		var selectorSwitch = pathsInArchive is null ? "" : "-spd ";
		_ = ExecuteSevenZip(
			$"l -slt {selectorSwitch}\"{archivePath}\" {pathsInArchive}",
			line =>
			{
				if (line == null)
				{
					return;
				}

				if (!isListingContents)
				{
					if (line.StartsWith("----------", StringComparison.Ordinal))
					{
						isListingContents = true;
					}

					return;
				}

				if (line.Length == 0)
				{
					FlushEntry();
					return;
				}

				if (line.StartsWith("Path = ", StringComparison.Ordinal))
				{
					FlushEntry();
					entryPath = line["Path = ".Length..];
				}
				else if (line.StartsWith("Size = ", StringComparison.Ordinal))
				{
					if (long.TryParse(line.AsSpan("Size = ".Length), NumberStyles.None, CultureInfo.InvariantCulture,
							out var size))
					{
						entrySize = size;
					}
				}
				else if (line.StartsWith("Folder = ", StringComparison.Ordinal))
				{
					isDirectory |= string.Equals(line["Folder = ".Length..].Trim(), "+", StringComparison.Ordinal);
				}
				else if (line.StartsWith("Attributes = ", StringComparison.Ordinal))
				{
					ApplyAttributes(line["Attributes = ".Length..], ref isDirectory, ref isLink);
				}
				else if (line.StartsWith("Mode = ", StringComparison.Ordinal))
				{
					ApplyMetadataToken(line["Mode = ".Length..].Trim(), ref isDirectory, ref isLink);
				}
				else if ((line.StartsWith("Symbolic Link = ", StringComparison.Ordinal) ||
					line.StartsWith("Hard Link = ", StringComparison.Ordinal)) &&
					!string.IsNullOrWhiteSpace(line[(line.AsSpan().IndexOf('=') + 1)..]))
				{
					isLink = true;
				}
			},
			cancellationToken)
			.ContinueWith(t =>
			{
				FlushEntry();
				channel.Writer.TryComplete(t.Exception?.GetBaseException());
			}, cancellationToken, TaskContinuationOptions.None, TaskScheduler.Current);

		return channel.Reader.ReadAllAsync(cancellationToken);
	}

	private static void ApplyAttributes(string value, ref bool isDirectory, ref bool isLink)
	{
		foreach (var token in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
		{
			ApplyMetadataToken(token, ref isDirectory, ref isLink);
		}
	}

	private static void ApplyMetadataToken(string token, ref bool isDirectory, ref bool isLink)
	{
		if (token.Length >= 10 && IsPosixModeToken(token))
		{
			isDirectory |= token[0] == 'd';
			isLink |= token[0] == 'l';
			return;
		}

		if (token.Length > 0 && token.All(character => WindowsAttributeCharacters.AsSpan().Contains(character)))
		{
			isDirectory |= token.AsSpan().Contains('D');
			isLink |= token.AsSpan().Contains('L');
		}
	}

	private static bool IsPosixModeToken(string token)
	{
		if (token.Length != 10 ||
			token[0] is not ('d' or '-' or 'l' or 'b' or 'c' or 'p' or 's' or 'D'))
		{
			return false;
		}

		for (var index = 1; index < token.Length; index++)
		{
			if (!PosixPermissionCharacters.AsSpan().Contains(token[index]))
			{
				return false;
			}
		}

		return true;
	}

	private static bool IsLiteralEntryPath(string entry)
	{
		if (string.IsNullOrWhiteSpace(entry) || entry[0] is '-' or '@' or '"' or '/' or '\\' ||
			entry.AsSpan().IndexOfAny(InvalidSelectorCharacters) >= 0)
		{
			return false;
		}

		foreach (var character in entry)
		{
			if (char.IsControl(character))
			{
				return false;
			}
		}

		return true;
	}

	private Task ExecuteSevenZip(string arguments, Action<string?> processOutput, CancellationToken cancellationToken)
	{
		var processStartInfo = new ProcessStartInfo(_sevenZipPath, $"{arguments} -sccUTF-8")
		{
			CreateNoWindow = true,
			WorkingDirectory = Path.GetDirectoryName(_sevenZipPath),
		};

		return _processRunner.StartProcessAndAssertSuccess(processStartInfo, true, cancellationToken, processOutput);
	}
}