# LauncherKit

LauncherKit is the reusable core of Windows desktop launchers for Skyrim Special Edition modpacks managed by Mod Organizer 2. A consumer adds its product identity, views and branding; the kit supplies everything else:

- **Feed-driven installs and updates.** Modpacks, modpack patches, mods grouped into feed-defined categories (e.g. graph packs and optional mods), install components and launcher updates come from a JSON feed (`feedV13.json`) served over HTTP from a main server with a proxy fallback.
- **Task queue.** Installs run as dependency-aware task graphs with progress, resume and cancellation. Downloads are resumable and multi-part with hash checks; a file storage tracks every download.
- **Installation steps.** 7-Zip extraction and FOMOD installers, Mod Organizer profile, mod list and plugin management, and backups that let installed mods be rolled back and uninstalled.
- **Accounts and analytics.** Discord account linking (OAuth with PKCE) with role-based beta access, beta codes, and anonymous installation analytics.
- **Desktop.** Avalonia view models and the application host, with localized default texts.
- **Tools.** A logs collector, a feed editor (Blazor Server, Cloudflare R2), a per-user WiX installer and setup bundle, a Cloudflare Analytics Worker, NUKE build targets and development automation.

Contributor rules and detailed contracts are in [AGENTS.md](AGENTS.md).

## Repository layout

| Path | Contents |
|---|---|
| `src/LauncherKit.Infrastructure` | Product identity options, filesystem, registry and logging primitives. |
| `src/LauncherKit.Core` | Feed, update selection, downloads, storage, tasks, Mod Organizer, FOMOD, backups, persistence, OAuth/Discord, analytics. |
| `src/LauncherKit.Desktop` | Avalonia desktop layer: view models, typed presentation facts, default localized texts (`DesktopStrings`), the `LauncherKitApp`/`LauncherKitProgram` host, view locator, converters, controls and platform services. |
| `src/LauncherKit.LogsCollector.Core` | Logs collector engine and console runner. |
| `src/LauncherKit.ProductIdentity.Generator` | Source generator that turns the consumer's product props into a `ProductIdentity` class. |
| `src/LauncherKit.Build` | NUKE build base (`LauncherBuild`). |
| `src/LauncherKit.FeedEditor` | Feed editor web app. |
| `src/LauncherKit.DevAutomation` | Development-only UI automation API ([docs/dev-automation.md](docs/dev-automation.md)). |
| `src/LauncherKit.ConsoleHelper` | Developer console tool: beta code hashes, file SHA-256, test downloads. |
| `msbuild/LauncherKit.Product.props` | Imported by the consumer's product props; wires the identity generator. |
| `installer/` | Shared WiX MSI (`LauncherKit.Installer.props`, `Package.wxs`) and Burn setup bundle (`Bundle/`). |
| `fomod-installer/` | FOMOD script engine. |
| `workers/analytics/` | Cloudflare Analytics Worker code and tests. |
| `scripts/` | Python sandbox, automation client and feed editor development tools. |
| `samples/SampleLauncher` | Sample launcher in `LauncherKit.sln` for local smoke runs of the setup, feed and downloads ([docs/sample-launcher.md](docs/sample-launcher.md)). |
| `tests/` | NUnit tests, one project per production project. |

## Requirements

- Windows x64 with the .NET 11 SDK (prerelease while needed). The public API uses C# preview features (`union`, `closed record`, `extension` members), so consumers set `LangVersion=preview`, which the kit's `Directory.Build.props` does.
- Desktop projects target `net11.0-windows`; the NUKE build targets `net10.0`.
- Avalonia 12.2.x, pinned in `Directory.Packages.props`.
- For NativeAOT publish: the MSVC linker and Windows SDK (Visual Studio "Desktop development with C++" workload or the Build Tools).
- For the installer: nothing to install. WiX 7 is restored from NuGet, and the projects accept the WiX 7 Open Source Maintenance Fee EULA (`AcceptEula=wix7`).
- For the Analytics Worker: Node.js and npm.

## Setting up a consumer

The kit is consumed as source: add it as a Git submodule at `kit/` and reference its projects and props by path. The NUKE build expects that path unless the consumer's `Build` overrides `KitDirectory`. No NuGet packages are published.

```powershell
git submodule add <LauncherKit repository URL> kit
git submodule update --init --recursive
```

Update the kit later with `git submodule update --remote kit` and commit the new pointer.

A consumer repository typically looks like this (names are examples):

```text
global.json
Directory.Build.props
Directory.Packages.props
MyLauncher.Product.props
MyLauncher.sln
kit/                          LauncherKit submodule
build/                        NUKE host (_build.csproj, Build.cs) + build.ps1/build.sh
src/MyLauncher.App/           launcher executable: App, views, assets, appsettings.json
src/MyLauncher.LogsCollector/ logs collector executable
src/MyLauncher.Installer/     MSI layout project
```

### 1. SDK and shared build settings

`global.json`:

```json
{
	"sdk": {
		"version": "11.0",
		"rollForward": "latestMinor",
		"allowPrerelease": true
	}
}
```

