using System.Diagnostics.CodeAnalysis;
using LauncherKit.Core.Services.Abstractions;

namespace LauncherKit.Core.Services;

internal sealed class WindowsProcessSnapshotSource : IWindowsProcessSnapshotSource
{
	public IReadOnlyList<WindowsProcessEntry> GetProcessEntries() => WindowsProcessNative.GetProcessEntries();

	public WindowsProcessDetails? TryGetProcessDetails(int processId)
	{
		using var handle = WindowsProcessNative.TryOpenProcess(processId, WindowsProcessNative.ProcessQueryLimitedInformation);
		return handle is null ? null : WindowsProcessNative.TryGetDetails(handle);
	}

	[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
		Justification = "On success the opened handle's ownership transfers to SkyrimGameProcess, which disposes it; other paths dispose it in finally.")]
	public ISkyrimGameProcess? TryOpenGameProcess(int processId, DateTime expectedCreationTimeUtc, string expectedImagePath)
	{
		var handle = WindowsProcessNative.TryOpenProcess(processId,
			WindowsProcessNative.ProcessQueryLimitedInformation | WindowsProcessNative.Synchronize);
		if (handle is null)
		{
			return null;
		}

		try
		{
			var details = WindowsProcessNative.TryGetDetails(handle);
			if (details is not { } actual ||
				actual.CreationTimeUtc != expectedCreationTimeUtc ||
				!string.Equals(actual.ImagePath, expectedImagePath, StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}

			var game = new SkyrimGameProcess(new ProcessIdentity(processId, actual.CreationTimeUtc), handle);
			handle = null;
			return game;
		}
		finally
		{
			handle?.Dispose();
		}
	}
}
