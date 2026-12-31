using System.Text;

namespace LauncherKit.Infrastructure;

public interface IFileSystemUtils
{
	void EnsureDirectoryExists(string directory, bool log = true);

	bool FileExists(string path);

	bool DirectoryExists(string path);

	/// <summary>Whether the existing directory has no files or subdirectories.</summary>
	bool IsDirectoryEmpty(string directory);

	/// <summary>Every file in the directory and its subdirectories, hidden and system files included.</summary>
	IReadOnlyList<string> GetFilesRecursive(string directory);

	/// <summary>The direct subdirectories of the directory, hidden and system ones included.</summary>
	IReadOnlyList<string> GetDirectories(string directory);

	/// <summary>Every subdirectory of the directory at any depth, hidden and system ones included.</summary>
	IReadOnlyList<string> GetDirectoriesRecursive(string directory);

	FileSystemUtils.SafeDeleteResult SafeDeleteDirectory(string directory);

	FileSystemUtils.SafeDeleteResult SafeDeleteFile(string filePath);

	void MoveContents(IEnumerable<string> sourceDirs, string destinationDir);

	/// <summary>Renames the directory to <paramref name="destinationDirectory"/>, failing when the destination exists.</summary>
	void MoveDirectory(string sourceDirectory, string destinationDirectory);

	void MoveFile(string sourcePath, string destinationPath, bool overwrite = false);

	void CopyFile(string sourcePath, string destinationPath, bool overwrite = false);

	string ReadAllText(string path);

	Task<string> ReadAllText(string path, CancellationToken cancellationToken);

	/// <summary>Reads a file asynchronously, failing with <see cref="InvalidDataException"/> when it exceeds <paramref name="maxLength"/> bytes.</summary>
	Task<byte[]> ReadAllBytes(string path, int maxLength, CancellationToken cancellationToken);

	Task<byte[]> ReadAllBytes(string path, CancellationToken cancellationToken);

	IEnumerable<string> ReadLines(string path, Encoding? encoding = null);

	void WriteAllText(string path, string contents);

	Task WriteAllText(string path, string contents, CancellationToken cancellationToken);

	Task<string[]> ReadAllLines(string path, CancellationToken cancellationToken);

	Task WriteAllLines(string path, IEnumerable<string> lines, CancellationToken cancellationToken);

	Task ModifyFileContent(string path, Func<string, string> modifyFunc, CancellationToken cancellationToken);

	Task ModifyFileLines(string path, Func<string[], IEnumerable<string>> modifyFunc, CancellationToken cancellationToken);

	long? GetFileSize(string path);

	/// <summary>Whether the existing file or directory is a reparse point such as a symbolic link or junction.</summary>
	bool IsReparsePoint(string path);

	string GetFullPath(string path, string basePath);

	string GetSpecialFolderPath(Environment.SpecialFolder folder);

	string GetCurrentDirectory();
}
