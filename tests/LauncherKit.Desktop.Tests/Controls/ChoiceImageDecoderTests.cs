using System.Buffers.Binary;
using System.IO.Compression;
using Avalonia;
using Avalonia.Headless.NUnit;
using LauncherKit.Desktop.Controls;

namespace LauncherKit.Desktop.Tests.Controls;

[NonParallelizable]
[TestFixture]
public sealed class ChoiceImageDecoderTests
{
	private static readonly byte[] LargePng = Png(800, 500);

	[AvaloniaTest]
	[TestCase("UklGRjoAAABXRUJQVlA4IC4AAACQAQCdASoGAAQAAUAmJaACdLoAA5gA/vtV4/+lwf/S4P/pcH/pcH8bss4bpAAA")]
	[TestCase("UklGRhwAAABXRUJQVlA4TA8AAAAvBcAAAAcQ0f/+ByKi/wEA")]
	[TestCase("UklGRlgAAABXRUJQVlA4WAoAAAAIAAAABQAAAwAAVlA4IC4AAACQAQCdASoGAAQAAUAmJaACdLoAA5gA/vtV4/+lwf/S4P/pcH/pcH8bss4bpAAARVhJRgQAAAB0ZXN0")]
	public void Decode_WebP_ShowsThumbnailAndOriginal(string encoded)
	{
		var bytes = Convert.FromBase64String(encoded);
		using var thumbnail = ChoiceImageDecoder.Decode(bytes, CancellationToken.None);
		using var original = ChoiceImageDecoder.DecodeOriginal(bytes, CancellationToken.None);

		Assert.That(thumbnail.PixelSize, Is.EqualTo(new PixelSize(6, 4)));
		Assert.That(original.PixelSize, Is.EqualTo(new PixelSize(6, 4)));
	}

	[Test]
	public void Validate_TruncatedWebP_RejectsBeforeDecode()
	{
		Assert.That(() => ChoiceImageDecoder.Validate("RIFF0000WEBP"u8), Throws.TypeOf<InvalidDataException>());
	}

	[AvaloniaTest]
	public void Decode_JpegImage_ReturnsBitmap()
	{
		using var bitmap = ChoiceImageDecoder.Decode(Jpeg, CancellationToken.None);

		Assert.Multiple(() =>
		{
			Assert.That(bitmap.PixelSize.Width, Is.EqualTo(1));
			Assert.That(bitmap.PixelSize.Height, Is.EqualTo(1));
		});
	}

	[AvaloniaTest]
	public void DecodeOriginal_LargePng_ReturnsEncodedResolutionUnlikeThumbnail()
	{
		using var thumbnail = ChoiceImageDecoder.Decode(LargePng, CancellationToken.None);
		using var original = ChoiceImageDecoder.DecodeOriginal(LargePng, CancellationToken.None);

		Assert.Multiple(() =>
		{
			Assert.That(thumbnail.PixelSize.Width, Is.LessThanOrEqualTo(ChoiceImageDecoder.MaxWidth));
			Assert.That(thumbnail.PixelSize.Height, Is.LessThanOrEqualTo(ChoiceImageDecoder.MaxHeight));
			Assert.That(original.PixelSize, Is.EqualTo(new PixelSize(800, 500)));
		});
	}

	[Test]
	public void Validate_PngDimensionsAtPixelLimit_ReturnsDimensions()
	{
		var dimensions = ChoiceImageDecoder.Validate(PngHeader(4000, 4000));

		Assert.Multiple(() =>
		{
			Assert.That(dimensions.Width, Is.EqualTo(4000));
			Assert.That(dimensions.Height, Is.EqualTo(4000));
		});
	}

	[Test]
	public void Validate_PngAbovePixelLimit_ThrowsBeforeDecode()
	{
		Assert.That(() => ChoiceImageDecoder.Validate(PngHeader(4001, 4000)), Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	public void DecodeOriginal_PngAbovePixelLimit_ThrowsBeforeDecode()
	{
		Assert.That(() => ChoiceImageDecoder.DecodeOriginal(PngHeader(4001, 4000), CancellationToken.None),
			Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	public void Validate_JpegHeader_ReadsDimensionsAndRejectsOversizedFrame()
	{
		var dimensions = ChoiceImageDecoder.Validate(JpegHeader(1600, 1000));

		Assert.Multiple(() =>
		{
			Assert.That(dimensions.Width, Is.EqualTo(1600));
			Assert.That(dimensions.Height, Is.EqualTo(1000));
			Assert.That(() => ChoiceImageDecoder.Validate(JpegHeader(5000, 4000)), Throws.TypeOf<InvalidDataException>());
		});
	}

	[TestCase(new byte[] { 1, 2, 3 })]
	[TestCase(new byte[] { 0x89, 0x50, 0x4E, 0x47 })]
	public void Validate_UnsupportedOrTruncatedImage_ThrowsInvalidData(byte[] content)
	{
		Assert.That(() => ChoiceImageDecoder.Validate(content), Throws.TypeOf<InvalidDataException>());
	}

	private static readonly byte[] Jpeg = Convert.FromBase64String(
		"/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQERMUFRUVDA8XGBYUGBIUFRT/2wBDAQMEBAUEBQkFBQkUDQsNFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBT/wAARCAABAAEDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDh6KKK/qg/n8//2Q==");

	private static byte[] Png(int width, int height)
	{
		using var output = new MemoryStream();
		output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
		var header = new byte[13];
		BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0, 4), (uint)width);
		BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4, 4), (uint)height);
		header[8] = 8;
		header[9] = 2;
		WriteChunk(output, "IHDR", header);
		using var compressed = new MemoryStream();
		using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
		{
			var row = new byte[1 + (width * 3)];
			for (var y = 0; y < height; y++)
			{
				zlib.Write(row);
			}
		}

		WriteChunk(output, "IDAT", compressed.ToArray());
		WriteChunk(output, "IEND", []);
		return output.ToArray();
	}

	private static void WriteChunk(Stream output, string type, byte[] data)
	{
		var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
		Span<byte> length = stackalloc byte[4];
		BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
		output.Write(length);
		output.Write(typeBytes);
		output.Write(data);
		var crc = Crc32(typeBytes, data);
		Span<byte> crcBytes = stackalloc byte[4];
		BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
		output.Write(crcBytes);
	}

	private static uint Crc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
	{
		var crc = 0xFFFFFFFFu;
		foreach (var value in type)
		{
			crc = Update(crc, value);
		}

		foreach (var value in data)
		{
			crc = Update(crc, value);
		}

		return ~crc;
	}

	private static uint Update(uint crc, byte value)
	{
		crc ^= value;
		for (var bit = 0; bit < 8; bit++)
		{
			crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
		}

		return crc;
	}

	private static byte[] PngHeader(uint width, uint height)
	{
		var header = LargePng.ToArray();
		BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16, 4), width);
		BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(20, 4), height);
		BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(29, 4), Crc32("IHDR"u8, header.AsSpan(16, 13)));
		return header;
	}

	private static byte[] JpegHeader(ushort width, ushort height)
	{
		var header = Jpeg.ToArray();
		var frame = header.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xC0]);
		BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(frame + 5, 2), height);
		BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(frame + 7, 2), width);
		return header;
	}
}
