using NuGet.Versioning;
using LauncherKit.Core.Choices;
using LauncherKit.Core.Feed;
using LauncherKit.Core.Feed.Install;
using LauncherKit.Core.Feed.Modpacks;
using LauncherKit.Core.Feed.Mods;
using LauncherKit.Infrastructure;

namespace LauncherKit.Core.Tests.Feed;

[TestFixture]
public sealed class FeedValidatorTests
{
	[TestCase("ComponentTitle")]
	[TestCase("ComponentDescription")]
	[TestCase("ModDisplayName")]
	[TestCase("ModDescription")]
	[TestCase("CategoryTitle")]
	[TestCase("CategoryDescription")]
	[TestCase("ModChoiceOptionDescription")]
	[TestCase("ModpackChangelog")]
	[TestCase("LauncherChangelog")]
	[TestCase("ChoicesTitle")]
	[TestCase("ChoiceStepTitle")]
	[TestCase("ChoiceStepSubtitle")]
	[TestCase("ChoiceOptionName")]
	[TestCase("ChoiceOptionDescription")]
	public void Validate_LocalizedFieldMissingDefaultLanguage_RejectsFeed(string field)
	{
		// Arrange
		var feed = CreateFeed("ru", field, new LocalizedText { ["en"] = "Only English" });

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[TestCase("")]
	[TestCase(" ")]
	public void Validate_EmptyDefaultLanguage_RejectsFeed(string language)
	{
		// Arrange
		var feed = CreateFeed(language, "ModDisplayName", new LocalizedText { ["ru"] = "Name" });

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	[SetUICulture("fr-CA")]
	public void Validate_IndependentFeeds_KeepsEachFeedsFallbackAfterAnotherFeedLoads()
	{
		// Arrange
		var firstText = new LocalizedText { ["ru"] = "Первый", ["en"] = "First" };
		var secondText = new LocalizedText { ["ru"] = "Второй", ["en"] = "Second" };
		var first = CreateFeed("ru", "ModDisplayName", firstText);
		var second = CreateFeed("en", "ModDisplayName", secondText);

		// Act
		FeedValidator.Validate(first);
		FeedValidator.Validate(second);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(firstText.Resolve(), Is.EqualTo("Первый"));
			Assert.That(secondText.Resolve(), Is.EqualTo("Second"));
		});
	}

	[Test]
	[SetUICulture("fr-CA")]
	public void Validate_ChoiceTexts_ResolveToFeedDefaultLanguage()
	{
		// Arrange
		var optionName = new LocalizedText { ["en"] = "Option", ["ru"] = "Вариант" };
		var feed = CreateFeed("en", "ChoiceOptionName", optionName);

		// Act
		FeedValidator.Validate(feed);

		// Assert
		Assert.That(optionName.Resolve(), Is.EqualTo("Option"));
	}

	[Test]
	public void Validate_SameOptionIdInTwoChoiceActionsOfOneStep_RejectsFeed()
	{
		// Arrange
		var feed = FeedWithModSteps(new InstallStep { Actions = [Choices("A", "B"), Choices("B")] });

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	public void Validate_SameOptionIdInDifferentSteps_AcceptsFeed()
	{
		// Arrange
		var feed = FeedWithModSteps(new InstallStep { Actions = [Choices("A")] }, new InstallStep { Actions = [Choices("A")] });

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.Nothing);
	}

