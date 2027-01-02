using System.Text.Json;
using System.Text.Json.Nodes;
using LauncherKit.Core;
using LauncherKit.Core.Feed.Mods;
using LauncherKit.FeedEditor.Feed;
using LauncherKit.FeedEditor.Feed.Json;
using LauncherKit.Infrastructure;
using NuGet.Versioning;

namespace LauncherKit.FeedEditor.Tests.Feed.Json;

[TestFixture]
public sealed class FeedV13ContractTests
{
	[Test]
	public void Serialize_Fixture_WritesGenericNamesComponentsAndPrerequisites()
	{
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		var result = JsonNode.Parse(FeedJson.Serialize(feed))!.AsObject();
		Assert.Multiple(() =>
		{
			Assert.That(result["Modpacks"]!.AsArray(), Is.Not.Empty);
			Assert.That(result["ModpackChangelogs"]!.AsArray(), Is.Not.Empty);
			Assert.That(result["DefaultLanguage"]!.GetValue<string>(), Is.EqualTo("ru"));
			Assert.That(result["InstallComponents"]![0]!["Kind"]!.GetValue<string>(), Is.EqualTo("ModChoice"));
			Assert.That(result["InstallComponents"]![0]!["DefaultChoice"], Is.Null);
			Assert.That(result["InstallComponents"]![0]!["Options"]![0]!["ModName"]!.GetValue<string>(), Is.EqualTo("MD's Graphics Lite"));
			Assert.That(result["InstallComponents"]![0]!["Options"]![0]!["IsDefault"]!.GetValue<bool>(), Is.True);
			Assert.That(result["InstallComponents"]![0]!["Options"]![0]!["Description"]!["ru"]!.GetValue<string>(),
				Is.EqualTo("Рекомендуемый вариант. Видеокарта: 4+ ГБ видеопамяти"));
			Assert.That(result["Mods"]![0]!.AsObject().ContainsKey("OptionDescription"), Is.False);
			Assert.That(result["Mods"]![0]!["ScreenshotPaths"]!.AsArray().Select(x => x!.GetValue<string>()),
				Is.EqualTo(new[] { "MDGraphicsLite/Screenshots/01.jpg", "MDGraphicsLite/Screenshots/02.jpg" }));
			Assert.That(result["ModCategories"]![0]!["Id"]!.GetValue<string>(), Is.EqualTo("graph-packs"));
			Assert.That(result["Mods"]![0]!["CategoryId"]!.GetValue<string>(), Is.EqualTo("graph-packs"));
			Assert.That(result["InstallComponents"]![1]!["Kind"]!.GetValue<string>(), Is.EqualTo("Mod"));
			Assert.That(result["InstallComponents"]![1]!["ModName"]!.GetValue<string>(), Is.EqualTo("WispShelter"));
			Assert.That(result["InstallComponents"]![1]!["DefaultChoice"]!["$type"]!.GetValue<string>(), Is.EqualTo("Nothing"));
			Assert.That(result["Prerequisites"]![0]!["Id"]!.GetValue<string>(), Is.EqualTo("directx9"));
			Assert.That(result["Prerequisites"]![0]!["Arguments"]!.GetValue<string>(), Is.EqualTo("/silent"));
		});
	}

