using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LauncherKit.TestSupport;

namespace LauncherKit.Infrastructure.Tests;

[TestFixture]
public sealed class FileSystemUtilsTests
{
	[Test]
	public void SafeDeleteDirectory_PopulatedDirectory_RemovesTreeAndReturnsSuccess()
	{
		// Arrange
		using var temp = new TempDirectory();
		var target = temp.CreateDirectory("target");
		temp.CreateFile(Path.Combine("target", "root.txt"), "root");
		temp.CreateFile(Path.Combine("target", "nested", "deep", "leaf.txt"), "leaf");
		var sut = CreateSut();

		// Act
		var result = sut.SafeDeleteDirectory(target);

		// Assert
		Assert.That(result is FileSystemUtils.SafeDeleteResult.Success, Is.True);
		Assert.That(Directory.Exists(target), Is.False);
	}

	[Test]
	public void SafeDeleteDirectory_MissingDirectory_ReturnsNotExist()
	{
		// Arrange
		using var temp = new TempDirectory();
		var missing = temp.Combine("absent");
		var sut = CreateSut();

		// Act
		var result = sut.SafeDeleteDirectory(missing);

		// Assert
		Assert.That(result is FileSystemUtils.SafeDeleteResult.NotExist, Is.True);
	}

	[Test]
	public void SafeDeleteFile_ExistingFile_RemovesFileAndReturnsSuccess()
	{
		// Arrange
		using var temp = new TempDirectory();
		var file = temp.CreateFile("data.txt", "payload");
		var sut = CreateSut();

		// Act
		var result = sut.SafeDeleteFile(file);

		// Assert
		Assert.That(result is FileSystemUtils.SafeDeleteResult.Success, Is.True);
		Assert.That(File.Exists(file), Is.False);
	}

	[Test]
	public void SafeDeleteFile_MissingFile_ReturnsNotExist()
	{
		// Arrange
		using var temp = new TempDirectory();
		var missing = temp.Combine("absent.txt");
		var sut = CreateSut();

		// Act
		var result = sut.SafeDeleteFile(missing);

		// Assert
		Assert.That(result is FileSystemUtils.SafeDeleteResult.NotExist, Is.True);
	}

	[Test]
	public void SafeDeleteFile_DirectoryPath_ReturnsNotExist()
	{
		// Arrange
		using var temp = new TempDirectory();
		var directory = temp.CreateDirectory("folder");
		var sut = CreateSut();

		// Act
		var result = sut.SafeDeleteFile(directory);

		// Assert
		Assert.That(result is FileSystemUtils.SafeDeleteResult.NotExist, Is.True);
		Assert.That(Directory.Exists(directory), Is.True);
	}

	[Test]
	public void MoveContents_MultipleSourceDirectories_MergesFilesPreservingNestedStructure()
	{
		// Arrange
		using var temp = new TempDirectory();
		var firstSource = temp.CreateDirectory("first");
		var secondSource = temp.CreateDirectory("second");
		var movedFromFirst = temp.CreateFile(Path.Combine("first", "a.txt"), "a");
		temp.CreateFile(Path.Combine("first", "sub", "nested.txt"), "nested");
		temp.CreateFile(Path.Combine("second", "b.txt"), "b");
		temp.CreateFile(Path.Combine("second", "sub", "other", "deep.txt"), "deep");
		var destination = temp.Combine("destination");
		var sut = CreateSut();

		// Act
		sut.MoveContents([firstSource, secondSource], destination);

		// Assert
		Assert.That(File.ReadAllText(Path.Combine(destination, "a.txt")), Is.EqualTo("a"));
		Assert.That(File.ReadAllText(Path.Combine(destination, "b.txt")), Is.EqualTo("b"));
		Assert.That(File.ReadAllText(Path.Combine(destination, "sub", "nested.txt")), Is.EqualTo("nested"));
		Assert.That(File.ReadAllText(Path.Combine(destination, "sub", "other", "deep.txt")), Is.EqualTo("deep"));
		Assert.That(File.Exists(movedFromFirst), Is.False);
	}

