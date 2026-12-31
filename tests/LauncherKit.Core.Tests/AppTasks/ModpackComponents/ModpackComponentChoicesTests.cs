using LauncherKit.Infrastructure;
using NuGet.Versioning;
using LauncherKit.Core.AppTasks;
using LauncherKit.Core.AppTasks.ModpackComponents;
using LauncherKit.Core.Choices;
using LauncherKit.Core.Feed;

namespace LauncherKit.Core.Tests.AppTasks.ModpackComponents;

[TestFixture]
public sealed class ModpackComponentChoicesTests
{
	[Test]
	public void Apply_GraphPackAndVoicesChosen_StoresChosenGraphPackTaskAndVoices()
	{
		// Arrange
		var fullTask = CreateAppTask("Full");
		var selection = new ModpackComponentsSelection();
		var sut = new ModpackComponentChoices(
			CreateOffer([new ModComponentOption("Lite", null, CreateAppTask("Lite"), []), new ModComponentOption("Full", null, fullTask, [])], CreateEnglishVoices([new DownloadInfo { S3Path = "voices.7z" }]), selection),
			_ => 0);

		// Act
		sut.Apply(
		[
			new ChoiceStepSelection { Step = sut.Steps[0], SelectedOptions = [sut.Steps[0].Options[1]] },
			new ChoiceStepSelection { Step = sut.Steps[1], SelectedOptions = [sut.Steps[1].Options[0]] },
		]);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(selection.InstallTasks.GetValueOrDefault("GraphPack"), Is.SameAs(fullTask));
			Assert.That((selection.InstallTasks.GetValueOrDefault("EnglishVoices") != null), Is.True);
		});
	}

	[Test]
	public void Apply_NoEnglishVoicesOffered_AsksOnlyGraphPackAndSkipsVoices()
	{
		// Arrange
		var selection = new ModpackComponentsSelection();
		var sut = new ModpackComponentChoices(
			CreateOffer([new ModComponentOption("Lite", null, CreateAppTask("Lite"), [])], null, selection),
			_ => 0);

		// Act
		sut.Apply([new ChoiceStepSelection { Step = sut.Steps[0], SelectedOptions = [sut.Steps[0].Options[0]] }]);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(sut.Steps.Select(x => x.Title?.Value), Is.EqualTo(new[] { new ChoiceText.Content("Графпак") }));
			Assert.That(selection.IsApplied, Is.True);
			Assert.That((selection.InstallTasks.GetValueOrDefault("EnglishVoices") != null), Is.False);
		});
	}

	[Test]
	public void Apply_NoGraphPacksOffered_AsksOnlyVoicesAndInstallsNoGraphPack()
	{
		// Arrange
		var selection = new ModpackComponentsSelection();
		var sut = new ModpackComponentChoices(CreateOffer([], CreateEnglishVoices([new DownloadInfo { S3Path = "voices.7z" }]), selection), _ => 0);

		// Act
		sut.Apply([new ChoiceStepSelection { Step = sut.Steps[0], SelectedOptions = [sut.Steps[0].Options[0]] }]);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(sut.Steps.Select(x => x.Title?.Value), Is.EqualTo(new[] { new ChoiceText.Content("Английская озвучка") }));
			Assert.That(selection.InstallTasks.GetValueOrDefault("GraphPack"), Is.Null);
			Assert.That((selection.InstallTasks.GetValueOrDefault("EnglishVoices") != null), Is.True);
		});
	}

	[Test]
	public void Apply_DefaultGraphPackUnavailable_ShowsReasonAndDefaultsToNothing()
	{
		// Arrange
		var selection = new ModpackComponentsSelection();
		selection.InstallTasks["GraphPack"] = CreateAppTask("Stale");
		selection.InstallTasks["EnglishVoices"] = CreateAppTask("StaleVoices");
		var sut = new ModpackComponentChoices(
			CreateOffer([new ModComponentOption("Lite", null, null, [], IsDefault: true), new ModComponentOption("Full", null, CreateAppTask("Full"), [])], CreateEnglishVoices([new DownloadInfo { S3Path = "voices.7z" }]), selection),
			_ => 0);

		// Act
		sut.Apply(sut.Steps
			.Select(step => new ChoiceStepSelection
			{
				Step = step,
				SelectedOptions = step.Options.Where(x => x.IsSelectedByDefault).ToArray(),
			})
			.ToArray());

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(sut.Steps.Select(x => x.SelectionMode),
				Is.EqualTo(new[] { ChoiceSelectionMode.ExactlyOne, ChoiceSelectionMode.ExactlyOne }));
			Assert.That(sut.Steps[0].Options.Select(x => x.Name.Value), Is.EqualTo(new object[] { new ChoiceText.Content("Lite"), new ChoiceText.Content("Full"), ChoiceText.NoneOption.Instance }));
			Assert.That(sut.Steps[0].Options.Select(x => x.UnavailableReason?.Value),
				Is.EqualTo(new object?[] { ChoiceText.UnavailableModNotUpdated.Instance, null, null }));
			Assert.That(sut.Steps[1].Options.Select(x => x.IsAvailable), Is.EqualTo(new[] { true, true }));
			Assert.That(selection.InstallTasks.GetValueOrDefault("GraphPack"), Is.Null);
			Assert.That((selection.InstallTasks.GetValueOrDefault("EnglishVoices") != null), Is.False);
		});
	}

	[Test]
	public void Apply_DefaultGraphPackAvailable_DefaultsToThatGraphPack()
	{
		// Arrange
		var liteTask = CreateAppTask("Lite");
		var selection = new ModpackComponentsSelection();
		var sut = new ModpackComponentChoices(
			CreateOffer([new ModComponentOption("Lite", null, liteTask, [], IsDefault: true), new ModComponentOption("Full", null, CreateAppTask("Full"), [])], CreateEnglishVoices([new DownloadInfo { S3Path = "voices.7z" }]), selection),
			_ => 0);

		// Act
		sut.Apply(sut.Steps
			.Select(step => new ChoiceStepSelection
			{
				Step = step,
				SelectedOptions = step.Options.Where(x => x.IsSelectedByDefault).ToArray(),
			})
			.ToArray());

		// Assert
		Assert.That(selection.InstallTasks.GetValueOrDefault("GraphPack"), Is.SameAs(liteTask));
	}

	[Test]
	public void Steps_SeveralDefaultGraphPacks_SelectsOnlyFirstAvailableByDefault()
	{
		// Arrange
		var sut = new ModpackComponentChoices(
			CreateOffer([
					new ModComponentOption("Lite", null, null, [], IsDefault: true),
					new ModComponentOption("Medium", null, CreateAppTask("Medium"), [], IsDefault: true),
					new ModComponentOption("Full", null, CreateAppTask("Full"), [], IsDefault: true),
				], CreateEnglishVoices([new DownloadInfo { S3Path = "voices.7z" }]), new ModpackComponentsSelection()),
			_ => 0);

		// Act
		var result = sut.Steps[0].Options.Select(x => x.IsSelectedByDefault);

		// Assert
		Assert.That(result, Is.EqualTo(new[] { false, true, false, false }));
	}

	[Test]
	public void Steps_DownloadingOptions_DescribeTotalDownloadSize()
	{
		// Arrange
		const long gigaByte = 1024L * 1024 * 1024;
		var part1 = new DownloadInfo { S3Path = "full1.7z" };
		var part2 = new DownloadInfo { S3Path = "full2.7z" };
		var voices = new DownloadInfo { S3Path = "voices.7z" };
		var voicesExtra = new DownloadInfo { S3Path = "voices-extra.7z" };
		var sizes = new Dictionary<DownloadInfo, long>
		{
			[part1] = 10 * gigaByte, [part2] = gigaByte / 2, [voices] = gigaByte / 2, [voicesExtra] = gigaByte / 4,
		};

		// Act
		var sut = new ModpackComponentChoices(
			CreateOffer([new ModComponentOption("Lite", "Слабая видеокарта", null, []), new ModComponentOption("Full", "Мощная видеокарта", CreateAppTask("Full"), [part1, part2])], CreateEnglishVoices([voices, voicesExtra]), new ModpackComponentsSelection()),
			x => sizes[x]);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(sut.Steps[0].Options.Select(x => x.Description.Value), Is.EqualTo(new object[]
			{
				new ChoiceText.ComponentOptionDescription("Lite", "Слабая видеокарта", null),
				new ChoiceText.ComponentOptionDescription("Full", "Мощная видеокарта", 10 * gigaByte + gigaByte / 2),
				new ChoiceText.Content(""),
			}));
			Assert.That(sut.Steps[1].Options.Select(x => x.Description.Value), Is.EqualTo(new object[]
			{
				new ChoiceText.ComponentOptionDescription("Английская озвучка", null, 3 * gigaByte / 4),
				new ChoiceText.Content(""),
			}));
		});
	}

	[Test]
	public void Steps_ModChoiceOffers_CopyFeedMarkdownPathToAvailableDisabledAndNoneOptions()
	{
		// Arrange
		var liteTask = CreateAppTask("Lite");
		var sut = new ModpackComponentChoices(
			CreateOffer([
					new ModComponentOption("Lite", "Слабая видеокарта", liteTask, [], IsDefault: true, FeedMarkdownPath: "Lite.md"),
					new ModComponentOption("Full", null, null, [], FeedMarkdownPath: "Full.md"),
				], CreateEnglishVoices([]), new ModpackComponentsSelection()),
			_ => 0);

		// Act
		var options = sut.Steps[0].Options;

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(options.Select(x => x.FeedMarkdownPath), Is.EqualTo(new[] { "Lite.md", "Full.md", null }));
			Assert.That(options.Select(x => x.IsAvailable), Is.EqualTo(new[] { true, false, true }));
			Assert.That(options[0].Description.Value, Is.EqualTo(new ChoiceText.ComponentOptionDescription("Lite", "Слабая видеокарта", 0)));
			Assert.That(sut.Steps[1].Options.Select(x => x.FeedMarkdownPath), Is.EqualTo(new[] { (string?)null, null }));
		});
	}

	[Test]
	public void Steps_ModChoiceOffers_CopyScreenshotPathsAndNoneOptionHasNone()
	{
		// Arrange
		var liteShots = new[] { "Shots/Lite1.png", "Shots/Lite2.jpg" };
		var fullShots = new[] { "Shots/Full.png" };
		var sut = new ModpackComponentChoices(
			CreateOffer([
					new ModComponentOption("Lite", null, CreateAppTask("Lite"), [], IsDefault: true, ScreenshotPaths: liteShots),
					new ModComponentOption("Full", null, null, [], ScreenshotPaths: fullShots),
				], CreateEnglishVoices([]), new ModpackComponentsSelection()),
			_ => 0);

		// Act
		var options = sut.Steps[0].Options;

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(options, Has.Count.EqualTo(3));
			Assert.That(options[0].ScreenshotPaths, Is.SameAs(liteShots));
			Assert.That(options[1].ScreenshotPaths, Is.SameAs(fullShots));
			Assert.That(options[2].ScreenshotPaths, Is.Null);
			Assert.That(sut.Steps[1].Options.Select(x => x.ScreenshotPaths), Is.All.Null);
		});
	}

	[Test]
	[SetUICulture("en-US")]
	public void Steps_DeclaredModComponent_UsesLocalizedFeedPromptAndStoresTaskUnderDeclaredId()
	{
		var task = CreateAppTask("Install_CustomMod");
		var selection = new ModpackComponentsSelection();
		var definition = new InstallComponent
		{
			Id = "CustomTextures",
			Kind = InstallComponentKind.Mod,
			ModName = "Custom Textures",
			DefaultChoice = ModComponentDefaultChoice.Nothing.Instance,
			Title = new LocalizedText { ["ru"] = "Текстуры", ["en"] = "Textures" },
			Description = new LocalizedText { ["ru"] = "Установить текстуры?", ["en"] = "Install textures?" },
			SupportedModpackVersion = VersionRange.All,
		};
		var sut = new ModpackComponentChoices(new ModpackComponentsOffer(
			[new ModpackComponentOffer(definition, [new ModComponentOption("Textures", null, task, [])])], selection), _ => 0);

		sut.Apply([new ChoiceStepSelection { Step = sut.Steps.Single(), SelectedOptions = [sut.Steps.Single().Options[0]] }]);

		Assert.Multiple(() =>
		{
			Assert.That(sut.Steps.Single().Title?.Value, Is.EqualTo(new ChoiceText.Content("Textures")));
			Assert.That(sut.Steps.Single().Subtitle?.Value, Is.EqualTo(new ChoiceText.Content("Install textures?")));
			Assert.That(selection.InstallTasks["CustomTextures"], Is.SameAs(task));
			Assert.That(selection.IsApplied, Is.True);
		});
	}

	[Test]
	public void Steps_ModWithNothingDefaultChoice_SelectsNeitherOption()
	{
		// Arrange
		var definition = Definition("EnglishVoices", InstallComponentKind.Mod, "Английская озвучка", 0,
			ModComponentDefaultChoice.Nothing.Instance);
		var offer = new ModpackComponentsOffer(
			[new ModpackComponentOffer(definition, [CreateEnglishVoices([new DownloadInfo { S3Path = "voices.7z" }])])],
			new ModpackComponentsSelection());

		// Act
		var sut = new ModpackComponentChoices(offer, _ => 0);

		// Assert
		Assert.That(sut.Steps.Single().Options.Select(x => x.IsSelectedByDefault), Is.EqualTo(new[] { false, false }));
	}

	[Test]
	public void Steps_ModWithInstallDefaultChoice_SelectsInstallOption()
	{
		// Arrange
		var definition = Definition("EnglishVoices", InstallComponentKind.Mod, "Английская озвучка", 0,
			ModComponentDefaultChoice.Install.Instance);
		var offer = new ModpackComponentsOffer(
			[new ModpackComponentOffer(definition, [CreateEnglishVoices([new DownloadInfo { S3Path = "voices.7z" }])])],
			new ModpackComponentsSelection());

		// Act
		var sut = new ModpackComponentChoices(offer, _ => 0);

		// Assert
		Assert.That(sut.Steps.Single().Options.Select(x => x.IsSelectedByDefault), Is.EqualTo(new[] { true, false }));
	}

	[Test]
	public void Steps_ModWithInstallDefaultChoiceAndUnavailableTask_SelectsNeitherOption()
	{
		// Arrange
		var definition = Definition("EnglishVoices", InstallComponentKind.Mod, "Английская озвучка", 0,
			ModComponentDefaultChoice.Install.Instance);
		var offer = new ModpackComponentsOffer(
			[new ModpackComponentOffer(definition, [new ModComponentOption("Английская озвучка", null, null, [])])],
			new ModpackComponentsSelection());

		// Act
		var sut = new ModpackComponentChoices(offer, _ => 0);

		// Assert
		Assert.That(sut.Steps.Single().Options.Select(x => x.IsSelectedByDefault), Is.EqualTo(new[] { false, false }));
	}

	[Test]
	public void Steps_ModWithNotInstallDefaultChoice_SelectsNoneOption()
	{
		// Arrange
		var definition = Definition("EnglishVoices", InstallComponentKind.Mod, "Английская озвучка", 0,
			ModComponentDefaultChoice.NotInstall.Instance);
		var offer = new ModpackComponentsOffer(
			[new ModpackComponentOffer(definition, [CreateEnglishVoices([new DownloadInfo { S3Path = "voices.7z" }])])],
			new ModpackComponentsSelection());

		// Act
		var sut = new ModpackComponentChoices(offer, _ => 0);

		// Assert
		Assert.That(sut.Steps.Single().Options.Select(x => x.IsSelectedByDefault), Is.EqualTo(new[] { false, true }));
	}

	[Test]
	public void Constructor_ModWithoutDefaultChoice_ThrowsInvalidOperationException()
	{
		// Arrange
		var definition = new InstallComponent
		{
			Id = "EnglishVoices",
			Kind = InstallComponentKind.Mod,
			ModName = "Voices",
			DefaultChoice = null,
			Title = new LocalizedText { ["ru"] = "Английская озвучка" },
			Description = new LocalizedText { ["ru"] = "Описание" },
			SupportedModpackVersion = VersionRange.All,
		};
		var offer = new ModpackComponentsOffer(
			[new ModpackComponentOffer(definition, [CreateEnglishVoices([])])],
			new ModpackComponentsSelection());

		// Act & Assert
		Assert.That(() => new ModpackComponentChoices(offer, _ => 0), Throws.InvalidOperationException);
	}

	private static AppTask CreateAppTask(string id) => new(id, new AppTaskDescription.InstallMod(id), _ => [], [], null);

	private static ModComponentOption CreateEnglishVoices(IReadOnlyList<DownloadInfo> downloads) =>
		new("Английская озвучка", null, CreateAppTask("Install_Voices"), downloads);

	private static ModpackComponentsOffer CreateOffer(IReadOnlyList<ModComponentOption> graphPacks,
		ModComponentOption? voices, ModpackComponentsSelection selection)
	{
		var components = new List<ModpackComponentOffer>();
		if (graphPacks.Count > 0)
		{
			components.Add(new ModpackComponentOffer(Definition("GraphPack", InstallComponentKind.ModChoice, "Графпак", 1), graphPacks));
		}
		if (voices != null)
		{
			components.Add(new ModpackComponentOffer(
				Definition("EnglishVoices", InstallComponentKind.Mod, "Английская озвучка", 0, ModComponentDefaultChoice.NotInstall.Instance),
				[voices]));
		}
		return new ModpackComponentsOffer(components, selection);
	}

	private static InstallComponent Definition(string id, InstallComponentKind kind, string title, int order,
		ModComponentDefaultChoice? defaultChoice = null) => new()
	{
		Id = id,
		Kind = kind,
		ModName = kind == InstallComponentKind.Mod ? "Voices" : null,
		DefaultChoice = defaultChoice,
		Title = new LocalizedText { ["ru"] = title },
		Description = new LocalizedText { ["ru"] = $"Описание: {title}" },
		SupportedModpackVersion = VersionRange.All,
		Order = order,
	};
}