`Directory.Build.props` imports the kit's compiler policy: nullable, implicit usings, latest analyzers, warnings as errors, and the NativeAOT satellite resource fix.

```xml
<Project>
	<Import Project="kit/Directory.Build.props"/>
</Project>
```

`Directory.Packages.props` imports the kit's central package versions and adds the consumer's own packages:

```xml
<Project>
	<Import Project="kit/Directory.Packages.props"/>
	<ItemGroup>
		<PackageVersion Include="FluentAvaloniaUI" Version="3.1.0"/>
	</ItemGroup>
</Project>
```

### 2. Product props

One props file defines the product's whole identity. The launcher, the logs collector, the installer and the build all read it. The kit has no default names: a missing or blank value fails the build with `LKPI001`. The build edition is selected separately from identity with `LauncherEdition` (MSBuild `-p:LauncherEdition=Community` or NUKE `--launcher-edition Community`), defaults to `Standard`, and accepts only `Standard` or `Community`; an unknown value fails the build (`LKPI002` from the generator and an MSBuild error). It is not persisted identity.

```xml
<Project>
	<PropertyGroup>
		<VersionPrefix>1.0.0</VersionPrefix>
		<LauncherProductNamespace>MyLauncher</LauncherProductNamespace>
		<LauncherSkyrimDataDirectoryName>.MyLauncher</LauncherSkyrimDataDirectoryName>
		<LauncherLocalDatabaseFileName>mylauncher.db</LauncherLocalDatabaseFileName>
		<LauncherOAuthTokenEntropy>MyLauncher.OAuthToken</LauncherOAuthTokenEntropy>
		<LauncherEnvironmentVariablePrefix>MYLAUNCHER_</LauncherEnvironmentVariablePrefix>
		<LauncherAppExecutableName>MyLauncher.App.exe</LauncherAppExecutableName>
		<LauncherDisplayName>My Launcher</LauncherDisplayName>
		<LauncherUserAgentProduct>MyLauncher</LauncherUserAgentProduct>
		<LauncherModOrganizerDirectoryName>Mod Organizer</LauncherModOrganizerDirectoryName>
		<LauncherModpackProfileName>MyModpack</LauncherModpackProfileName>
		<LauncherModpackVersionFile>Mod Organizer/mods/MyModpack/version.txt</LauncherModpackVersionFile>
		<LauncherUserModsSeparator>USER MODS</LauncherUserModsSeparator>
		<LauncherRequiredSkyrimVersion>1.5.97.0</LauncherRequiredSkyrimVersion>
		<LauncherRegistryKey>HKEY_CURRENT_USER\Software\My Team\My Launcher</LauncherRegistryKey>
	</PropertyGroup>
	<PropertyGroup>
		<LauncherManufacturer>My Team</LauncherManufacturer>
		<LauncherInstallerPackageId>MyTeam.MyLauncher</LauncherInstallerPackageId>
		<LauncherInstallerBundleId>MyTeam.MyLauncher.Bundle</LauncherInstallerBundleId>
		<LauncherInstallerOutputName>MyLauncher</LauncherInstallerOutputName>
		<LauncherIconFile>$(MSBuildThisFileDirectory)src\MyLauncher.App\Assets\favicon.ico</LauncherIconFile>
		<LauncherInstallerLogoFile>$(MSBuildThisFileDirectory)src\MyLauncher.Installer\Logo.png</LauncherInstallerLogoFile>
		<LauncherInstallerProject>$(MSBuildThisFileDirectory)src\MyLauncher.Installer\MyLauncher.Installer.wixproj</LauncherInstallerProject>
	</PropertyGroup>
	<Import Project="kit\msbuild\LauncherKit.Product.props"/>
</Project>
```

| Property | Meaning |
|---|---|
| `VersionPrefix` | Launcher version, compared with the feed's launcher versions. Keep it a literal: the build reads it as XML. NUKE `--version-suffix` adds a prerelease suffix. |
| `LauncherEdition` | Build edition: `Standard` (default when omitted) or `Community`. Chosen at build time via MSBuild or NUKE; unknown values fail the build. Not persisted identity. |
| `LauncherProductNamespace` | Namespace of the generated `ProductIdentity` class. |
| `LauncherSkyrimDataDirectoryName` | Launcher data directory inside the Skyrim directory (local database, backups). |
| `LauncherLocalDatabaseFileName` | Per-installation SQLite database in that directory. The global database in the launchers root is always `launcher.db`. |
| `LauncherOAuthTokenEntropy` | DPAPI entropy protecting stored OAuth tokens. |
| `LauncherEnvironmentVariablePrefix` | Prefix of configuration environment variables (`MYLAUNCHER_Urls__Feed__MainUrl`). |
| `LauncherAppExecutableName` | Launcher executable file name, used by the installer and logs collection. |
| `LauncherDisplayName` | Product name shown to users (window, shortcuts, Programs and Features). |
| `LauncherUserAgentProduct` | HTTP User-Agent product token. |
| `LauncherModOrganizerDirectoryName` | Mod Organizer directory inside the Skyrim directory. |
| `LauncherModpackProfileName` | Mod Organizer profile of the modpack. |
| `LauncherModpackVersionFile` | File, relative to the Skyrim directory, holding the installed modpack version: only the version string, with no line break. Modpack patches extract it from their archive when present, otherwise write the patch's feed version. |
| `LauncherUserModsSeparator` | Mod Organizer separator under which users' own mods are kept. |
| `LauncherRequiredSkyrimVersion` | `SkyrimSE.exe` version the launcher accepts. |
| `LauncherRegistryKey` | `HKEY_CURRENT_USER\...` key shared by the installer and the launcher. |
| `LauncherManufacturer` | Installer manufacturer. |
| `LauncherInstallerPackageId`, `LauncherInstallerBundleId` | WiX derives the MSI and bundle upgrade codes from these. |
| `LauncherInstallerOutputName` | Literal installer output name (`{name}`). The build copies the Standard setup/MSI to `out/{name}_{version}.exe`/`.msi` and the Community ones to `out-community/{name}-Community_{version}.exe`/`.msi` (or the `--artifacts-directory` root). Keep it a literal. |
| `LauncherIconFile`, `LauncherInstallerLogoFile` | Shortcut/Programs and Features icon and the 64x64 setup window logo. |
| `LauncherInstallerProject` | The consumer's MSI layout project (step 6). |