	[Test]
	public void Serialize_AllLocalizedContent_LauncherReadsEveryLanguageAndComponentField()
	{
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		feed.Mods[0].DisplayName = new Dictionary<string, string> { ["ru"] = "Мод", ["en"] = "Mod" };
		feed.Mods[0].Items[0].RequiresNewGameOnUpdate = true;
		feed.Mods[0].DescriptionPath["en"] = "Mods/description.en.md";
		feed.InstallComponents[0].Options[0].Description = new Dictionary<string, string> { ["ru"] = "4+ ГБ", ["en"] = "4 GB VRAM" };
		feed.ModCategories[0].Title["en"] = "Graphics packs";
		feed.ModCategories[0].Description = new Dictionary<string, string> { ["ru"] = "[Boosty](gp.png)", ["en"] = "[Boosty EN](gp.png)" };
		feed.ModpackChangelogs[0].Path["en"] = "Changelogs/modpack.en.md";
		feed.Launchers[0].ChangelogPath = new Dictionary<string, string> { ["ru"] = "launcher.ru.md", ["en"] = "launcher.en.md" };
		var editorJson = FeedJson.Serialize(feed);
		var runtimeFeed = JsonSerializer.Deserialize(editorJson, SourceGeneratedJsonContext.Default.FeedData)!;
		var launcher = JsonNode.Parse(JsonSerializer.Serialize(runtimeFeed, SourceGeneratedJsonContext.Default.FeedData))!;
		var editor = JsonNode.Parse(editorJson)!;

		Assert.Multiple(() =>
		{
			Assert.That(launcher["DefaultLanguage"]!.GetValue<string>(), Is.EqualTo("ru"));
			Assert.That(JsonNode.DeepEquals(launcher["Mods"]![0]!["DisplayName"], editor["Mods"]![0]!["DisplayName"]), Is.True);
			Assert.That(JsonNode.DeepEquals(launcher["Mods"]![0]!["DescriptionPath"], editor["Mods"]![0]!["DescriptionPath"]), Is.True);
			Assert.That(JsonNode.DeepEquals(launcher["Mods"]![0]!["ScreenshotPaths"], editor["Mods"]![0]!["ScreenshotPaths"]), Is.True);
			Assert.That(JsonNode.DeepEquals(launcher["InstallComponents"]![0]!["Options"]![0]!["Description"],
				editor["InstallComponents"]![0]!["Options"]![0]!["Description"]), Is.True);
			Assert.That(editor["Mods"]![0]!.AsObject().ContainsKey("OptionDescription"), Is.False);
			Assert.That(runtimeFeed.Mods[0].Items[0].RequiresNewGameOnUpdate, Is.True);
			Assert.That(editor["Mods"]![0]!.AsObject().ContainsKey("RequiresNewGameOnUpdate"), Is.False);
			foreach (var field in new[] { "CategoryId", "IsDiscontinued", "RequiresNewGame" })
			{
				Assert.That(JsonNode.DeepEquals(launcher["Mods"]![0]![field], editor["Mods"]![0]![field]), Is.True, $"Mod {field}");
			}
			foreach (var field in new[] { "Id", "Title", "Description", "IsExclusive" })
			{
				Assert.That(JsonNode.DeepEquals(launcher["ModCategories"]![0]![field], editor["ModCategories"]![0]![field]), Is.True, $"Category {field}");
			}
			Assert.That(JsonNode.DeepEquals(launcher["ModpackChangelogs"]![0]!["Path"], editor["ModpackChangelogs"]![0]!["Path"]), Is.True);
			Assert.That(JsonNode.DeepEquals(launcher["Launchers"]![0]!["ChangelogPath"], editor["Launchers"]![0]!["ChangelogPath"]), Is.True);
			foreach (var edition in new[] { nameof(LauncherEdition.Standard), nameof(LauncherEdition.Community) })
			{
				Assert.That(launcher["Launchers"]![0]!["Downloads"]![edition]!["S3Path"]!.GetValue<string>(),
					Is.EqualTo(editor["Launchers"]![0]!["Downloads"]![edition]!["S3Path"]!.GetValue<string>()), $"Launcher download {edition}");
				Assert.That(launcher["Launchers"]![0]!["Downloads"]![edition]!["Hash"]!.GetValue<string>(),
					Is.EqualTo(editor["Launchers"]![0]!["Downloads"]![edition]!["Hash"]!.GetValue<string>()), $"Launcher download {edition}");
			}

			Assert.That(launcher["Prerequisites"]![0]!["DownloadInfo"]!["S3Path"]!.GetValue<string>(), Is.EqualTo("Prerequisites/dxwebsetup.exe"));
			Assert.That(launcher["Prerequisites"]![0]!["Arguments"]!.GetValue<string>(), Is.EqualTo("/silent"));
			foreach (var componentIndex in Enumerable.Range(0, feed.InstallComponents.Count))
			{
				foreach (var field in new[] { "Id", "Kind", "ModName", "DefaultChoice", "Options", "Title", "Description", "SupportedModpackVersion", "Order" })
				{
					Assert.That(JsonNode.DeepEquals(launcher["InstallComponents"]![componentIndex]![field],
						editor["InstallComponents"]![componentIndex]![field]), Is.True, $"Component {componentIndex}, {field}");
				}
			}
		});
	}