	[Test]
	public void MoveContents_ConflictingRelativePath_LastSourceWins()
	{
		// Arrange
		using var temp = new TempDirectory();
		var firstSource = temp.CreateDirectory("first");
		var secondSource = temp.CreateDirectory("second");
		temp.CreateFile(Path.Combine("first", "sub", "same.txt"), "from-first");
		temp.CreateFile(Path.Combine("second", "sub", "same.txt"), "from-second");
		var destination = temp.Combine("destination");
		var sut = CreateSut();

		// Act
		sut.MoveContents([firstSource, secondSource], destination);

		// Assert
		Assert.That(File.ReadAllText(Path.Combine(destination, "sub", "same.txt")), Is.EqualTo("from-second"));
	}

	[Test]
	public void MoveContents_MissingSourceDirectory_SkipsItAndStillCreatesDestination()
	{
		// Arrange
		using var temp = new TempDirectory();
		var existingSource = temp.CreateDirectory("present");
		temp.CreateFile(Path.Combine("present", "kept.txt"), "kept");
		var destination = temp.Combine("destination");
		var sut = CreateSut();

		// Act
		sut.MoveContents([temp.Combine("absent"), existingSource], destination);

		// Assert
		Assert.That(File.ReadAllText(Path.Combine(destination, "kept.txt")), Is.EqualTo("kept"));
	}

	[Test]
	public async Task ModifyFileContent_Modifier_WritesModifierResultToFile()
	{
		// Arrange
		using var temp = new TempDirectory();
		var file = temp.CreateFile("content.txt", "original");
		var sut = CreateSut();

		// Act
		await sut.ModifyFileContent(file, content => content + "-modified", CancellationToken.None);

		// Assert
		Assert.That(await File.ReadAllTextAsync(file, CancellationToken.None), Is.EqualTo("original-modified"));
	}

	[Test]
	public async Task ModifyFileLines_Modifier_WritesModifierLinesToFile()
	{
		// Arrange
		using var temp = new TempDirectory();
		var file = temp.CreateFile("lines.txt", string.Join(Environment.NewLine, "one", "two", "three"));
		var sut = CreateSut();

		// Act
		await sut.ModifyFileLines(
			file,
			lines => lines.Where(line => line != "two").Select(line => line.ToUpperInvariant()),
			CancellationToken.None);

		// Assert
		Assert.That(await File.ReadAllLinesAsync(file, CancellationToken.None), Is.EqualTo(new[] { "ONE", "THREE" }));
	}

	[Test]
	public void GetFileSize_ExistingFile_ReturnsByteLength()
	{
		// Arrange
		using var temp = new TempDirectory();
		var file = temp.CreateFile("sized.bin", new byte[] { 1, 2, 3, 4, 5 });
		var sut = CreateSut();

		// Act
		var size = sut.GetFileSize(file);

		// Assert
		Assert.That(size, Is.EqualTo(5L));
	}

	[Test]
	public void GetFileSize_MissingFile_ReturnsNull()
	{
		// Arrange
		using var temp = new TempDirectory();
		var missing = temp.Combine("absent.bin");
		var sut = CreateSut();

		// Act
		var size = sut.GetFileSize(missing);

		// Assert
		Assert.That(size, Is.Null);
	}

	[Test]
	public void EnsureDirectoryExists_MissingDirectory_CreatesFullPath()
	{
		// Arrange
		using var temp = new TempDirectory();
		var directory = temp.Combine(Path.Combine("outer", "inner"));
		var sut = CreateSut();

		// Act
		sut.EnsureDirectoryExists(directory);

		// Assert
		Assert.That(Directory.Exists(directory), Is.True);
	}

	[Test]
	public void EnsureDirectoryExists_ExistingDirectory_KeepsContentIntact()
	{
		// Arrange
		using var temp = new TempDirectory();
		var directory = temp.CreateDirectory("existing");
		var file = temp.CreateFile(Path.Combine("existing", "keep.txt"), "keep");
		var sut = CreateSut();

		// Act
		sut.EnsureDirectoryExists(directory);

		// Assert
		Assert.That(Directory.Exists(directory), Is.True);
		Assert.That(File.ReadAllText(file), Is.EqualTo("keep"));
	}

	[Test]
	public async Task ModifyFileContent_ModifierThrows_LeavesOriginalContentIntact()
	{
		// Arrange
		using var temp = new TempDirectory();
		var file = temp.CreateFile("content.txt", "original");
		var sut = CreateSut();

		// Act
		Assert.That(async () => await sut.ModifyFileContent(
			file,
			_ => throw new InvalidOperationException("modifier failed"),
			CancellationToken.None), Throws.InvalidOperationException);

		// Assert
		Assert.That(await File.ReadAllTextAsync(file, CancellationToken.None), Is.EqualTo("original"));
	}

