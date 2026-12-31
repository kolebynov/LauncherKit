namespace LauncherKit.Core.Choices;

/// <summary>
/// Raster image bytes for a choice option, supplied by the producer and decoded only while its preview is open.
/// The producer validates archive access; the view validates the raster format and dimensions before decoding.
/// </summary>
public sealed class ChoiceImage
{
	public ReadOnlyMemory<byte> Content { get; }

	public ChoiceImage(ReadOnlyMemory<byte> content)
	{
		if (content.IsEmpty)
		{
			throw new ArgumentException("Image content cannot be empty", nameof(content));
		}

		Content = content;
	}
}