	[Test]
	public void Serialize_LauncherDownloads_LauncherReadsSingleEditionAndSharedMetadata()
	{
		// Arrange
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		var release = feed.Launchers[0];
		release.Downloads.Remove(nameof(LauncherEdition.Standard));
		release.ChangelogPath = new Dictionary<string, string> { ["ru"] = "launcher.ru.md" };
		release.SupportsNewModpackVersions = true;

		// Act
		var editorJson = FeedJson.Serialize(feed);
		var runtimeFeed = JsonSerializer.Deserialize(editorJson, SourceGeneratedJsonContext.Default.FeedData)!;
		var launcher = JsonNode.Parse(JsonSerializer.Serialize(runtimeFeed, SourceGeneratedJsonContext.Default.FeedData))!;
		var editor = JsonNode.Parse(editorJson)!;

		// Assert
		var downloads = launcher["Launchers"]![0]!["Downloads"]!.AsObject();
		Assert.Multiple(() =>
		{
			Assert.That(downloads.Select(x => x.Key), Is.EqualTo(new[] { nameof(LauncherEdition.Community) }));
			Assert.That(downloads[nameof(LauncherEdition.Community)]!["S3Path"]!.GetValue<string>(),
				Is.EqualTo(editor["Launchers"]![0]!["Downloads"]![nameof(LauncherEdition.Community)]!["S3Path"]!.GetValue<string>()));
			Assert.That(downloads[nameof(LauncherEdition.Community)]!["Hash"]!.GetValue<string>(),
				Is.EqualTo(editor["Launchers"]![0]!["Downloads"]![nameof(LauncherEdition.Community)]!["Hash"]!.GetValue<string>()));
			Assert.That(JsonNode.DeepEquals(launcher["Launchers"]![0]!["ChangelogPath"], editor["Launchers"]![0]!["ChangelogPath"]), Is.True);
			Assert.That(launcher["Launchers"]![0]!["SupportsNewModpackVersions"]!.GetValue<bool>(), Is.True);
		});
	}

	[TestCaseSource(nameof(DefaultChoiceCases))]
	public void Serialize_ModComponentDefaultChoice_RoundTripsBetweenEditorAndLauncher(
		ModComponentDefaultChoice editorChoice, Type expectedCoreType, string expectedDiscriminator)
	{
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		feed.InstallComponents[1].DefaultChoice = editorChoice;

		var editorJson = FeedJson.Serialize(feed);
		var editorNode = JsonNode.Parse(editorJson)!["InstallComponents"]![1]!["DefaultChoice"]!;
		var runtimeFeed = JsonSerializer.Deserialize(editorJson, SourceGeneratedJsonContext.Default.FeedData)!;
		var launcherJson = JsonSerializer.Serialize(runtimeFeed, SourceGeneratedJsonContext.Default.FeedData);
		var launcherNode = JsonNode.Parse(launcherJson)!["InstallComponents"]![1]!["DefaultChoice"]!;

		Assert.Multiple(() =>
		{
			Assert.That(editorNode["$type"]!.GetValue<string>(), Is.EqualTo(expectedDiscriminator));
			Assert.That(runtimeFeed.InstallComponents[1].DefaultChoice, Is.TypeOf(expectedCoreType));
			Assert.That(JsonNode.DeepEquals(launcherNode, editorNode), Is.True);
		});
	}

	private static IEnumerable<TestCaseData> DefaultChoiceCases()
	{
		yield return new TestCaseData(ModComponentDefaultChoice.Nothing.Instance, typeof(LauncherKit.Core.Feed.ModComponentDefaultChoice.Nothing), "Nothing");
		yield return new TestCaseData(ModComponentDefaultChoice.Install.Instance, typeof(LauncherKit.Core.Feed.ModComponentDefaultChoice.Install), "Install");
		yield return new TestCaseData(ModComponentDefaultChoice.NotInstall.Instance, typeof(LauncherKit.Core.Feed.ModComponentDefaultChoice.NotInstall), "NotInstall");
	}

