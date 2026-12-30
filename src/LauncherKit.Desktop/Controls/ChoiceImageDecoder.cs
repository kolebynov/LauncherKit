using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;

namespace LauncherKit.Desktop.Controls;

/// <summary>
/// Validates PNG/JPEG dimensions from the encoded header before allocating a bitmap. Decodes either a thumbnail
/// bounded to the inline preview size or the original image for the viewer. The caller invokes it off the UI thread.
/// </summary>
public static class ChoiceImageDecoder
{
	public const int MaxPixels = 16_000_000;
	public const int MaxWidth = 560;
	public const int MaxHeight = 320;
	public const int MaxEncodedBytes = 8 * 1024 * 1024;

	private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

	public readonly record struct ImageDimensions(int Width, int Height);

	public static Bitmap Decode(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
	{
		var dimensions = Validate(content.Span);
		cancellationToken.ThrowIfCancellationRequested();
		using var stream = CreateStream(content);
		var widthScale = (double)MaxWidth / dimensions.Width;
		var heightScale = (double)MaxHeight / dimensions.Height;
		Bitmap bitmap;
		if (widthScale <= heightScale)
		{
			bitmap = Bitmap.DecodeToWidth(stream, Math.Min(dimensions.Width, MaxWidth), BitmapInterpolationMode.HighQuality);
		}
		else
		{
			bitmap = Bitmap.DecodeToHeight(stream, Math.Min(dimensions.Height, MaxHeight), BitmapInterpolationMode.HighQuality);
		}

		if (bitmap.PixelSize.Width is <= 0 or > MaxWidth || bitmap.PixelSize.Height is <= 0 or > MaxHeight)
		{
			var size = bitmap.PixelSize;
			bitmap.Dispose();
			throw new InvalidDataException(
				$"Decoded preview image dimensions {size.Width}x{size.Height} exceed the display limits {MaxWidth}x{MaxHeight}");
		}

		return bitmap;
	}

	/// <summary>Decodes the validated original at its encoded resolution for the fit-only viewer.</summary>
	public static Bitmap DecodeOriginal(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
	{
		var dimensions = Validate(content.Span);
		cancellationToken.ThrowIfCancellationRequested();
		using var stream = CreateStream(content);
		var bitmap = Bitmap.DecodeToWidth(stream, dimensions.Width, BitmapInterpolationMode.HighQuality);
		if (bitmap.PixelSize.Width != dimensions.Width || bitmap.PixelSize.Height != dimensions.Height)
		{
			var size = bitmap.PixelSize;
			bitmap.Dispose();
			throw new InvalidDataException(
				$"Decoded image dimensions {size.Width}x{size.Height} do not match the header dimensions {dimensions.Width}x{dimensions.Height}");
		}

		return bitmap;
	}

	public static ImageDimensions Validate(ReadOnlySpan<byte> content)
	{
		if (content.IsEmpty || content.Length > MaxEncodedBytes)
		{
			throw new InvalidDataException("Preview image is empty or exceeds the encoded size limit");
		}

		if (content.Length >= PngSignature.Length && content[..PngSignature.Length].SequenceEqual(PngSignature))
		{
			return ParsePng(content);
		}

		if (content.Length >= 4 && content[0] == 0xFF && content[1] == 0xD8)
		{
			return ParseJpeg(content);
		}

		throw new InvalidDataException("Unsupported preview image format");
	}

	private static ImageDimensions ParsePng(ReadOnlySpan<byte> content)
	{
		if (content.Length < 33 || BinaryPrimitives.ReadUInt32BigEndian(content.Slice(8, 4)) != 13 ||
			!content.Slice(12, 4).SequenceEqual("IHDR"u8))
		{
			throw new InvalidDataException("PNG header is invalid or truncated");
		}

		var width = BinaryPrimitives.ReadUInt32BigEndian(content.Slice(16, 4));
		var height = BinaryPrimitives.ReadUInt32BigEndian(content.Slice(20, 4));
		return ValidateDimensions(width, height);
	}

	private static ImageDimensions ParseJpeg(ReadOnlySpan<byte> content)
	{
		var index = 2;
		while (index < content.Length)
		{
			if (content[index] != 0xFF)
			{
				throw new InvalidDataException("JPEG marker is invalid");
			}

			while (index < content.Length && content[index] == 0xFF)
			{
				index++;
			}

			if (index >= content.Length)
			{
				break;
			}

			var marker = content[index++];
			if (marker == 0x00)
			{
				throw new InvalidDataException("JPEG marker is invalid");
			}

			if (marker == 0xD8)
			{
				continue;
			}

			if (marker == 0xD9)
			{
				break;
			}

			if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7)
			{
				continue;
			}

			if (content.Length - index < 2)
			{
				throw new InvalidDataException("JPEG segment length is truncated");
			}

			var segmentLength = BinaryPrimitives.ReadUInt16BigEndian(content.Slice(index, 2));
			if (segmentLength < 2 || segmentLength > content.Length - index)
			{
				throw new InvalidDataException("JPEG segment length is invalid");
			}

			if (IsStartOfFrame(marker))
			{
				if (segmentLength < 7)
				{
					throw new InvalidDataException("JPEG frame header is truncated");
				}

				var height = BinaryPrimitives.ReadUInt16BigEndian(content.Slice(index + 3, 2));
				var width = BinaryPrimitives.ReadUInt16BigEndian(content.Slice(index + 5, 2));
				return ValidateDimensions(width, height);
			}

			if (marker == 0xDA)
			{
				break;
			}

			index += segmentLength;
		}

		throw new InvalidDataException("JPEG dimensions could not be read");
	}

	private static bool IsStartOfFrame(byte marker) =>
		marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF;

	private static ImageDimensions ValidateDimensions(long width, long height)
	{
		if (width is <= 0 or > int.MaxValue || height is <= 0 or > int.MaxValue)
		{
			throw new InvalidDataException("Preview image dimensions are invalid");
		}

		if (width * height > MaxPixels)
		{
			throw new InvalidDataException(
				$"Preview image dimensions {width}x{height} exceed the {MaxPixels}-pixel limit");
		}

		return new ImageDimensions((int)width, (int)height);
	}

	private static MemoryStream CreateStream(ReadOnlyMemory<byte> content)
	{
		if (MemoryMarshal.TryGetArray(content, out var segment) && segment.Array is not null)
		{
			return new MemoryStream(segment.Array, segment.Offset, segment.Count, writable: false, publiclyVisible: false);
		}

		return new MemoryStream(content.ToArray(), writable: false);
	}
}