Every identity value except `VersionPrefix` and `LauncherEdition` (and the installer output, icon, layout and customization properties) is persisted identity. Changing one strands existing installations, databases, linked accounts or upgrades, so a change needs a migration.

Each C# project that imports the product props gets a generated `{LauncherProductNamespace}.ProductIdentity` class: a string constant per identity value, the typed `Edition` constant (`LauncherEdition.Standard` or `LauncherEdition.Community`) and `CreateOptions()`, which builds the `LauncherProductOptions` the kit requires through `LauncherProductOptions.Builder` and `Build()`. Besides the `Launcher*` values it carries `Version`, the SDK's effective build version (`VersionPrefix[-VersionSuffix]`, e.g. `1.25.0-beta.42`), which the desktop host logs at startup with the display name, and sets `Edition` on the options from `LauncherEdition`. Code building `LauncherProductOptions` by hand must use that builder and supply every required value, including `Version`; `Builder.Edition` defaults to `LauncherEdition.Standard`.

### 3. Launcher executable

The project imports the product props and references `LauncherKit.Desktop`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
	<Import Project="..\..\MyLauncher.Product.props"/>
	<PropertyGroup>
		<OutputType>WinExe</OutputType>
		<PublishAot>true</PublishAot>
		<!-- Required: SDK 11's optimized AOT publish drops Avalonia resources and compiled XAML. -->
		<UseOptimizedPublish>false</UseOptimizedPublish>
		<AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>
		<ApplicationManifest>app.manifest</ApplicationManifest>
		<ApplicationIcon>Assets\favicon.ico</ApplicationIcon>
	</PropertyGroup>
	<ItemGroup>
		<AvaloniaResource Include="Assets\**"/>
		<None Update="appsettings.json" CopyToOutputDirectory="PreserveNewest"/>
		<!-- Serilog cannot capture objects as structures after trimming. -->
		<RuntimeHostConfigurationOption Include="Serilog.Capturing.IsStructureValueSupported" Value="false" Trim="true"/>
	</ItemGroup>
	<ItemGroup>
		<PackageReference Include="Avalonia"/>
		<PackageReference Include="Avalonia.Desktop"/>
		<PackageReference Include="CommunityToolkit.Mvvm"/>
		<PackageReference Include="Microsoft.Extensions.DependencyInjection"/>
		<PackageReference Include="R3Extensions.Avalonia"/>
	</ItemGroup>
	<ItemGroup>
		<ProjectReference Include="..\..\kit\src\LauncherKit.Desktop\LauncherKit.Desktop.csproj"/>
	</ItemGroup>
	<!-- Development automation, compiled in only with -p:EnableDevAutomation=true (never by PublishLauncher). -->
	<PropertyGroup Condition="'$(EnableDevAutomation)' == 'true'">
		<DefineConstants>$(DefineConstants);DEV_AUTOMATION</DefineConstants>
	</PropertyGroup>
	<ItemGroup Condition="'$(EnableDevAutomation)' == 'true'">
		<ProjectReference Include="..\..\kit\src\LauncherKit.DevAutomation\LauncherKit.DevAutomation.csproj"/>
	</ItemGroup>
</Project>
```

The NativeAOT publish fails on any trim/AOT warning. When a third-party package's remaining warnings have been checked by hand, collapse only that assembly's warnings with a `CollapseCheckedThirdPartyTrimWarnings` target (`TrimmerSingleWarn` on its `ResolvedFileToPublish` items, `TrimmerSingleWarn=false` and `NoWarn` `IL2104;IL3053` on the project). Re-check the warnings when updating that package.

`Program.cs`:

```csharp
using Avalonia;
using LauncherKit.Desktop;

namespace MyLauncher.App;

sealed class Program
{
	[STAThread]
	public static int Main(string[] args) => LauncherKitProgram.Run<App>(args, ProductIdentity.CreateOptions());

