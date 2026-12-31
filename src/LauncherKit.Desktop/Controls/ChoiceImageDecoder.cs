using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;

namespace LauncherKit.Desktop.Controls;

/// <summary>
/// Checks image dimensions with Skia before allocating a bitmap. Decodes either a thumbnail
/// bounded to the inline preview size or the original image for the viewer. The caller invokes it off the UI thread.
/// </summary>
public static class ChoiceImageDecoder
{
	public const int MaxPixels = 16_000_000;
	public const int MaxWidth = 560;
	public const int MaxHeight = 320;
	public const int MaxEncodedBytes = 8 * 1024 * 1024;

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

		var bounds = SkiaSharp.SKBitmap.DecodeBounds(content);
		var width = bounds.Width;
		var height = bounds.Height;
		if (width <= 0 || height <= 0)
		{
			throw new InvalidDataException("Preview image dimensions are invalid");
		}

		if ((long)width * height > MaxPixels)
		{
			throw new InvalidDataException(
				$"Preview image dimensions {width}x{height} exceed the {MaxPixels}-pixel limit");
		}

		return new ImageDimensions(width, height);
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
