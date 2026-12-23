using LauncherKit.Core.Services.Abstractions;

namespace LauncherKit.Core.Services;

internal interface IWindowsProcessSnapshotSource
{
	IReadOnlyList<WindowsProcessEntry> GetProcessEntries();

	WindowsProcessDetails? TryGetProcessDetails(int processId);

	ISkyrimGameProcess? TryOpenGameProcess(int processId, DateTime expectedCreationTimeUtc, string expectedImagePath);
}

internal readonly record struct WindowsProcessEntry(int ProcessId, int ParentProcessId, string ExecutableName);

internal readonly record struct WindowsProcessDetails(string ImagePath, DateTime CreationTimeUtc);
