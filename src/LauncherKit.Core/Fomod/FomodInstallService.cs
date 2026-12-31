using System.Security.Cryptography;
using FomodInstaller.Scripting.XmlScript;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using LauncherKit.Core.Choices;
using LauncherKit.Core.Exceptions;
using LauncherKit.Core.Models;
using LauncherKit.Core.Services;
using LauncherKit.Core.Services.Abstractions;
using LauncherKit.Infrastructure;

namespace LauncherKit.Core.Fomod;

public sealed class FomodInstallService : IFomodInstallService
{
	private const string ModuleConfigPath = "FOMOD/ModuleConfig.xml";
	internal const int MaxImageSelectorTotalLength = 16 * 1024;
	internal const int MaxImageBytes = 8 * 1024 * 1024;
	internal const int MaxTotalImageBytes = 32 * 1024 * 1024;

	private readonly ISevenZipService _sevenZipService;
	private readonly ITempStorageService _tempStorageService;
	private readonly ILogger<FomodInstaller> _logger;
	private readonly IFileSystemUtils _fileSystemUtils;
	private readonly IComparer<string> _pathComparer;
	private readonly string _modOrganizerDirectory;

	public FomodInstallService(IOptionsSnapshot<AppSettings> appSettings, ISevenZipService sevenZipService,
		ITempStorageService tempStorageService, ILogger<FomodInstaller> logger, IFileSystemUtils fileSystemUtils,
		IComparer<string> pathComparer, IOptions<LauncherProductOptions> product)
	{
		_sevenZipService = sevenZipService;
		_tempStorageService = tempStorageService;
		_logger = logger;
		_fileSystemUtils = fileSystemUtils;
		_pathComparer = pathComparer;
		_modOrganizerDirectory = appSettings.Value.GetModOrganizerDirectory(product.Value)!;
	}

	public Task<bool> IsFomodArchive(string archivePath, CancellationToken cancellationToken) =>
		_sevenZipService.ContainsEntry(archivePath, ModuleConfigPath, cancellationToken);

	public async Task<IFomodInstaller> CreateInstaller(string archivePath, string modName, CancellationToken cancellationToken)
	{
		_ = ModPaths.GetModDirectory(Path.Combine(_modOrganizerDirectory, "mods"), modName);
		using var tempDirectoryHandle = _tempStorageService.CreateTempDirectory();
		var tempDirectory = tempDirectoryHandle.Path;
		await _sevenZipService.ExtractEntriesFromArchive([ModuleConfigPath], archivePath,
			tempDirectory, false, null, cancellationToken);
		var moduleConfigData = await _fileSystemUtils.ReadAllText(
			Path.Combine(tempDirectory, "ModuleConfig.xml"), cancellationToken);
		var graphPackScript = new XmlScriptType().LoadScript(moduleConfigData, true);
		var images = await PrepareImages(graphPackScript, archivePath, cancellationToken);
		var choices = new FomodChoices(graphPackScript.InstallSteps, images);
		return new FomodInstaller(_sevenZipService, _tempStorageService, _logger, _fileSystemUtils, _pathComparer, graphPackScript,
			choices, archivePath, _modOrganizerDirectory, modName);
	}

