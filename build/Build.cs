using System;
using LauncherKit.Build;
using Nuke.Common.IO;

class Build : LauncherBuild
{
	public static int Main() => Execute<Build>(x => x.PublishLauncher);

	protected override string LauncherProjectName => "SampleLauncher.App";
	protected override string CollectorProjectName => throw new NotSupportedException("The sample launcher has no logs collector.");
	protected override string CollectorExecutableName => throw new NotSupportedException("The sample launcher has no logs collector.");
	protected override string FeedEditorProjectName => "LauncherKit.FeedEditor";
	protected override AbsolutePath ProductPropsFile => RootDirectory / "samples" / "SampleLauncher" / "SampleLauncher.Product.props";
	protected override AbsolutePath KitDirectory => RootDirectory;
}