	// Used by the Avalonia designer.
	public static AppBuilder BuildAvaloniaApp() => LauncherKitProgram.BuildAvaloniaApp<App>(ProductIdentity.CreateOptions());
}
```

`App` derives from `LauncherKitApp`, which owns logging, configuration, kit service registrations, the application scope, localization, the view locator, scope reloads and disposal:

```csharp
public sealed class App : LauncherKitApp
{
	// Must be written in the class named by App.axaml's x:Class.
	protected override void LoadXaml() => AvaloniaXamlLoader.Load(this);

	// Values compiled in rather than shipped in appsettings.json; files and environment variables override them.
	protected override IEnumerable<KeyValuePair<string, string?>> GetInMemoryConfiguration() =>
	[
		new("App:Language", "en"),
		new("Urls:Feed:BearerToken", "<feed server token>"),
		new("Urls:Analytics:BearerToken", "<analytics token>"),
	];

	protected override void ConfigureServices(LauncherKit.Core.AppBuilder builder)
	{
		var services = builder.Services;
		services.AddSingleton<ILaunchersRootDirectoryManager>(sp => new MyLaunchersRootDirectoryManager(true,
			sp.GetRequiredService<IFileSystemUtils>(), sp.GetRequiredService<IRegistryManager>(),
			sp.GetRequiredService<IOptions<LauncherProductOptions>>().Value));
		services.AddSingleton<IViewRegistry, MyViewRegistry>();
		services.AddScoped<MainWindowViewModelBase, MainWindowViewModel>();
		services.AddSingleton<INotificationManagerProvider>(sp =>
			(MainWindow)sp.GetRequiredService<IAvaloniaApplicationLifetime>().RequiredMainWindow);
		services.AddSingleton<IDialogService, MyDialogService>();
		// Views, dialogs and other consumer services.
	}

