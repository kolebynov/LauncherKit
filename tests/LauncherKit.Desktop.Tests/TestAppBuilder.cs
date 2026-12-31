using Avalonia;
using Avalonia.Headless;

namespace LauncherKit.Desktop.Tests;

public static class TestAppBuilder
{
	public static AppBuilder BuildAvaloniaApp() =>
		AppBuilder.Configure<Application>()
			.UseSkia()
			.UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