	private async Task<IReadOnlyDictionary<Option, ChoiceImage>> PrepareImages(XmlScript script, string archivePath,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var optionsByPath = new Dictionary<string, List<Option>>(StringComparer.OrdinalIgnoreCase);
		foreach (var installStep in script.InstallSteps)
		{
			foreach (var optionGroup in installStep.OptionGroups)
			{
				foreach (var option in optionGroup.Options)
				{
					if (option.ImagePath is null)
					{
						continue;
					}

					if (!FomodArchivePath.TryNormalizeRelative(option.ImagePath, out var normalizedPath) ||
						!FomodArchivePath.HasImageExtension(normalizedPath))
					{
						_logger.LogWarning(
							"Ignoring FOMOD preview image for option {OptionName}: invalid image path", option.Name);
						continue;
					}

					if (!optionsByPath.TryGetValue(normalizedPath, out var options))
					{
						options = [];
						optionsByPath.Add(normalizedPath, options);
					}

					options.Add(option);
				}
			}
		}

		if (optionsByPath.Count == 0)
		{
			return EmptyImages;
		}

		var matches = optionsByPath.Keys.ToDictionary(key => key, _ => new ImageMatch(), StringComparer.OrdinalIgnoreCase);
		var links = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var nonDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		try
		{
			await foreach (var entry in _sevenZipService.ListArchiveEntries(archivePath, cancellationToken))
			{
				var normalizedEntryPath = entry.Path.Replace('\\', '/');
				if (matches.TryGetValue(normalizedEntryPath, out var match))
				{
					match.Entries.Add(entry);
				}

				if (entry.IsLink)
				{
					links.Add(normalizedEntryPath);
				}

				if (!entry.IsDirectory)
				{
					nonDirectories.Add(normalizedEntryPath);
				}

				var slashIndex = NextSlash(normalizedEntryPath, 0);
				while (slashIndex > 0)
				{
					if (matches.TryGetValue(normalizedEntryPath[..slashIndex], out var ancestorMatch))
					{
						ancestorMatch.HasDescendant = true;
					}

					slashIndex = NextSlash(normalizedEntryPath, slashIndex + 1);
				}
			}
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception exception) when (IsPreviewFailure(exception))
		{
			_logger.LogWarning(exception, "Could not list FOMOD archive for preview images");
			return EmptyImages;
		}

		var candidates = new List<(string NormalizedPath, ArchiveEntry Entry)>();
		long totalBytes = 0;
		long totalSelectorLength = 0;
		foreach (var (normalizedPath, match) in matches)
		{
			if (match.Entries.Count == 0)
			{
				LogSkippedImage(normalizedPath, "archive entry not found");
				continue;
			}

			if (match.Entries.Count > 1)
			{
				LogSkippedImage(normalizedPath, "matches more than one archive entry");
				continue;
			}

			if (match.HasDescendant)
			{
				LogSkippedImage(normalizedPath, "archive entry has descendant paths");
				continue;
			}

			var entry = match.Entries[0];
			if (entry.IsDirectory)
			{
				LogSkippedImage(normalizedPath, "archive entry is a directory");
				continue;
			}

			if (entry.IsLink)
			{
				LogSkippedImage(normalizedPath, "archive entry is a link");
				continue;
			}

			if (HasUnsafeArchiveAncestor(normalizedPath, links, nonDirectories))
			{
				LogSkippedImage(normalizedPath, "archive path passes through a link or file");
				continue;
			}

			if (entry.Size <= 0 || entry.Size > MaxImageBytes)
			{
				LogSkippedImage(normalizedPath, "archive entry size is invalid or too large");
				continue;
			}

			if (totalBytes + entry.Size > MaxTotalImageBytes)
			{
				LogSkippedImage(normalizedPath, "total preview image size limit reached");
				continue;
			}

			if (totalSelectorLength + entry.Path.Length > MaxImageSelectorTotalLength)
			{
				LogSkippedImage(normalizedPath, "total preview selector length limit reached");
				continue;
			}

			candidates.Add((normalizedPath, entry));
			totalBytes += entry.Size;
			totalSelectorLength += entry.Path.Length;
		}

		if (candidates.Count == 0)
		{
			return EmptyImages;
		}

		cancellationToken.ThrowIfCancellationRequested();
		TempStorageService.TempDirectoryHandle imageTempDirectoryHandle;
		try
		{
			imageTempDirectoryHandle = _tempStorageService.CreateTempDirectory();
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception exception) when (IsPreviewFailure(exception))
		{
			_logger.LogWarning(exception, "Could not create temporary storage for FOMOD preview images");
			return EmptyImages;
		}

		using (imageTempDirectoryHandle)
		{
			var imageTempDirectory = imageTempDirectoryHandle.Path;
			var selectors = candidates.Select(x => x.Entry.Path).ToArray();
			try
			{
				await _sevenZipService.ExtractEntriesFromArchive(selectors, archivePath, imageTempDirectory, true, null,
					cancellationToken);
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception exception) when (IsPreviewFailure(exception))
			{
				_logger.LogWarning(exception, "Could not extract FOMOD preview images");
				return EmptyImages;
			}

			var imagesByHash = new Dictionary<string, ChoiceImage>(StringComparer.Ordinal);
			var imagesByOption = new Dictionary<Option, ChoiceImage>();
			foreach (var (normalizedPath, entry) in candidates)
			{
				cancellationToken.ThrowIfCancellationRequested();
				byte[] content;
				try
				{
					content = await ReadExtractedImage(imageTempDirectory, entry, cancellationToken);
				}
				catch (OperationCanceledException)
				{
					throw;
				}
				catch (Exception exception) when (IsPreviewFailure(exception))
				{
					_logger.LogWarning(exception, "Ignoring FOMOD preview image {ImagePath}: extraction verification failed",
						normalizedPath);
					continue;
				}

				var contentHash = Convert.ToHexString(SHA256.HashData(content));
				if (!imagesByHash.TryGetValue(contentHash, out var image))
				{
					image = new ChoiceImage(content);
					imagesByHash.Add(contentHash, image);
				}

				foreach (var option in optionsByPath[normalizedPath])
				{
					imagesByOption[option] = image;
				}
			}

			return imagesByOption.Count == 0 ? EmptyImages : imagesByOption;
		}
	}