	// Creates the main window from Services once the scope exists.
	protected override IMainView CreateMainView() => new MainWindow(/* dependencies from Services */);
}
```

`App` must also implement `CreateMainView`, which creates the main window (an `IMainView`) from `Services` once the scope exists; the kit publishes it as `IAvaloniaApplicationLifetime.MainWindow` and then sets its data context. Publishing raises `PropertyChanged(MainWindow)` (the window is assigned, not yet opened; `MainWindowOpened` signals opening), on which the kit's global initializers restore its state, install the navigation guard and attach close handling; a consumer `IGlobalInitializer` can do window setup the same way.

Optional hooks:
- `BeforeConfiguration`: runs before the configuration is read, e.g. to migrate files.
- `OnServicesBuilt`: runs after the services and the current scope are created and the kit's localization is configured, before the main window is created; also runs in the Avalonia previewer.
- `StartDesktopServices`: starts services that need the desktop lifetime, e.g. `DevAutomationServer.Start` under `DEV_AUTOMATION`.

The consumer must register:

| Service | Contract |
|---|---|
| `ILaunchersRootDirectoryManager` | A `LaunchersRootDirectoryManager` subclass describing the installation layout (step 5). |
| `IViewRegistry` | Maps each kit or consumer view model to its view; throws for unknown models. `ViewLocator` uses it. |
| `MainWindowViewModelBase` (scoped) | The consumer's main window model: pages, navigation, setup-versus-home selection (show `FirstSetupViewModel` only when `IsRequired`, i.e. it has steps). Kit page view models (`HomeViewModel`, `FirstSetupViewModel`, `SettingsViewModel`, `DownloadsViewModel`, `ModCategoriesViewModel`, `AppTaskQueueViewModel`, ...) are resolved from the scope. `HomeViewModel.ModCategoriesViewModel` lists a `ModCategoryViewModel` per feed category; the consumer registers a view for `ModCategoryViewModel` and activates each category only while its section is shown. |
| `IMainView` | Not a DI registration: `CreateMainView` supplies the main window; it must derive from Avalonia `Window`, with any base class. |
| `IDialogService` (`LauncherKit.Desktop.Services`, singleton) | `ShowYesNoConfirmation(header, message, defaultToNo, cancellationToken)`: a yes/no question, closed unanswered (returning `false`) when the token is cancelled. The kit's main-window close confirmation uses it; the consumer may extend the interface with its own dialogs and register the implementation under both. |

View models expose typed facts and act directly. Views own the wording, confirmations, dialogs, notifications and file pickers, and pass collected input as command parameters. Resolve the registered `IFolderPicker` and call its `PickFolderAsync(TopLevel, title)` extension (`LauncherKit.Desktop.Extensions.FolderPickerExtensions`) for folder pickers, or the registered `IFilePicker` and its `PickFileAsync(TopLevel, title, filterName, pattern)` extension (`FilePickerExtensions`) for single-file pickers, so Windows uses the native `IFileDialog` wrapper without Avalonia's post-close delay. Use compiled bindings, and use `ObjectConverters.IsNull`/`IsNotNull` (never `!obj`) to bind visibility to whether an object is null. AGENTS.md "Desktop contract" lists all the rules.

#### Closing the main window

The kit attaches its `Closing` handler to the main window. Application/OS shutdown and owner closing close at once. When the user closes the window, the close is cancelled and the current scope's `IAppCloseHandler`s (`LauncherKit.Desktop.Services`, `Handle(Window mainWindow)`) run in registration order; the window closes when none returns `CannotClose`. A failing handler is logged and skipped, and close requests while handlers run are ignored. The kit registers two handlers: the scoped pending-tasks confirmation (with unfinished tasks it asks through `IDialogService`, `DesktopStrings` `PendingTasksCloseTitle`/`PendingTasksCloseMessage`, "No" by default, and the question closes itself and allows the close once the queue empties) and the singleton window-state save into `AllSettings.Window` (nothing when minimized; a maximized window keeps its saved normal bounds). Consumers add their own with `AddScoped<IAppCloseHandler, ...>()` (or singleton). The kit also restores the saved size, position and maximized state before showing the main window, so consumer windows handle neither.

#### Single instance and launch handling

One launcher runs per product (`LauncherProductOptions.RegistryKey`), Windows user and interactive session; a later launch forwards its arguments and working directory to the running launcher one-way and best effort, lets it take the foreground and exits with `0`. To act on launches (for example a file to open), register scoped `ILaunchHandler`s with `services.AddLaunchHandler<THandler>()`: on the UI thread after the main window opens, each, in registration order, receives a `LaunchContext` for the launch that started the launcher (`IsFirstLaunch`) and for each later launch. The kit registers its own handler first, which restores and activates the main window for every relaunch. See [single instance](docs/single-instance.md) for the election, protocol, limits and a full example.

#### Notifications

The kit registers `INotificationService` (`LauncherKit.Desktop.Services`, singleton). `Show(AppNotification)` may be called from any thread and before the main window opens: operations are marshalled to the UI thread, and toasts submitted before the window opens wait in call order until it opens. `Close(AppNotification)` removes a matching pending toast by instance or closes a visible one; a toast otherwise stays until the user clicks it. Delivered toasts belong to the manager (the service keeps no history of them), so a toast dismissed by the user or evicted by the manager is not retained. It shows toasts only when the consumer registers an `INotificationManagerProvider`, usually its main window: its `WindowNotificationManager` is resolved once on the first delivery after the window opened, so the service never creates the window, and must be created with the window, because a manager whose template is not applied yet drops the first toast. Without a provider, `Show` and `Close` do nothing, and disposing the service discards outstanding work. The kit ships no toast template: add an application-wide `DataTemplate` for `AppNotification` (`Title`, optional `Message`, `IsInProgress`), because the manager lives in the window's adorner layer. View models never use the service; views and initializers do. The kit's `FeedLoadNotificationsInitializer` uses it to show feed loading progress and load errors in every launcher (texts `FeedLoading`, `FeedLoadFailed` and `FeedUnavailableFeatures` in `DesktopStrings`, overridable like other kit texts).

#### Game environment

Mod Organizer requests administrator rights when opened on its own or when starting Skyrim's root `skse64_loader.exe`. This also lets players start Skyrim from Mod Organizer. Tools such as BethINI and automatic refreshes do not request elevation. Refreshes use the Windows command processor so Mod Organizer does not need to start a helper from the launcher's installation directory.

Programs started through `CreateRunGameTask` get the environment variables of every registered `IGameEnvironmentProvider` (`LauncherKit.Core`, `GetEnvironment(GameLaunch, CancellationToken)`, read right before the start; the kit registers none), e.g. the player's identity for the game's plugins. Shell execution cannot pass variables directly, so a non-empty environment is set by a hidden `cmd.exe` that runs Mod Organizer with the same elevation policy. Launches without variables start Mod Organizer directly. Names must be unique across providers, and names and values must not contain quotes, percent signs or line breaks.

```csharp
services.TryAddEnumerable(ServiceDescriptor.Singleton<IGameEnvironmentProvider, PlayerTokenProvider>());
```

#### First setup steps

`FirstSetupViewModel` routes through the steps of every registered `ISetupStepProvider`, in ascending `Order`. The kit registers providers for the language, the Skyrim directory, the data directory and the download server check. The language step (`en`/`ru`, no operating-system option) appears until `App:Language` holds one of them, so set `App:Language` in `GetInMemoryConfiguration()` to fix the language and skip it. The download server check tries the main server first on every attempt and the proxy only after a main server failure; a proxy-only success is reported as `CheckAvailabilityStatus.ProxySuccess` (`CheckAvailabilityViewModel.IsProxySuccess`) and still counts as available and finishable, with `CanRetry` true after a proxy success or failure. Leaving the availability view cancels a running check, and a return starts a new check immediately; a cancelled check cannot change the preferred server or overwrite a newer result. To add a step, derive from `SetupStepViewModel`: validate and apply your input to `FirstSetupContext.Settings`, then call `GoNext()`. Map the step to a view in your `IViewRegistry`, and register a provider:

```csharp
public sealed class TermsSetupStepProvider(ITermsStore terms) : ISetupStepProvider
{
	public int Order => SetupStepOrder.SkyrimDirectory - 50; // before the Skyrim directory