	[Test]
	public async Task ModifyFileLines_ModifierThrows_LeavesOriginalLinesIntact()
	{
		// Arrange
		using var temp = new TempDirectory();
		var file = temp.CreateFile("lines.txt", "one" + Environment.NewLine + "two");
		var sut = CreateSut();

		// Act
		Assert.That(async () => await sut.ModifyFileLines(
			file,
			_ => throw new InvalidOperationException("modifier failed"),
			CancellationToken.None), Throws.InvalidOperationException);

		// Assert
		Assert.That(await File.ReadAllLinesAsync(file, CancellationToken.None), Is.EqualTo(new[] { "one", "two" }));
	}

	[Test]
	public void GetFullPath_RelativePath_ResolvesAgainstProvidedBase()
	{
		// Arrange
		using var temp = new TempDirectory();
		var sut = CreateSut();

		// Act
		var result = sut.GetFullPath(Path.Combine("nested", "file.txt"), temp.Path);

		// Assert
		Assert.That(result, Is.EqualTo(temp.Combine(Path.Combine("nested", "file.txt"))));
	}

	[Test]
	public void ReadAllText_ExistingFile_ReturnsContent()
	{
		// Arrange
		using var temp = new TempDirectory();
		var file = temp.CreateFile("version.txt", "3.4.0-beta.1");
		var sut = CreateSut();

		// Act
		var content = sut.ReadAllText(file);

		// Assert
		Assert.That(content, Is.EqualTo("3.4.0-beta.1"));
	}

	[Test]
	public async Task ReadAllText_WithCancellationToken_ReturnsContent()
	{
		// Arrange
		using var temp = new TempDirectory();
		var file = temp.CreateFile("content.txt", "async content");
		var sut = CreateSut();

		// Act
		var content = await sut.ReadAllText(file, CancellationToken.None);

		// Assert
		Assert.That(content, Is.EqualTo("async content"));
	}

	[Test]
	public void ReadAllText_CancelledToken_ThrowsOperationCanceledException()
	{
		// Arrange
		using var temp = new TempDirectory();
		var file = temp.CreateFile("content.txt", "content");
		using var cancellation = new CancellationTokenSource();
		cancellation.Cancel();
		var sut = CreateSut();

		// Act
		// Assert
		Assert.That(async () => await sut.ReadAllText(file, cancellation.Token),
			Throws.InstanceOf<OperationCanceledException>());
	}

	[Test]
	public void WriteAllText_NewFile_WritesUtf8WithoutBomOrTrailingNewline()
	{
		// Arrange
		using var temp = new TempDirectory();
		var file = temp.Combine("version.txt");
		var sut = CreateSut();

		// Act
		sut.WriteAllText(file, "3.3.1-beta.2");

		// Assert
		Assert.That(File.ReadAllBytes(file), Is.EqualTo("3.3.1-beta.2"u8.ToArray()));
	}

	[Test]
	public void WriteAllText_ExistingFile_OverwritesContent()
	{
		// Arrange
		using var temp = new TempDirectory();
		var file = temp.CreateFile("version.txt", "old-longer-content");
		var sut = CreateSut();

		// Act
		sut.WriteAllText(file, "new");

		// Assert
		Assert.That(File.ReadAllText(file), Is.EqualTo("new"));
	}

	[Test]
	public void ReadLines_DefaultEncoding_ReadsUtf8Lines()
	{
		// Arrange
		using var temp = new TempDirectory();
		var expected = new[] { "alpha", "бетта", "gamma" };
		var file = temp.Combine("utf8.txt");
		File.WriteAllLines(file, expected);
		var sut = CreateSut();

		// Act
		var lines = sut.ReadLines(file).ToArray();

		// Assert
		Assert.That(lines, Is.EqualTo(expected));
	}

	[Test]
	public void ReadLines_ExplicitEncoding_ReadsUnicodeLines()
	{
		// Arrange
		using var temp = new TempDirectory();
		var expected = new[] { "$Other\tvalue", "$NowVersionMZV\t3.3.1" };
		var file = temp.Combine("unicode.txt");
		File.WriteAllLines(file, expected, new UnicodeEncoding(bigEndian: false, byteOrderMark: false));
		var sut = CreateSut();

		// Act
		var lines = sut.ReadLines(file, Encoding.Unicode).ToArray();

		// Assert
		Assert.That(lines, Is.EqualTo(expected));
	}

