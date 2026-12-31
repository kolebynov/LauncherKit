using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace LauncherKit.Desktop.Controls;

/// <summary>
/// Keeps at most one inline disclosure open in a choice step. Opening another toggle closes the previous one and clears
/// its host, so only the open disclosure holds content; callers create content lazily and closing detaches it.
/// </summary>
public sealed class ChoiceDisclosure
{
	private ToggleButton? _openToggle;
	private ContentControl? _openHost;

	public bool IsOpen(ToggleButton toggle)
	{
		ArgumentNullException.ThrowIfNull(toggle);
		return ReferenceEquals(_openToggle, toggle);
	}

	public void Open(ToggleButton toggle, ContentControl host, Func<Control?> createContent)
	{
		ArgumentNullException.ThrowIfNull(toggle);
		ArgumentNullException.ThrowIfNull(host);
		ArgumentNullException.ThrowIfNull(createContent);
		if (ReferenceEquals(_openToggle, toggle))
		{
			return;
		}

		Close();
		if (createContent() is not { } content)
		{
			toggle.IsChecked = false;
			return;
		}

		_openToggle = toggle;
		_openHost = host;
		host.Content = content;
		// The new content has not been laid out yet; bring the disclosure into view once it has.
		Dispatcher.UIThread.Post(() =>
		{
			if (ReferenceEquals(_openHost, host) && host.Content is not null && host.IsAttachedToVisualTree())
			{
				host.BringIntoView();
			}
		}, DispatcherPriority.Background);
	}

	public void Close()
	{
		var toggle = _openToggle;
		var host = _openHost;
		_openToggle = null;
		_openHost = null;
		if (host is not null)
		{
			var content = host.Content;
			host.Content = null;
			(content as IDisposable)?.Dispose();
		}

		if (toggle is not null)
		{
			toggle.IsChecked = false;
		}
	}
}