	public IEnumerable<SetupStepViewModel> CreateSteps(FirstSetupContext context) =>
		terms.IsAccepted ? [] : [new TermsSetupStepViewModel(terms)];
}

services.TryAddEnumerable(ServiceDescriptor.Scoped<ISetupStepProvider, TermsSetupStepProvider>());
```

A provider returns no steps when its settings are complete. The setup is shown only while some provider returns a step. Moving past the last step saves the settings and sets `State` to `Finished`. The application scope belongs to the Skyrim directory and is replaced only when `App:SkyrimDirectory` changes, so a setup that sets it gets a new scope with the consumer's normal pages; after a setup that does not, the consumer replaces the setup page itself on `Finished`.

Both editions reject a chosen Skyrim directory whose `SkyrimSE.exe` has another version than `LauncherProductOptions.RequiredSkyrimVersion` (`LauncherRequiredSkyrimVersion`): the Skyrim setup step and `SettingsViewModel.SaveSettings` reject a different version with the localized error (keeping the step or unsaved edits). Standard accepts a folder without `SkyrimSE.exe` as an installation target and appends the `Skyrim` suffix to a selected non-Skyrim folder. In the Community edition (`LauncherEdition.Community`), the Skyrim directory must already contain `SkyrimSE.exe` with exactly the required version: the setup step and Settings also reject a missing executable, and the directory browser does not append the `Skyrim` suffix to a selected folder. Configured directory preparation does not check the executable in either edition, so a saved directory with a wrong or (in Community) missing executable opens Home normally and stays set; `DirectoryNotificationsInitializer` checks the saved directory once at startup and warns for a wrong version in both editions and for a missing executable only in Community. In both editions, the installation is checked again before modpack, reinstall, patch, component and launch tasks (including tools) run, leaving a failed task queued so Retry re-checks it after the installation is fixed; Standard's missing-game installation task also rejects an incompatible `SkyrimSE.exe` before downloading and again after downloading before extracting, so it never overwrites a wrong installation. The Community edition never downloads the feed's `SkyrimDownloadInfo` archive.

#### Localization

`DesktopStrings` provides English and Russian default texts for kit facts (tasks, errors, choices). To override or add texts, put `Localization/LauncherKit/DesktopStrings.resx` (plus culture files such as `DesktopStrings.ru.resx`) in the launcher project. The resource name must be `{assembly name}.Localization.LauncherKit.DesktopStrings`. Each culture looks up the consumer's resources first, then the kit's. `App:Language` selects the culture.

### 4. Configuration

The configuration is read in this order, each source overriding the previous: `GetInMemoryConfiguration()`, `appsettings.json` and `appsettings.override.json` from the launcher's working directory (the user's settings, written by the launcher), then environment variables with `LauncherEnvironmentVariablePrefix`.

```json
{
	"Feed": { "FeedPath": "feedV13.json" },
	"Urls": {
		"Feed": { "MainUrl": "https://feed.example.com", "ProxyUrl": "https://proxy.feed.example.com" },
		"Analytics": { "MainUrl": "https://analytics.example.com", "ProxyUrl": "https://proxy.analytics.example.com" }
	},
	"Discord": { "ClientId": "<application id>", "GuildId": "<server id>", "RedirectPort": 53134 }
}
```

- `Urls:<key>` needs `MainUrl`; `ProxyUrl` (a fallback server) and `BearerToken` are optional. With a proxy, a request that fails because of the server is retried once on the other server, which then stays preferred for the run; the availability check instead tries `MainUrl` first every time and makes the server that works preferred. Without one, requests go to `MainUrl` only.
- The feed is `{Urls:Feed}/{Feed:FeedPath}`; the downloads, logos and changelogs it references are paths on the same server (the bucket root). Edit it with the feed editor.
- `Discord` is optional: without `Discord:ClientId`, `SettingsViewModel.DiscordIntegration` is null and the consumer hides Discord linking. The Discord application must be a public client with `http://127.0.0.1:{RedirectPort}/discord/callback` registered as a redirect URI.
- `Download`, `App` and `Window` hold user settings that the launcher writes to `appsettings.override.json`.

### 5. Installation layout

`LaunchersRootDirectoryManager` is abstract: the consumer decides where launchers are installed.

```csharp
public sealed class MyLaunchersRootDirectoryManager(
	bool useCurrentDirectory, IFileSystemUtils fileSystemUtils, IRegistryManager registryManager,
	LauncherProductOptions product)
	: LaunchersRootDirectoryManager(useCurrentDirectory, fileSystemUtils, registryManager, product)
{
	// The launcher runs from a subdirectory of the launchers root.
	protected override string RootFromCurrentDirectory(string currentDirectory) =>
		Path.GetDirectoryName(currentDirectory) ?? currentDirectory;

	public override string? TryGetInstalledLauncherDirectory() => Path.Combine(Directory, "app");
}
```

