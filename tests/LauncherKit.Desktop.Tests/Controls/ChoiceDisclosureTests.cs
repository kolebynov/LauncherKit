using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.NUnit;
using LauncherKit.Desktop.Controls;

namespace LauncherKit.Desktop.Tests.Controls;

[NonParallelizable]
[TestFixture]
public sealed class ChoiceDisclosureTests
{
	[AvaloniaTest]
	public void Open_SecondToggle_ClosesAndDisposesPreviousContent()
	{
		// Arrange
		var disclosure = new ChoiceDisclosure();
		var firstToggle = new ToggleButton { IsChecked = true };
		var firstHost = new ContentControl();
		var firstContent = new DisposableControl();
		disclosure.Open(firstToggle, firstHost, () => firstContent);
		var secondToggle = new ToggleButton { IsChecked = true };
		var secondHost = new ContentControl();
		var secondContent = new DisposableControl();

		// Act
		disclosure.Open(secondToggle, secondHost, () => secondContent);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(firstContent.IsDisposed, Is.True);
			Assert.That(firstHost.Content, Is.Null);
			Assert.That(firstToggle.IsChecked, Is.False);
			Assert.That(disclosure.IsOpen(firstToggle), Is.False);
			Assert.That(disclosure.IsOpen(secondToggle), Is.True);
			Assert.That(secondHost.Content, Is.SameAs(secondContent));
			Assert.That(secondContent.IsDisposed, Is.False);
		});
	}

	[AvaloniaTest]
	public void Open_SameToggle_ReusesOpenContent()
	{
		// Arrange
		var disclosure = new ChoiceDisclosure();
		var toggle = new ToggleButton { IsChecked = true };
		var host = new ContentControl();
		var content = new DisposableControl();
		var creations = 0;
		disclosure.Open(toggle, host, () =>
		{
			creations++;
			return content;
		});

		// Act
		disclosure.Open(toggle, host, () =>
		{
			creations++;
			return new DisposableControl();
		});

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(creations, Is.EqualTo(1));
			Assert.That(host.Content, Is.SameAs(content));
			Assert.That(content.IsDisposed, Is.False);
		});
	}

	[AvaloniaTest]
	public void Open_NullContent_ClosesPreviousAndUnchecksRequestedToggle()
	{
		// Arrange
		var disclosure = new ChoiceDisclosure();
		var firstToggle = new ToggleButton { IsChecked = true };
		var firstHost = new ContentControl();
		var firstContent = new DisposableControl();
		disclosure.Open(firstToggle, firstHost, () => firstContent);
		var secondToggle = new ToggleButton { IsChecked = true };
		var secondHost = new ContentControl();

		// Act
		disclosure.Open(secondToggle, secondHost, () => null);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(firstContent.IsDisposed, Is.True);
			Assert.That(firstToggle.IsChecked, Is.False);
			Assert.That(secondHost.Content, Is.Null);
			Assert.That(secondToggle.IsChecked, Is.False);
			Assert.That(disclosure.IsOpen(secondToggle), Is.False);
		});
	}

	[AvaloniaTest]
	public void Close_OpenDisclosure_DisposesContentAndUnchecksToggle()
	{
		// Arrange
		var disclosure = new ChoiceDisclosure();
		var toggle = new ToggleButton { IsChecked = true };
		var host = new ContentControl();
		var content = new DisposableControl();
		disclosure.Open(toggle, host, () => content);

		// Act
		disclosure.Close();

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(content.IsDisposed, Is.True);
			Assert.That(host.Content, Is.Null);
			Assert.That(toggle.IsChecked, Is.False);
			Assert.That(disclosure.IsOpen(toggle), Is.False);
		});
	}

	private sealed class DisposableControl : Control, IDisposable
	{
		public bool IsDisposed { get; private set; }

		public void Dispose() => IsDisposed = true;
	}
}
