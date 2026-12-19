namespace LauncherKit.Core.Services;

/// <summary>The result of an operation run through <see cref="Abstractions.IDownloadServerFallback"/> and the server that produced it.</summary>
/// <param name="Result">The operation's result.</param>
/// <param name="Server">The server whose operation succeeded.</param>
/// <typeparam name="T">The operation's result type.</typeparam>
public readonly record struct DownloadServerResult<T>(T Result, DownloadServer Server);