	[Test]
	public void MoveDirectory_ExistingDirectory_RenamesTreeKeepingEmptySubdirectories()
	{
		// Arrange
		using var temp = new TempDirectory();
		var source = temp.CreateDirectory("source");
		temp.CreateFile(Path.Combine("source", "payload.txt"), "payload");
		temp.CreateDirectory(Path.Combine("source", "empty"));
		var destination = temp.Combine("destination");
		var sut = CreateSut();

		// Act
		sut.MoveDirectory(source, destination);

		// Assert
		using (Assert.EnterMultipleScope())
		{
			Assert.That(sut.DirectoryExists(source), Is.False);
			Assert.That(sut.DirectoryExists(destination), Is.True);
			Assert.That(sut.DirectoryExists(Path.Combine(destination, "empty")), Is.True);
			Assert.That(sut.ReadAllText(Path.Combine(destination, "payload.txt")), Is.EqualTo("payload"));
		}
	}

	[Test]
	public void MoveDirectory_ExistingDestination_ThrowsWithoutMerging()
	{
		// Arrange
		using var temp = new TempDirectory();
		var source = temp.CreateDirectory("source");
		temp.CreateFile(Path.Combine("source", "payload.txt"), "payload");
		var destination = temp.CreateDirectory("destination");
		temp.CreateFile(Path.Combine("destination", "kept.txt"), "kept");
		var sut = CreateSut();

		// Act
		// Assert
		Assert.That(() => sut.MoveDirectory(source, destination), Throws.InstanceOf<IOException>());
		using (Assert.EnterMultipleScope())
		{
			Assert.That(sut.FileExists(Path.Combine(source, "payload.txt")), Is.True);
			Assert.That(sut.FileExists(Path.Combine(destination, "kept.txt")), Is.True);
			Assert.That(sut.FileExists(Path.Combine(destination, "payload.txt")), Is.False);
		}
	}

	[Test]
	public async Task ReadAllBytes_ExactFile_ReturnsBytes()
	{
		// Arrange
		using var temp = new TempDirectory();
		byte[] expected = [0, 1, 2, 255];
		var file = temp.CreateFile("payload.bin", expected);
		var sut = CreateSut();

		// Act
		var bytes = await sut.ReadAllBytes(file, 4, CancellationToken.None);
		var unlimited = await sut.ReadAllBytes(file, CancellationToken.None);

		// Assert
		Assert.That(unlimited, Is.EqualTo(expected));
		Assert.That(bytes, Is.EqualTo(expected));
	}

	[Test]
	public void ReadAllBytes_FileExceedsLimit_ThrowsInvalidData()
	{
		// Arrange
		using var temp = new TempDirectory();
		var file = temp.CreateFile("payload.bin", new byte[] { 1, 2, 3, 4, 5 });
		var sut = CreateSut();

		// Act
		// Assert
		Assert.That(async () => await sut.ReadAllBytes(file, 4, CancellationToken.None),
			Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	public void ReadAllBytes_MissingFile_ThrowsFileNotFound()
	{
		// Arrange
		using var temp = new TempDirectory();
		var sut = CreateSut();

		// Act
		// Assert
		Assert.That(async () => await sut.ReadAllBytes(temp.Combine("missing.bin"), 4, CancellationToken.None),
			Throws.InstanceOf<FileNotFoundException>());
	}

	[Test]
	public void IsReparsePoint_NormalDirectoryAndFile_AreFalse()
	{
		// Arrange
		using var temp = new TempDirectory();
		var directory = temp.CreateDirectory("folder");
		var file = temp.CreateFile("payload.bin", new byte[] { 1 });
		var sut = CreateSut();

		// Act
		var directoryIsReparse = sut.IsReparsePoint(directory);
		var fileIsReparse = sut.IsReparsePoint(file);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(directoryIsReparse, Is.False);
			Assert.That(fileIsReparse, Is.False);
		});
	}

	private static FileSystemUtils CreateSut()
	{
		var mocker = new AutoMocker(MockBehavior.Strict);
		mocker.Use<ILogger<FileSystemUtils>>(NullLogger<FileSystemUtils>.Instance);
		return mocker.CreateInstance<FileSystemUtils>();
	}
}