	[Test]
	public void Serialize_ModItemDependencies_LauncherReadsEntriesAndAlternativesInOrder()
	{
		// Arrange
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		feed.Mods[1].Items[0].Dependencies.Add(new AnotherModDependency
		{
			Mods =
			{
				new ModDependencyAlternativeModel { ModName = "WispShelter", VersionRange = "[1.0.0, 2.0.0)" },
				new ModDependencyAlternativeModel { ModName = "MKO", VersionRange = "(3.1.9,)" },
			},
		});

		// Act
		var runtimeFeed = JsonSerializer.Deserialize(FeedJson.Serialize(feed), SourceGeneratedJsonContext.Default.FeedData)!;

		// Assert
		var dependencies = runtimeFeed.Mods[1].Items[0].Dependencies;
		Assert.Multiple(() =>
		{
			Assert.That(runtimeFeed.Mods[0].Items[0].Dependencies, Is.Null);
			Assert.That(dependencies, Has.Count.EqualTo(1));
			var alternatives = ((ModDependency.AnotherMod)dependencies![0]).Mods;
			Assert.That(alternatives.Select(x => x.ModName), Is.EqualTo(new[] { "WispShelter", "MKO" }));
			Assert.That(alternatives.Select(x => x.VersionRange), Is.EqualTo(new[] { VersionRange.Parse("[1.0.0, 2.0.0)"), VersionRange.Parse("(3.1.9,)") }));
		});
	}