The launcher passes `useCurrentDirectory: true`: the root comes from its working directory, so development, sandbox and copied launchers never touch an installed root. The logs collector passes `false`: the root is the `LaunchersRoot` registry value that the installer writes. The launchers root holds `launcher.db`, `Tools\` and other launcher-wide state; it must match the installer layout in step 6.

### 6. Installer

The kit builds a per-user MSI (no UAC) and a Burn setup bundle from the product props. The consumer supplies only the layout project named by `LauncherInstallerProject`. It is not part of the consumer solution; `PublishInstaller` builds it. `LauncherInstallerOutputName` stays the literal name used inside the WiX build; the build copies the Standard pair to `out/{name}_{version}.exe`/`.msi` and the Community pair to `out-community/{name}-Community_{version}.exe`/`.msi` (unless `--artifacts-directory` changes the root). Both editions use the same package and bundle IDs, layout, registry key and data directories, so one installs over the other rather than side by side.

```xml
<Project Sdk="WixToolset.Sdk/7.0.1">
	<Import Project="..\..\MyLauncher.Product.props"/>
	<Import Project="..\..\kit\installer\LauncherKit.Installer.props"/>
</Project>
```

`Layout.wxs` in the same project defines the `LAUNCHERSROOT` (launchers root) and `LAUNCHERDIR` (launcher files) directories. It may add components to the `Launcher` feature with `FeatureRef`.

```xml
<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">
	<Fragment>
		<StandardDirectory Id="LocalAppDataFolder">
			<Directory Id="LAUNCHERSROOT" Name="MyLauncher">
				<Directory Id="LAUNCHERDIR" Name="app" />
			</Directory>
		</StandardDirectory>
	</Fragment>
</Wix>
```

The package and bundle provide:
- Start menu and desktop shortcuts, chosen on the setup's Install page and kept across upgrades.
- Closing a running launcher before installing, and starting the launcher after install.
- The registry values the launcher and logs collector read.
- A "remove all data" option when uninstalling, which deletes the launchers root and the registered download and temp folders.

To let the user choose the install folder, set `LauncherInstallerDefaultFolder` in the product props to the layout's default root as a formatted path, e.g. `<LauncherInstallerDefaultFolder>[LocalAppDataFolder]Programs\MyLauncher</LauncherInstallerDefaultFolder>`. The setup then has an Options button with a folder page starting from it (`<setup>.exe /quiet InstallFolder=D:\Games\MyLauncher` on the command line; `msiexec /i <package>.msi LAUNCHERSROOT=...` for the MSI alone). Once a launcher is installed its folder is kept: the Options button is hidden and upgrades stay in the installed root. Because the chosen folder may hold other files, "remove all data" then deletes only the launcher directory, `Tools\` and `launcher.db`, and the root only if it is left empty. Without the property the root is the layout's fixed folder and the setup shows no folder choice.

The setup window is in Russian (`installer/Bundle/Theme.ru-ru.wxl`).

The bundle version is `VersionPrefix[-VersionSuffix]` and is shown in Programs and Features. Burn refuses to install an older setup over a newer one. The launcher offers only newer versions from the feed, so this only affects a manually run older setup. A launcher update downloads the setup from the feed, starts it with `/passive` and exits; the setup restarts the launcher.

### 7. Logs collector

A console executable importing the product props and referencing `LauncherKit.LogsCollector.Core`. It shares the root directory manager source with the launcher (for example through a linked `Compile` item).

```csharp
await LogsCollectorRunner.Run(
	static (fileSystemUtils, registryManager) =>
		new MyLaunchersRootDirectoryManager(false, fileSystemUtils, registryManager, ProductIdentity.CreateOptions()),
	static error => $"Log collection failed: {error.Message}",
	"Done, press any key...");
```

It writes the launcher and SKSE logs into `collected_logs.zip` in the current directory (Mod Organizer logs need a Mod Organizer directory, which the console runner does not have; the launcher's in-app collection passes the configured one). Both add `system-info.txt`: OS version and architecture, CPU model and active logical processors, DXGI graphics adapters, physical memory, commit (virtual memory), page files (volume and sizes only, never their paths) and the size and free space available to the current user of local fixed and removable drives. A section that cannot be read shows `Unavailable` without affecting the rest of the archive. Custom hosts using `LogsCollector` directly get the report only when they pass an `ISystemInfoProbe` (the kit's `WindowsSystemInfoProbe`).

### 8. Build

The NUKE host (`build/_build.csproj`, referencing `kit/src/LauncherKit.Build/LauncherKit.Build.csproj`) derives from `LauncherBuild`:

```csharp
class Build : LauncherBuild
{
	public static int Main() => Execute<Build>(x => x.PublishInstaller, x => x.PublishConsoleCollector);

