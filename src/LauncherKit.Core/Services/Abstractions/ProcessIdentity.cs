namespace LauncherKit.Core.Services.Abstractions;

/// <summary>
/// Identifies a started process by its process ID and UTC creation time, so a reused process ID is not mistaken for
/// the original process.
/// </summary>
public readonly record struct ProcessIdentity(int ProcessId, DateTime CreationTimeUtc);
