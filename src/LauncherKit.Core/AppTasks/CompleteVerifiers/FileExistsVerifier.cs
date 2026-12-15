﻿namespace LauncherKit.Core.AppTasks.CompleteVerifiers;

/// <summary>A task is complete when all of its files exist.</summary>
internal sealed class FileExistsVerifier : IAppTaskCompleteVerifier
{
	private readonly IReadOnlyList<string> _paths;

	public FileExistsVerifier(IReadOnlyList<string> paths)
	{
		_paths = paths;
	}

	public ValueTask<bool> IsTaskComplete(CancellationToken cancellationToken) =>
		ValueTask.FromResult(_paths.All(File.Exists));
}