	protected override string LauncherProjectName => "MyLauncher.App";
	protected override string CollectorProjectName => "MyLauncher.LogsCollector";
	protected override string CollectorExecutableName => "LogsCollector";
	protected override string FeedEditorProjectName => "LauncherKit.FeedEditor";
	protected override AbsolutePath ProductPropsFile => RootDirectory / "MyLauncher.Product.props";
}
```

| Target | Result |
|---|---|
| `PublishLauncher` | NativeAOT launcher in `<artifacts>/publish/Launcher`, with development automation disabled; forwards `--launcher-edition` as MSBuild `LauncherEdition`. |
| `CleanLauncherSymbols` | Removes `.pdb` files from the launcher output. |
| `PublishInstaller` | `<artifacts>/{name}[-Community]_{version}.exe` (setup) and `.msi`. |
| `PublishConsoleCollector` | NativeAOT logs collector in `<artifacts>/`. |
| `PublishConsoleHelper` | `LauncherKit.ConsoleHelper`. |
| `PublishFeedEditor` | Self-contained feed editor in `<artifacts>/FeedEditor-{runtime}`, built with `LauncherProductProps` from `ProductPropsFile` so its MCP guidance includes `feed:product`. |
| `Test` | All tests, with TRX and coverage in `<artifacts>/test-results`. |
| `Clean` | Deletes the selected edition's `<artifacts>` root. |

`--launcher-edition Standard|Community` selects the build edition (default `Standard`; an unknown value fails the build). `--artifacts-directory <path>` overrides the edition's default artifact root: `out/` for Standard and `out-community/` for Community. The separate roots mean `Clean` deletes only its own output and Standard and Community builds can coexist in the working tree. `LauncherInstallerOutputName` remains literal; only the final Community artifact names add `-Community`.

```powershell
.\build.ps1                              # default targets (Standard, out/)
.\build.ps1 PublishLauncher
.\build.ps1 PublishInstaller --launcher-edition Community   # out-community/{name}-Community_{version}.exe/.msi
.\build.ps1 --version-suffix beta.42     # prerelease: 1.0.0-beta.42
```

### 9. Feed, feed editor and analytics

- **Feed.** `feedV13.json` lists launcher releases (`Launchers`: unique `Version`, shared `ChangelogPath` and `SupportsNewModpackVersions`, and a required `Downloads` object keyed by the exact edition names `Standard`/`Community` with one or both `DownloadInfo` entries; the running product edition selects only its own download and never falls back to another edition), modpacks and their patches and changelogs, install components (`ModChoice`: one of listed mods or none, with an optional per-component default and optional localized `Description` per option; `Mod`: install/skip one mod with a required `DefaultChoice`: `Nothing`, `Install`, or `NotInstall`), prerequisites, ordered mod categories (`ModCategories`: `Id`, localized `Title`, optional inline Markdown `Description`, `IsExclusive`) and mods (`Mods`, each with a `CategoryId`, `IsDiscontinued` and `RequiresNewGame`). A mod not yet updated for the installed modpack shows the `ModNotUpdated` text, which consumers can override. Text is localized with a required `DefaultLanguage`. Downloads carry SHA-256 hashes, and install steps are declarative (`installMod`, `extractArchive`, `removeFileSystemItem`, `mergePlugins`, ...); later steps can depend on what the user picked in a `selectChoices` dialog. `SkyrimDownloadInfo` stays required, while the Community edition never downloads that archive. The C# contracts are in `src/LauncherKit.Core/Feed`.
- **Feed editor.** Edits the feed stored in a Cloudflare R2 bucket; each user signs in with their own R2 credentials. The consumer supplies its bucket as `R2:ServiceUrl` and `R2:BucketName` (`R2:FeedKey` defaults to `feedV13.json`), e.g. as `R2__ServiceUrl`/`R2__BucketName` environment variables. Run it with `dotnet run --project kit/src/LauncherKit.FeedEditor`, adding `-p:LauncherProductProps=<absolute path to product props>` to compile the product's MCP `feed:product` guidance; builds without the property stay generic. `PublishFeedEditor` passes `ProductPropsFile` automatically. In Docker, its `Dockerfile` builds from the consumer root with a `compose.yaml` and `.dockerignore` there; pass the relative product props as the `LauncherProductProps` build arg (never as an environment variable), or omit it for a generic image. Rebuild after changing product identity: the allowlisted facts are compiled in. The bucket needs CORS rules for direct uploads (see AGENTS.md).
- **Analytics.** `workers/analytics` receives the installation reports the launcher sends on every start. The consumer owns the Wrangler configuration (routes, dataset, secrets):

```powershell
cd kit/workers/analytics
npm ci
npm run deploy -- --config ../../../workers/analytics/wrangler.jsonc
```

## Developing the kit

```powershell
dotnet build LauncherKit.sln -c Debug   # static analysis: warnings are errors
dotnet test LauncherKit.sln -c Debug
.\build.ps1 Test --configuration Release              # NUKE: kit tests with TRX and coverage
.\build.ps1 PublishLauncher --configuration Release   # NUKE: AOT-publish the sample launcher
```

The kit builds and tests without a consumer. Changes that need a running launcher (UI, installs, AOT publish, installer) are exercised in a consumer whose `kit/` submodule points at the change, with the [dev automation](docs/dev-automation.md) sandbox. The first setup, feed loading and downloads can be checked earlier with the in-repository [sample launcher](docs/sample-launcher.md). Contributor rules, contracts and test conventions are in [AGENTS.md](AGENTS.md).
