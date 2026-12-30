using System.Text;
using Microsoft.Extensions.Logging;

namespace LauncherKit.Infrastructure;

public class FileSystemUtils : IFileSystemUtils
{
	private static readonly EnumerationOptions RecursiveEnumeration = new()
	{
		RecurseSubdirectories = true,
		AttributesToSkip = 0,
	};

	private readonly ILogger<FileSystemUtils> _logger;

	public FileSystemUtils(ILogger<FileSystemUtils> logger)
	{
		_logger = logger;
	}

	public void EnsureDirectoryExists(string directory, bool log = true)
	{
		if (Directory.Exists(directory))
		{
			return;
		}

		if (log)
		{
			_logger.LogInformation("Creating directory {Directory}", directory);
		}

		Directory.CreateDirectory(directory);
	}

	public bool FileExists(string path) => File.Exists(path);

	public bool DirectoryExists(string path) => Directory.Exists(path);

	public bool IsDirectoryEmpty(string directory) => !Directory.EnumerateFileSystemEntries(directory).Any();

	public IReadOnlyList<string> GetFilesRecursive(string directory) =>
		Directory.GetFiles(directory, "*", RecursiveEnumeration);

	public IReadOnlyList<string> GetDirectories(string directory) =>
		Directory.GetDirectories(directory, "*", new EnumerationOptions { AttributesToSkip = 0 });

	public IReadOnlyList<string> GetDirectoriesRecursive(string directory) =>
		Directory.GetDirectories(directory, "*", RecursiveEnumeration);

	public SafeDeleteResult SafeDeleteDirectory(string directory)
	{
		_logger.LogInformation("Deleting directory {Directory}", directory);
		var result = DeleteImpl();
		_logger.LogInformation("Directory {Directory} deletion result {Result}", directory, result.Value);

		return result;

		SafeDeleteResult DeleteImpl()
		{
			try
			{
				if (!Directory.Exists(directory))
				{
					return SafeDeleteResult.NotExist.Instance;
				}

				Directory.Delete(directory, true);
				return SafeDeleteResult.Success.Instance;
			}
			catch (Exception e)
			{
				return new SafeDeleteResult.Error(e);
			}
		}
	}

	public SafeDeleteResult SafeDeleteFile(string filePath)
	{
		_logger.LogInformation("Deleting file {File}", filePath);
		var result = DeleteImpl();
		_logger.LogInformation("File {File} deletion result {Result}", filePath, result.Value);

		return result;

		SafeDeleteResult DeleteImpl()
		{
			try
			{
				if (!File.Exists(filePath))
				{
					return SafeDeleteResult.NotExist.Instance;
				}

				File.Delete(filePath);
				return SafeDeleteResult.Success.Instance;
			}
			catch (Exception e)
			{
				return new SafeDeleteResult.Error(e);
			}
		}
	}

	public void MoveContents(IEnumerable<string> sourceDirs, string destinationDir)
	{
		EnsureDirectoryExists(destinationDir);

		var fileEnumerationOptions = new EnumerationOptions
		{
			IgnoreInaccessible = true,
			MatchType = MatchType.Simple,
			RecurseSubdirectories = true,
		};
		var createdDirs = new HashSet<string> { destinationDir };

		var sourceDirsList = sourceDirs.ToList();
		_logger.LogInformation("Moving contents from {SourceDirs} to {DestinationDir}", string.Join(", ", sourceDirsList), destinationDir);

		foreach (var sourceDir in sourceDirsList)
		{
			if (string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir))
			{
				continue;
			}

			foreach (var file in Directory.EnumerateFiles(sourceDir, "*", fileEnumerationOptions))
			{
				var relativePath = Path.GetRelativePath(sourceDir, file);
				var targetPath = Path.Combine(destinationDir, relativePath);
				var targetDir = Path.GetDirectoryName(targetPath)!;
				if (createdDirs.Add(targetDir))
				{
					EnsureDirectoryExists(targetDir, false);
				}

				MoveFile(file, targetPath, true);
			}
		}
	}

	public void MoveDirectory(string sourceDirectory, string destinationDirectory) =>
		Directory.Move(sourceDirectory, destinationDirectory);

	public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false) =>
		File.Move(sourcePath, destinationPath, overwrite);

	public void CopyFile(string sourcePath, string destinationPath, bool overwrite = false) =>
		File.Copy(sourcePath, destinationPath, overwrite);

	public string ReadAllText(string path) => File.ReadAllText(path);

	public Task<string> ReadAllText(string path, CancellationToken cancellationToken) =>
		File.ReadAllTextAsync(path, cancellationToken);

	public async Task<byte[]> ReadAllBytes(string path, int maxLength, CancellationToken cancellationToken)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLength);
		await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
			FileOptions.Asynchronous | FileOptions.SequentialScan);
		var length = stream.Length;
		if (length > maxLength)
		{
			throw new InvalidDataException($"File '{path}' is {length} bytes, exceeding the {maxLength}-byte limit");
		}

		var bytes = new byte[(int)length];
		var totalRead = 0;
		while (totalRead < bytes.Length)
		{
			var read = await stream.ReadAsync(bytes.AsMemory(totalRead), cancellationToken);
			if (read == 0)
			{
				throw new InvalidDataException($"File '{path}' ended before its reported length");
			}

			totalRead += read;
		}

		if (await stream.ReadAsync(new byte[1], cancellationToken) > 0)
		{
			throw new InvalidDataException($"File '{path}' grew beyond its reported length");
		}

		return bytes;
	}

	public IEnumerable<string> ReadLines(string path, Encoding? encoding = null) =>
		encoding is null ? File.ReadLines(path) : File.ReadLines(path, encoding);

	public void WriteAllText(string path, string contents) => File.WriteAllText(path, contents);

	public Task WriteAllText(string path, string contents, CancellationToken cancellationToken) =>
		File.WriteAllTextAsync(path, contents, cancellationToken);

	public Task<string[]> ReadAllLines(string path, CancellationToken cancellationToken) =>
		File.ReadAllLinesAsync(path, cancellationToken);

	public Task WriteAllLines(string path, IEnumerable<string> lines, CancellationToken cancellationToken) =>
		File.WriteAllLinesAsync(path, lines, cancellationToken);

	public async Task ModifyFileContent(string path, Func<string, string> modifyFunc, CancellationToken cancellationToken)
	{
		var content = await File.ReadAllTextAsync(path, cancellationToken);
		var modifiedContent = modifyFunc(content);
		await File.WriteAllTextAsync(path, modifiedContent, cancellationToken);
	}

	public async Task ModifyFileLines(string path, Func<string[], IEnumerable<string>> modifyFunc, CancellationToken cancellationToken)
	{
		var lines = await File.ReadAllLinesAsync(path, cancellationToken);
		var modifiedContent = modifyFunc(lines);
		await File.WriteAllLinesAsync(path, modifiedContent, cancellationToken);
	}

	public long? GetFileSize(string path)
	{
		try
		{
			return new FileInfo(path).Length;
		}
		catch (FileNotFoundException)
		{
			return null;
		}
	}

	public bool IsReparsePoint(string path) =>
		(File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

	public string GetFullPath(string path, string basePath) => Path.GetFullPath(path, basePath);

	public string GetSpecialFolderPath(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

	public string GetCurrentDirectory() => Directory.GetCurrentDirectory();

	public union SafeDeleteResult(SafeDeleteResult.Success, SafeDeleteResult.NotExist, SafeDeleteResult.Error)
	{
		public sealed record Success;

		public sealed record NotExist;

		public sealed record Error(Exception Exception);
	}
}