	private async Task<byte[]> ReadExtractedImage(string extractionRoot, ArchiveEntry entry,
		CancellationToken cancellationToken)
	{
		var normalizedPath = entry.Path.Replace('\\', '/');
		var segments = normalizedPath.Split('/');
		if (segments.Length == 0 || segments.Any(segment => segment is "" or "." or ".."))
		{
			throw new InvalidDataException($"Archive entry '{normalizedPath}' is not a safe relative path");
		}

		var rootPath = _fileSystemUtils.GetFullPath(".", extractionRoot);
		var relativePath = string.Join(Path.DirectorySeparatorChar, segments);
		var extractedPath = _fileSystemUtils.GetFullPath(relativePath, extractionRoot);
		if (!IsWithinRoot(rootPath, extractedPath))
		{
			throw new InvalidDataException($"Archive entry '{normalizedPath}' escapes the extraction directory");
		}

		var currentPath = rootPath;
		foreach (var segment in segments)
		{
			currentPath = Path.Combine(currentPath, segment);
			if (_fileSystemUtils.IsReparsePoint(currentPath))
			{
				throw new InvalidDataException($"Archive entry '{normalizedPath}' resolves through a reparse point");
			}
		}

		if (!_fileSystemUtils.FileExists(extractedPath))
		{
			throw new FileNotFoundException($"Extracted archive entry '{normalizedPath}' was not found", extractedPath);
		}

		var content = await _fileSystemUtils.ReadAllBytes(extractedPath, MaxImageBytes, cancellationToken);
		if (content.Length != entry.Size)
		{
			throw new InvalidDataException(
				$"Extracted archive entry '{normalizedPath}' size {content.Length} does not match listed size {entry.Size}");
		}

		return content;
	}

	private void LogSkippedImage(string normalizedPath, string reason) =>
		_logger.LogWarning("Ignoring FOMOD preview image {ImagePath}: {Reason}", normalizedPath, reason);

	private static bool HasUnsafeArchiveAncestor(string normalizedPath, HashSet<string> links,
		HashSet<string> nonDirectories)
	{
		var slashIndex = NextSlash(normalizedPath, 0);
		while (slashIndex > 0)
		{
			var prefix = normalizedPath[..slashIndex];
			if (links.Contains(prefix) || nonDirectories.Contains(prefix))
			{
				return true;
			}

			slashIndex = NextSlash(normalizedPath, slashIndex + 1);
		}

		return false;
	}

	private static int NextSlash(string path, int startIndex)
	{
		var relativeIndex = path.AsSpan(startIndex).IndexOf('/');
		return relativeIndex < 0 ? -1 : startIndex + relativeIndex;
	}

	private static bool IsPreviewFailure(Exception exception) =>
		exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
			or NotSupportedException or InvalidOperationException or NotEnoughSpaceException
			or System.Security.SecurityException;

	private static bool IsWithinRoot(string rootPath, string path)
	{
		var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		var root = Path.TrimEndingDirectorySeparator(rootPath);
		var rootWithSeparator = root.Length > 0 && root[^1] == Path.DirectorySeparatorChar
			? root
			: root + Path.DirectorySeparatorChar;
		return path.StartsWith(rootWithSeparator, comparison) || string.Equals(path, root, comparison);
	}

	private static readonly IReadOnlyDictionary<Option, ChoiceImage> EmptyImages =
		new Dictionary<Option, ChoiceImage>();

	private sealed class ImageMatch
	{
		public List<ArchiveEntry> Entries { get; } = [];

		public bool HasDescendant { get; set; }
	}
}
