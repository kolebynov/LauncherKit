using LauncherKit.Core.Models;

namespace LauncherKit.Core.Exceptions;

/// <summary>
/// The downloaded bytes of <see cref="FileName"/> do not have the SHA-256 the feed declares. The download is
/// discarded, so retrying the task downloads the file again from the beginning.
/// </summary>
// The file name and hashes are mandatory UI/log data; message-only constructors would create an invalid exception.
#pragma warning disable CA1032
public sealed class DownloadedFileHashMismatchException : IOException
{
	public string FileName { get; }

	public Sha256Hash ExpectedHash { get; }

	public Sha256Hash ActualHash { get; }

	public DownloadedFileHashMismatchException(string fileName, Sha256Hash expectedHash, Sha256Hash actualHash)
		: base($"Downloaded file {fileName} has SHA-256 {actualHash}, expected {expectedHash}")
	{
		FileName = fileName;
		ExpectedHash = expectedHash;
		ActualHash = actualHash;
	}
}