	[Test]
	public void Serialize_ModScreenshotPaths_LauncherReadsOrderedListAndOmitsEmpty()
	{
		// Arrange
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		var paths = new[] { "Mods/Shots/b.png", "Mods/Shots/a.jpg" };
		feed.Mods[0].ScreenshotPaths.Clear();
		feed.Mods[0].ScreenshotPaths.AddRange(paths);
		Assert.That(FeedValidator.Validate(feed), Is.Empty);

		// Act
		var editorJson = FeedJson.Serialize(feed);
		var runtimeFeed = JsonSerializer.Deserialize(editorJson, SourceGeneratedJsonContext.Default.FeedData)!;
		var launcher = JsonNode.Parse(JsonSerializer.Serialize(runtimeFeed, SourceGeneratedJsonContext.Default.FeedData))!;
		var editor = JsonNode.Parse(editorJson)!;

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(runtimeFeed.Mods[0].ScreenshotPaths, Is.EqualTo(paths));
			Assert.That(JsonNode.DeepEquals(launcher["Mods"]![0]!["ScreenshotPaths"], editor["Mods"]![0]!["ScreenshotPaths"]), Is.True);
		});

		// Act: an empty list is omitted and reads as none
		feed.Mods[0].ScreenshotPaths.Clear();
		var omittedJson = FeedJson.Serialize(feed);
		var omittedRuntime = JsonSerializer.Deserialize(omittedJson, SourceGeneratedJsonContext.Default.FeedData)!;

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(JsonNode.Parse(omittedJson)!["Mods"]![0]!.AsObject().ContainsKey("ScreenshotPaths"), Is.False);
			Assert.That(omittedRuntime.Mods[0].ScreenshotPaths ?? [], Is.Empty);
		});
	}

	[Test]
	public void Clone_LocalizedComponent_DoesNotShareLanguageMaps()
	{
		var original = FeedJson.Deserialize(FeedFixtures.StoredFeedJson()).InstallComponents[0];
		var clone = FeedJson.Clone(original);
		clone.Title["en"] = "Changed title";
		clone.Description["en"] = "Changed description";
		((Dictionary<string, string>)clone.Options[0].Description!)["en"] = "Changed option description";
		Assert.Multiple(() =>
		{
			Assert.That(original.Title["en"], Is.EqualTo("Graphics pack"));
			Assert.That(original.Description["en"], Is.EqualTo("Install a graphics pack."));
			Assert.That(original.Options[0].Description!["ru"], Is.EqualTo("Рекомендуемый вариант. Видеокарта: 4+ ГБ видеопамяти"));
			Assert.That(original.Options[0].Description!.ContainsKey("en"), Is.False);
		});
	}

	[TestCase("component-title")]
	[TestCase("component-description")]
	[TestCase("mod-description")]
	[TestCase("mod-display-name")]
	[TestCase("option-description")]
	[TestCase("category-title")]
	[TestCase("category-description")]
	[TestCase("modpack-changelog")]
	[TestCase("launcher-changelog")]
	public void Validate_LocalizedFieldMissingDefaultLanguage_RejectsFeed(string field)
	{
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		var values = LocalizedField(feed, field);
		values.Clear();
		values["en"] = "Only English";
		Assert.That(FeedValidator.Validate(feed).Select(error => error.Message),
			Has.Some.Contains("языка по умолчанию"));
	}

	[TestCase("")]
	[TestCase(" ")]
	public void Validate_BlankNonDefaultTranslation_ReportsLanguageWithoutDroppingIt(string translation)
	{
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		feed.InstallComponents[0].Title["en"] = translation;
		Assert.That(FeedValidator.Validate(feed).Select(error => error.Location),
			Does.Contain("Компонент graph-pack › Заголовок › en"));
		var roundTrip = FeedJson.Deserialize(FeedJson.Serialize(feed));
		Assert.That(roundTrip.InstallComponents[0].Title["en"], Is.EqualTo(translation));
	}

	[Test]
	public void Validate_DefaultLanguageChanges_RequiresNewDefaultInEveryMap()
	{
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		feed.DefaultLanguage = "en";
		Assert.That(FeedValidator.Validate(feed).Select(error => error.Message),
			Has.Some.Contains("«en»"));
	}

	[TestCase("", "Фид › Язык по умолчанию")]
	[TestCase("/invalid/", "Фид › Язык по умолчанию")]
	public void Validate_InvalidDefaultLanguage_ReportsRootLanguage(string language, string location)
	{
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		feed.DefaultLanguage = language;
		Assert.That(FeedValidator.Validate(feed).Select(error => error.Location), Does.Contain(location));
	}

	[Test]
	public void Serialize_ModChoiceOptionWithoutDescription_ValidatesAndOmitsField()
	{
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		feed.InstallComponents[0].Options[0].Description = null;

		Assert.That(FeedValidator.Validate(feed), Is.Empty);
		var result = JsonNode.Parse(FeedJson.Serialize(feed))!;
		Assert.That(result["InstallComponents"]![0]!["Options"]![0]!.AsObject().ContainsKey("Description"), Is.False);
	}

	[Test]
	public void Validate_EmptyOptionalLocalizedMap_IsNotEquivalentToAbsentMap()
	{
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		feed.Mods[0].DisplayName = null;
		feed.Launchers[0].ChangelogPath = null;
		Assert.That(FeedValidator.Validate(feed), Is.Empty);
		feed.Mods[0].DisplayName = new Dictionary<string, string>();
		feed.Launchers[0].ChangelogPath = new Dictionary<string, string>();
		Assert.That(FeedValidator.Validate(feed).Select(error => error.Location), Is.EquivalentTo(new[]
		{
			$"Мод {feed.Mods[0].Name} › Отображаемое имя",
			$"Лаунчер {feed.Launchers[0].Version} › Список изменений",
		}));
	}

	[Test]
	public void Validate_ComponentsAndPrerequisites_RejectsUnknownReferencesDuplicatesAndInvalidDownloads()
	{
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		feed.InstallComponents[1].ModName = "Missing mod";
		feed.InstallComponents[1].SupportedModpackVersion = "not a version range";
		feed.InstallComponents.Add(FeedJson.Clone(feed.InstallComponents[0]));
		feed.Prerequisites[0].DownloadInfo.S3Path = " ";
		feed.Prerequisites[0].DownloadInfo.Hash = "ABC";
		feed.Prerequisites.Add(FeedJson.Clone(feed.Prerequisites[0]));
		var errors = FeedValidator.Validate(feed);
		Assert.Multiple(() =>
		{
			Assert.That(errors.Select(error => error.Location), Does.Contain("Компоненты").And.Contain("Зависимости"));
			Assert.That(errors.Select(error => error.Location), Does.Contain("Компонент wisp-shelter › Поддерживаемые версии сборки"));
			Assert.That(errors.Select(error => error.Message), Does.Contain("Указанный мод отсутствует в фиде."));
			Assert.That(errors.Select(error => error.Location), Does.Contain("Зависимость directx9 › Путь S3").And.Contain("Зависимость directx9 › Хеш"));
		});
	}

	[TestCase("mod-display-name")]
	[TestCase("launcher-changelog")]
	[TestCase("option-description")]
	public void Validate_WhitespaceOptionalTranslation_ReportsErrorInsteadOfOmittingIt(string field)
	{
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		LocalizedField(feed, field)["ru"] = " ";
		Assert.That(FeedValidator.Validate(feed), Is.Not.Empty);
	}

	[Test]
	public void Validate_UndeclaredDefaultLanguage_DoesNotAssumeRussian()
	{
		var json = JsonNode.Parse(FeedFixtures.StoredFeedJson())!.AsObject();
		json.Remove("DefaultLanguage");
		var feed = FeedJson.Deserialize(json.ToJsonString());
		Assert.That(FeedValidator.Validate(feed).Select(error => error.Location),
			Does.Contain("Фид › Язык по умолчанию"));
	}

	[Test]
	public void Validate_TranslationLanguageKeys_RejectsInvalidAndCaseDuplicateKeys()
	{
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		feed.InstallComponents[0].Title["/invalid/"] = "Invalid language";
		feed.InstallComponents[0].Title["EN"] = "Duplicate English";
		var errors = FeedValidator.Validate(feed);
		Assert.Multiple(() =>
		{
			Assert.That(errors.Select(error => error.Location), Does.Contain("Компонент graph-pack › Заголовок › Язык"));
			Assert.That(errors.Select(error => error.Message), Does.Contain("Язык указан больше одного раза."));
		});
	}

	[Test]
	public void Validate_ModChoiceComponentWithModReference_RejectsReference()
	{
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		feed.InstallComponents[0].ModName = feed.Mods[0].Name;
		Assert.That(FeedValidator.Validate(feed).Select(error => error.Message),
			Does.Contain("Выбор мода не должен ссылаться на отдельный мод."));
	}

	[Test]
	public void Validate_UnknownComponentKind_RejectsKind()
	{
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		feed.InstallComponents[0].Kind = (InstallComponentKind)99;
		Assert.That(FeedValidator.Validate(feed).Select(error => error.Message),
			Does.Contain("Неизвестный тип компонента."));
	}

	[Test]
	public void Validate_PrerequisiteArguments_EmptyIsValidButNullIsRejected()
	{
		var feed = FeedJson.Deserialize(FeedFixtures.StoredFeedJson());
		feed.Prerequisites[0].Arguments = string.Empty;
		Assert.That(FeedValidator.Validate(feed), Is.Empty);
		feed.Prerequisites[0].Arguments = null!;
		Assert.That(FeedValidator.Validate(feed).Select(error => error.Message),
			Does.Contain("Аргументы не могут быть null."));
	}

	private static Dictionary<string, string> LocalizedField(FeedModel feed, string field)
	{
		if (field is "mod-display-name" or "launcher-changelog" or "option-description" or "category-description")
		{
			var values = new Dictionary<string, string> { ["ru"] = "Text" };
			switch (field)
			{
				case "mod-display-name":
					feed.Mods[0].DisplayName = values;
					break;
				case "option-description":
					feed.InstallComponents[0].Options[0].Description = values;
					break;
				case "category-description":
					feed.ModCategories[0].Description = values;
					break;
				default:
					feed.Launchers[0].ChangelogPath = values;
					break;
			}
			return values;
		}

		return field switch
		{
			"component-title" => feed.InstallComponents[0].Title,
			"component-description" => feed.InstallComponents[0].Description,
			"mod-description" => feed.Mods[0].DescriptionPath,
			"category-title" => feed.ModCategories[0].Title,
			"modpack-changelog" => feed.ModpackChangelogs[0].Path,
			_ => throw new ArgumentOutOfRangeException(nameof(field)),
		};
	}
}