	[TestCase(" ")]
	[TestCase("")]
	public void Validate_BlankOptionId_RejectsFeed(string id)
	{
		// Arrange
		var feed = FeedWithModSteps(new InstallStep { Actions = [Choices(id)] });

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	public void Validate_ChoicesWithoutPagesOrOptions_RejectsFeed()
	{
		// Arrange
		var withoutPages = FeedWithModSteps(
			new InstallStep { Actions = [new InstallAction.SelectChoices(new LocalizedText { ["ru"] = "T" }, [])] });
		var withoutOptions = FeedWithModSteps(new InstallStep { Actions = [Choices()] });

		// Act / Assert
		Assert.Multiple(() =>
		{
			Assert.That(() => FeedValidator.Validate(withoutPages), Throws.TypeOf<InvalidDataException>());
			Assert.That(() => FeedValidator.Validate(withoutOptions), Throws.TypeOf<InvalidDataException>());
		});
	}

	[TestCase(ChoiceSelectionMode.ExactlyOne)]
	[TestCase(ChoiceSelectionMode.AtMostOne)]
	public void Validate_TwoRequiredOptionsInSingleChoiceStep_RejectsFeed(ChoiceSelectionMode mode)
	{
		// Arrange
		var feed = FeedWithTwoRequiredChoiceOptions(mode);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed),
			Throws.TypeOf<InvalidDataException>().With.Message.Contains("required"));
	}

	[TestCase(ChoiceSelectionMode.Any)]
	[TestCase(ChoiceSelectionMode.AtLeastOne)]
	[TestCase(ChoiceSelectionMode.All)]
	public void Validate_TwoRequiredOptionsInOtherChoiceModes_AcceptsFeed(ChoiceSelectionMode mode)
	{
		// Arrange
		var feed = FeedWithTwoRequiredChoiceOptions(mode);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.Nothing);
	}

	private static FeedData FeedWithTwoRequiredChoiceOptions(ChoiceSelectionMode mode) =>
		FeedWithModSteps(new InstallStep
		{
			Actions =
			[
				new InstallAction.SelectChoices(new LocalizedText { ["ru"] = "Title" },
				[
					new InstallChoiceStep
					{
						Title = new LocalizedText { ["ru"] = "Page" },
						SelectionMode = mode,
						Options =
						[
							new InstallChoiceOption
							{
								Id = "a", Name = new LocalizedText { ["ru"] = "A" }, IsRequired = true,
							},
							new InstallChoiceOption
							{
								Id = "b", Name = new LocalizedText { ["ru"] = "B" }, IsRequired = true,
							},
						],
					},
				]),
			],
		});

	[Test]
	public void Validate_ModWithUnknownCategory_RejectsFeed()
	{
		// Arrange
		var feed = With(mods: [Mod("Mod", "missing")], components: []);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	public void Validate_DuplicateModNamesAcrossCategories_RejectsFeed()
	{
		// Arrange
		var categories = new[]
		{
			new ModCategoryFeedData { Id = "a", Title = new() { ["ru"] = "A" } },
			new ModCategoryFeedData { Id = "b", Title = new() { ["ru"] = "B" } },
		};
		var feed = With(categories, [Mod("Mod", "a"), Mod("Mod", "b")], []);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	public void Validate_DuplicateCategoryIds_RejectsFeed()
	{
		// Arrange
		var category = new ModCategoryFeedData { Id = "a", Title = new() { ["ru"] = "A" } };
		var feed = With([category, category], [], []);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	public void Validate_ModChoiceWithInvalidOptions_RejectsFeed()
	{
		// Arrange
		var mods = new[] { Mod("A", "mods"), Mod("B", "mods") };
		var unknown = With(mods: mods, components: [ModChoice(new ModChoiceOption { ModName = "Missing" })]);
		var duplicate = With(mods: mods, components: [ModChoice(new ModChoiceOption { ModName = "A" }, new ModChoiceOption { ModName = "A" })]);
		var twoDefaults = With(mods: mods, components:
			[ModChoice(new ModChoiceOption { ModName = "A", IsDefault = true }, new ModChoiceOption { ModName = "B", IsDefault = true })]);
		var empty = With(mods: mods, components: [ModChoice()]);

		// Act / Assert
		Assert.Multiple(() =>
		{
			Assert.That(() => FeedValidator.Validate(unknown), Throws.TypeOf<InvalidDataException>());
			Assert.That(() => FeedValidator.Validate(duplicate), Throws.TypeOf<InvalidDataException>());
			Assert.That(() => FeedValidator.Validate(twoDefaults), Throws.TypeOf<InvalidDataException>());
			Assert.That(() => FeedValidator.Validate(empty), Throws.TypeOf<InvalidDataException>());
		});
	}

	[TestCase("ru", "")]
	[TestCase("ru", " ")]
	[TestCase("ru", "\t")]
	[TestCase("ru", "\r\n")]
	[TestCase("en", "")]
	[TestCase("en", " ")]
	[TestCase("en", "\t")]
	[TestCase("en", "\r\n")]
	public void Validate_BlankModChoiceOptionDescriptionTranslation_RejectsFeed(string language, string value)
	{
		// Arrange
		var description = new LocalizedText { ["ru"] = "Описание", ["en"] = "Description" };
		description[language] = value;
		var feed = CreateFeed("ru", "ModChoiceOptionDescription", description);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	public void Validate_NonBlankModChoiceOptionDescriptionTranslations_AcceptsFeed()
	{
		// Arrange
		var description = new LocalizedText { ["ru"] = "Описание", ["en"] = "Description" };
		var feed = CreateFeed("ru", "ModChoiceOptionDescription", description);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.Nothing);
	}

	[Test]
	public void Validate_DependencyAlternativesOfExistingOtherMods_AcceptsFeed()
	{
		// Arrange
		var feed = With(mods: [ModRequiring("A", "B", "C"), Mod("B", "mods"), Mod("C", "mods")], components: []);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.Nothing);
	}

	[Test]
	public void Validate_InvalidDependencyAlternatives_RejectsFeed()
	{
		// Arrange
		var unknown = With(mods: [ModRequiring("A", "Missing")], components: []);
		var self = With(mods: [ModRequiring("A", "A")], components: []);
		var duplicate = With(mods: [ModRequiring("A", "B", "B"), Mod("B", "mods")], components: []);
		var empty = With(mods: [ModRequiring("A")], components: []);

		// Act / Assert
		Assert.Multiple(() =>
		{
			Assert.That(() => FeedValidator.Validate(unknown), Throws.TypeOf<InvalidDataException>());
			Assert.That(() => FeedValidator.Validate(self), Throws.TypeOf<InvalidDataException>());
			Assert.That(() => FeedValidator.Validate(duplicate), Throws.TypeOf<InvalidDataException>());
			Assert.That(() => FeedValidator.Validate(empty), Throws.TypeOf<InvalidDataException>());
		});
	}

	[TestCase("1.*")]
	[TestCase("[1.*, )")]
	public void Validate_FloatingDependencyRange_RejectsFeed(string range)
	{
		// Arrange
		var feed = With(mods: [ModRequiringRange("A", "B", range), Mod("B", "mods")], components: []);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	public void Validate_ComponentsWithDifferentDefaults_AcceptsFeed()
	{
		// Arrange
		var mods = new[] { Mod("A", "mods"), Mod("B", "mods") };
		var first = ModChoice(new ModChoiceOption { ModName = "A", IsDefault = true }, new ModChoiceOption { ModName = "B" });
		var second = new InstallComponent
		{
			Id = "other", Kind = InstallComponentKind.ModChoice, Title = first.Title, Description = first.Description,
			SupportedModpackVersion = first.SupportedModpackVersion,
			Options = [new ModChoiceOption { ModName = "A" }, new ModChoiceOption { ModName = "B", IsDefault = true }],
		};
		var feed = With(mods: mods, components: [first, second]);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.Nothing);
	}

	[Test]
	public void Validate_ModComponentWithoutDefaultChoice_RejectsFeed()
	{
		// Arrange
		var mods = new[] { Mod("A", "mods") };
		var component = ModComponent("A", defaultChoice: null);
		var feed = With(mods: mods, components: [component]);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	public void Validate_ModChoiceComponentWithDefaultChoice_RejectsFeed()
	{
		// Arrange
		var mods = new[] { Mod("A", "mods") };
		var component = new InstallComponent
		{
			Id = "choice", Kind = InstallComponentKind.ModChoice,
			DefaultChoice = ModComponentDefaultChoice.Nothing.Instance,
			Options = [new ModChoiceOption { ModName = "A" }],
			Title = new() { ["ru"] = "T" }, Description = new() { ["ru"] = "D" },
			SupportedModpackVersion = VersionRange.Parse("[1.0.0,)"),
		};
		var feed = With(mods: mods, components: [component]);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[TestCaseSource(nameof(ModDefaultChoices))]
	public void Validate_ModComponentWithDefaultChoice_AcceptsFeed(ModComponentDefaultChoice defaultChoice)
	{
		// Arrange
		var mods = new[] { Mod("A", "mods") };
		var feed = With(mods: mods, components: [ModComponent("A", defaultChoice)]);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.Nothing);
	}

	private static IEnumerable<ModComponentDefaultChoice> ModDefaultChoices() =>
	[
		ModComponentDefaultChoice.Nothing.Instance,
		ModComponentDefaultChoice.Install.Instance,
		ModComponentDefaultChoice.NotInstall.Instance,
	];

	[Test]
	public void Validate_LauncherWithSingleOrBothEditionDownloads_AcceptsFeed()
	{
		// Arrange
		var standardOnly = With(launchers:
			[Launcher("1.0.0", (nameof(LauncherEdition.Standard), "launcher-standard.exe"))]);
		var communityOnly = With(launchers:
			[Launcher("1.0.0", (nameof(LauncherEdition.Community), "launcher-community.exe"))]);
		var both = With(launchers:
		[
			Launcher("1.0.0",
				(nameof(LauncherEdition.Standard), "launcher-standard.exe"),
				(nameof(LauncherEdition.Community), "launcher-community.exe")),
		]);

		// Act / Assert
		Assert.Multiple(() =>
		{
			Assert.That(() => FeedValidator.Validate(standardOnly), Throws.Nothing);
			Assert.That(() => FeedValidator.Validate(communityOnly), Throws.Nothing);
			Assert.That(() => FeedValidator.Validate(both), Throws.Nothing);
		});
	}

	[Test]
	public void Validate_LauncherWithEmptyDownloads_RejectsFeed()
	{
		// Arrange
		var feed = With(launchers:
			[LauncherWithDownloads("1.0.0", new Dictionary<string, DownloadInfo>())]);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	public void Validate_LauncherWithNullDownloads_RejectsFeed()
	{
		// Arrange
		var feed = With(launchers: [new LauncherFeedRelease { Version = new(1, 0, 0), Downloads = null! }]);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[TestCase("Other")]
	[TestCase("standard")]
	[TestCase("community")]
	[TestCase("COMMUNITY")]
	[TestCase("")]
	[TestCase(" Standard")]
	public void Validate_LauncherWithNoncanonicalEditionKey_RejectsFeed(string edition)
	{
		// Arrange
		var feed = With(launchers: [Launcher("1.0.0", (edition, "launcher.exe"))]);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	public void Validate_LauncherWithNullEditionDownload_RejectsFeed()
	{
		// Arrange
		var downloads = new Dictionary<string, DownloadInfo> { [nameof(LauncherEdition.Community)] = null! };
		var feed = With(launchers: [LauncherWithDownloads("1.0.0", downloads)]);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	public void Validate_DuplicateLauncherVersions_RejectsFeed()
	{
		// Arrange
		var feed = With(launchers:
		[
			Launcher("1.0.0", (nameof(LauncherEdition.Standard), "standard.exe")),
			Launcher("1.0.0", (nameof(LauncherEdition.Community), "community.exe")),
		]);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	[Test]
	public void Validate_LauncherWithoutVersion_RejectsFeed()
	{
		// Arrange
		var downloads = new Dictionary<string, DownloadInfo>
		{
			[nameof(LauncherEdition.Standard)] = new() { S3Path = "launcher.exe" },
		};
		var feed = With(launchers: [new LauncherFeedRelease { Version = null!, Downloads = downloads }]);

		// Act / Assert
		Assert.That(() => FeedValidator.Validate(feed), Throws.TypeOf<InvalidDataException>());
	}

	private static LauncherFeedRelease Launcher(string version, params (string Edition, string Path)[] downloads) =>
		LauncherWithDownloads(version,
			downloads.ToDictionary(x => x.Edition, x => new DownloadInfo { S3Path = x.Path }, StringComparer.Ordinal));

	private static LauncherFeedRelease LauncherWithDownloads(string version, IReadOnlyDictionary<string, DownloadInfo> downloads) =>
		new() { Version = NuGetVersion.Parse(version), Downloads = downloads };

	private static InstallAction.SelectChoices Choices(params string[] optionIds) =>
		new(new LocalizedText { ["ru"] = "Title" },
		[
			new InstallChoiceStep
			{
				Title = new LocalizedText { ["ru"] = "Page" },
				SelectionMode = ChoiceSelectionMode.Any,
				Options = optionIds.Select(id => new InstallChoiceOption { Id = id, Name = new LocalizedText { ["ru"] = "Option" } }).ToArray(),
			},
		]);

	private static FeedData FeedWithModSteps(params InstallStep[] steps) => CreateFeed("ru", "", new LocalizedText(), steps);

	/// <param name="field">The field set to <paramref name="value"/>; every other text has only the default language.</param>
	/// <param name="modSteps">The mod's install steps; by default one step with a choices action using the texts.</param>
	private static FeedData CreateFeed(string language, string field, LocalizedText value, IReadOnlyList<InstallStep>? modSteps = null)
	{
		LocalizedText Text(string name) => field == name ? value : new() { [language] = name };
		modSteps ??=
		[
			new InstallStep
			{
				Actions =
				[
					new InstallAction.SelectChoices(Text("ChoicesTitle"),
					[
						new InstallChoiceStep
						{
							Title = Text("ChoiceStepTitle"),
							Subtitle = Text("ChoiceStepSubtitle"),
							SelectionMode = ChoiceSelectionMode.ExactlyOne,
							Options =
							[
								new InstallChoiceOption
								{
									Id = "option", Name = Text("ChoiceOptionName"), Description = Text("ChoiceOptionDescription"),
								},
							],
						},
					]),
				],
			},
		];
		return new FeedData
		{
			DefaultLanguage = language,
			SkyrimDownloadInfo = new() { S3Path = "skyrim.7z" },
			SevenZipDownloadInfo = new() { S3Path = "7z.zip" },
			Modpacks = [],
			ModpackChangelogs = [new ModpackChangelogFeedItem { Version = new(1, 0, 0), Path = Text("ModpackChangelog") }],
			Launchers = [new LauncherFeedRelease
			{
				Version = new(1, 0, 0),
				Downloads = new Dictionary<string, DownloadInfo> { [nameof(LauncherEdition.Standard)] = new() { S3Path = "launcher.zip" } },
				ChangelogPath = Text("LauncherChangelog"),
			}],
			ModCategories = [new ModCategoryFeedData
			{
				Id = "mods", Title = Text("CategoryTitle"), Description = Text("CategoryDescription"),
			}],
			InstallComponents = [new InstallComponent
			{
				Id = "graphics", Kind = InstallComponentKind.ModChoice,
				Options = [new ModChoiceOption { ModName = "Mod", Description = Text("ModChoiceOptionDescription") }],
				Title = Text("ComponentTitle"), Description = Text("ComponentDescription"),
				SupportedModpackVersion = VersionRange.Parse("[1.0.0,)"),
			}],
			Mods = [new ModFeedData
			{
				Name = "Mod", CategoryId = "mods", DisplayName = Text("ModDisplayName"), DescriptionPath = Text("ModDescription"),
				LogoPath = "mod.png",
				Items =
				[
					new ModFeedItem
					{
						Version = new(1, 0, 0), ArchiveDownloadInfo = new() { S3Path = "mod.7z" },
						SupportedModpackVersion = VersionRange.Parse("[1.0.0,)"), InstallSteps = modSteps,
					},
				],
			}],
		};
	}

	private static ModFeedData Mod(string name, string categoryId) => new()
	{
		Name = name, CategoryId = categoryId, DescriptionPath = new() { ["ru"] = "d.md" }, LogoPath = "logo.png", Items = [],
	};

	/// <summary>The mod <paramref name="name"/> whose only version requires one of <paramref name="alternatives"/>.</summary>
	private static ModFeedData ModRequiring(string name, params string[] alternatives) =>
		ModRequiring(name, alternatives.Select(x => new ModDependencyAlternative(x, VersionRange.Parse("[1.0.0,)"))).ToArray());

	/// <summary>The mod <paramref name="name"/> whose only version requires <paramref name="alternative"/> in <paramref name="range"/>.</summary>
	private static ModFeedData ModRequiringRange(string name, string alternative, string range) =>
		ModRequiring(name, [new ModDependencyAlternative(alternative, VersionRange.Parse(range))]);

	private static ModFeedData ModRequiring(string name, ModDependencyAlternative[] alternatives) => new()
	{
		Name = name, CategoryId = "mods", DescriptionPath = new() { ["ru"] = "d.md" }, LogoPath = "logo.png",
		Items =
		[
			new ModFeedItem
			{
				Version = NuGetVersion.Parse("1.0.0"),
				ArchiveDownloadInfo = new DownloadInfo { S3Path = "a.7z" },
				SupportedModpackVersion = VersionRange.Parse("[1.0.0,)"),
				Dependencies = [new ModDependency.AnotherMod(alternatives)],
			},
		],
	};

	private static InstallComponent ModChoice(params ModChoiceOption[] options) => new()
	{
		Id = "choice", Kind = InstallComponentKind.ModChoice, Options = options,
		Title = new() { ["ru"] = "T" }, Description = new() { ["ru"] = "D" }, SupportedModpackVersion = VersionRange.Parse("[1.0.0,)"),
	};

	private static InstallComponent ModComponent(string modName, ModComponentDefaultChoice? defaultChoice) => new()
	{
		Id = "mod-component", Kind = InstallComponentKind.Mod, ModName = modName, DefaultChoice = defaultChoice,
		Title = new() { ["ru"] = "T" }, Description = new() { ["ru"] = "D" }, SupportedModpackVersion = VersionRange.Parse("[1.0.0,)"),
	};

	/// <summary>A valid feed with the given categories, mods, components and launchers replaced.</summary>
	private static FeedData With(IReadOnlyList<ModCategoryFeedData>? categories = null, IReadOnlyList<ModFeedData>? mods = null,
		IReadOnlyList<InstallComponent>? components = null, IReadOnlyList<LauncherFeedRelease>? launchers = null)
	{
		var feed = FeedWithModSteps();
		return new FeedData
		{
			DefaultLanguage = feed.DefaultLanguage, SkyrimDownloadInfo = feed.SkyrimDownloadInfo,
			SevenZipDownloadInfo = feed.SevenZipDownloadInfo, Modpacks = feed.Modpacks,
			ModpackChangelogs = feed.ModpackChangelogs, Launchers = launchers ?? feed.Launchers,
			ModCategories = categories ?? feed.ModCategories, Mods = mods ?? feed.Mods,
			InstallComponents = components ?? feed.InstallComponents,
		};
	}
}
