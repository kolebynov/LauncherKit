using System.Text.Json;
using System.Text.Json.Nodes;
using LauncherKit.FeedEditor.Feed;
using LauncherKit.FeedEditor.Feed.Json;
using LauncherKit.FeedEditor.Mcp;
using LauncherEdition = LauncherKit.Infrastructure.LauncherEdition;

namespace LauncherKit.FeedEditor.Tests.Mcp;

[TestFixture]
public sealed class FeedSchemaTests
{
	[Test]
	public void Get_Root_DistinguishesRequiredCollectionsFromOmittedOnes()
	{
		var root = FeedSchema.Get("");
		var required = root["required"]!.AsArray().Select(name => name!.GetValue<string>());

		Assert.That(required, Is.EquivalentTo(new[]
		{
			"DefaultLanguage", "SkyrimDownloadInfo", "SevenZipDownloadInfo", "Modpacks", "ModpackChangelogs", "Launchers",
		}));
		Assert.That(root["properties"]!["DeveloperRoleIds"]!["items"]!["type"]!.GetValue<string>(), Is.EqualTo("string"));
		Assert.That(root["properties"]!["UnknownProperties"], Is.Null);
	}

	[Test]
	public void Get_ModScreenshotPaths_IsOptionalNonEmptyArrayOfDescribedStrings()
	{
		var schema = FeedSchema.Get("/Mods/-/ScreenshotPaths");
		var modRequired = FeedSchema.Get("/Mods/-")["required"]!.AsArray().Select(name => name!.GetValue<string>());

		Assert.Multiple(() =>
		{
			Assert.That(schema["type"]!.GetValue<string>(), Is.EqualTo("array"));
			Assert.That(schema["items"]!["type"]!.GetValue<string>(), Is.EqualTo("string"));
			Assert.That(schema["minItems"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(schema["description"]!.GetValue<string>(), Does.Contain("ordered").And.Contain("screenshot"));
			Assert.That(schema["items"]!["description"]!.GetValue<string>(), Does.Contain("safe relative path"));
			Assert.That(modRequired, Does.Not.Contain("ScreenshotPaths"));
		});
	}

	[TestCase("/Mods/1/DisplayName/en")]
	[TestCase("/Mods/0/ScreenshotPaths/-")]
	[TestCase("/BetaVersions/hash~1with~0escapes")]
	[TestCase("/Mods/0/Items/9/Dependencies/-/Mods/0/VersionRange")]
	[TestCase("/InstallComponents/0/Options/0/Description/ru")]
	[TestCase("/Modpacks/0/Patches/0/InstallSteps/-/Actions/0/Steps/0/Options/0/Description/ru")]
	[TestCase("/Mods/3/Items/0/Patches/0/InstallSteps/0/Actions/0/DownloadInfo/Hash")]
	[TestCase("/Launchers/-/Downloads/Standard/S3Path")]
	[TestCase("/Launchers/-/Downloads/Community/Hash")]
	public void Get_AbsentNestedField_ReturnsStandaloneStringSchema(string path)
	{
		var schema = FeedSchema.Get(path);

		Assert.That(schema["type"]!.GetValue<string>(), Is.EqualTo("string"));
	}

	[Test]
	public void Get_CompleteSchema_ExplainsEveryFieldIncludingVariantsAndMapValues()
	{
		var root = FeedSchema.Get("");

		CheckFields(root);

		static void CheckFields(JsonNode schema)
		{
			if (schema["properties"] is JsonObject properties)
			{
				foreach (var (_, field) in properties)
				{
					Assert.That(field!["description"]?.GetValue<string>(), Is.Not.Null.And.Not.Empty, field.GetPath());
					CheckFields(field);
				}
			}

			if (schema["additionalProperties"] is JsonObject entry)
			{
				Assert.That(entry["description"]?.GetValue<string>(), Is.Not.Null.And.Not.Empty, entry.GetPath());
			}

			if (schema["items"] is { } items)
			{
				CheckFields(items);
			}

			if (schema["oneOf"] is JsonArray cases)
			{
				foreach (var variant in cases) CheckFields(variant!);
			}
		}
	}

	[TestCase("/Modpacks/-/InitialVersion", "threshold")]
	[TestCase("/Modpacks/-/Version", "full modpack archive")]
	[TestCase("/Modpacks/-/Patches/-/DownloadInfo", "Skyrim directory")]
	[TestCase("/Mods/-/Items/-/Patches/-/DownloadInfo", "mod directory")]
	[TestCase("/Mods/-/Items/-/Dependencies/-/Mods/-/VersionRange", "dependency mod")]
	[TestCase("/Mods/-/Items/-/Placement/Separator", "_separator")]
	[TestCase("/Mods/-/Items/-/Placement/$type", "first property")]
	[TestCase("/Mods/-/DescriptionPath/ru", "bucket-relative Markdown")]
	[TestCase("/Mods/-/ScreenshotPaths", "WebP preferred")]
	[TestCase("/ModCategories/-/Description/en", "Inline Markdown")]
	[TestCase("/InstallComponents/-/Options/-/Description", "modpack installation choices")]
	[TestCase("/BetaVersions/hash", "NuGet range")]
	[TestCase("/Modpacks/-/Patches/-/InstallSteps/-/Actions/-/Steps/-/Options/-/Id", "result key")]
	[TestCase("/Mods/-/Items/-/InstallSteps/-/Condition/StepIndex", "Zero-based")]
	[TestCase("/Mods/-/Items/-/InstallSteps/-/Actions/-/Mods/-", "ActivateMods")]
	[TestCase("/Mods/-/Items/-/InstallSteps/-/Actions/-/Mods/-", "SelectedMod")]
	public void Get_FieldWithoutStoredValue_ExplainsItsUseInContext(string path, string meaning)
	{
		var schema = FeedSchema.Get(path);

		Assert.That(schema["description"]!.GetValue<string>(), Does.Contain(meaning).IgnoreCase);
	}

	[Test]
	public void Get_SharedActionField_ExplainsEveryApplicableCaseWithoutAssumingTheFirst()
	{
		var schema = FeedSchema.Get("/Mods/-/Items/-/InstallSteps/-/Actions/-/DownloadInfo");

		Assert.That(schema["description"]!.GetValue<string>(),
			Does.Contain("InstallMod").And.Contain("ExtractArchive").And.Contain("MergePlugins").And.Contain("plugins.txt"));
		Assert.That(schema["properties"]!["Hash"]!["description"]!.GetValue<string>(), Does.Contain("SHA-256"));
	}

	[Test]
	public void Get_Action_DescribesEveryDiscriminatorAndItsOwnRequiredFields()
	{
		var variants = FeedSchema.Get("/Mods/0/Items/0/InstallSteps/0/Actions/-")["oneOf"]!.AsArray()
			.ToDictionary(variant => variant!["properties"]!["$type"]!["const"]!.GetValue<string>());

		Assert.That(variants.Keys, Is.EquivalentTo(new[]
		{
			"InstallMod", "SelectRequiredMod", "SelectChoices", "ActivateMods", "ActivatePlugins",
			"RemoveFileSystemItem", "ExtractArchive", "MergePlugins", "ChangeProfile",
		}));
		Assert.That(variants["InstallMod"]!["required"]!.AsArray().Select(field => field!.GetValue<string>()),
			Is.EquivalentTo(new[] { "$type", "DownloadInfo", "ModName" }));
	}

	[TestCase("/Mods/0/Items/0/Placement/$type", "UnderSeparator,NextToMod")]
	[TestCase("/Mods/0/Items/0/Placement/Side", "Above,Below")]
	[TestCase("/InstallComponents/0/Kind", "ModChoice,Mod")]
	[TestCase("/InstallComponents/0/DefaultChoice/$type", "Nothing,Install,NotInstall")]
	[TestCase("/Mods/0/Items/0/InstallSteps/0/Condition/Operator", "Equal,NotEqual")]
	public void Get_ClosedValues_ReturnsWireNames(string path, string names)
	{
		var values = FeedSchema.Get(path)["enum"]!.AsArray();

		Assert.That(values.Select(value => value!.GetValue<string>()), Is.EquivalentTo(names.Split(',')));
	}

	[Test]
	public void Get_ComponentDefaultChoice_ReturnsOneOfVariantsWithClosedObjects()
	{
		var schema = FeedSchema.Get("/InstallComponents/-/DefaultChoice");
		var variants = schema["oneOf"]!.AsArray()
			.ToDictionary(variant => variant!["properties"]!["$type"]!["const"]!.GetValue<string>());

		Assert.Multiple(() =>
		{
			Assert.That(variants.Keys, Is.EquivalentTo(new[] { "Nothing", "Install", "NotInstall" }));
			Assert.That(schema["description"]!.GetValue<string>(), Does.Contain("Mod").And.Contain("ModChoice"));
			foreach (var variant in variants.Values)
			{
				Assert.That(variant!["required"]!.AsArray().Select(field => field!.GetValue<string>()), Is.EquivalentTo(new[] { "$type" }));
				Assert.That(variant["additionalProperties"]!.GetValue<bool>(), Is.False);
			}
		});
	}

	[Test]
	public void Get_LauncherDownloads_IsClosedTwoEditionMapRequiringAtLeastOneDownload()
	{
		var launcher = FeedSchema.Get("/Launchers/-");
		var schema = launcher["properties"]!["Downloads"]!;
		var properties = schema["properties"]!.AsObject();
		var editions = new[] { nameof(LauncherEdition.Standard), nameof(LauncherEdition.Community) };

		Assert.Multiple(() =>
		{
			Assert.That(launcher["required"]!.AsArray().Select(x => x!.GetValue<string>()), Does.Contain("Downloads"));
			Assert.That(launcher["properties"]!.AsObject().ContainsKey("DownloadInfo"), Is.False);
			Assert.That(schema["type"]!.GetValue<string>(), Is.EqualTo("object"));
			Assert.That(properties.Select(x => x.Key), Is.EquivalentTo(editions));
			Assert.That(schema["additionalProperties"]!.GetValue<bool>(), Is.False);
			Assert.That(schema["minProperties"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(schema["required"], Is.Null);
			Assert.That(schema["description"]!.GetValue<string>(),
				Does.Contain("edition").And.Contain(nameof(LauncherEdition.Standard)).And.Contain(nameof(LauncherEdition.Community)));
			foreach (var edition in editions)
			{
				var download = properties[edition]!;
				Assert.That(download["description"]!.GetValue<string>(), Does.Contain(edition), $"Download description {edition}");
				Assert.That(download["required"]!.AsArray().Select(x => x!.GetValue<string>()),
					Is.EquivalentTo(new[] { "S3Path", "Hash" }), $"Download required {edition}");
				Assert.That(download["properties"]!["Hash"]!["format"]!.GetValue<string>(), Is.EqualTo("sha256"), $"Hash format {edition}");
				Assert.That(download["properties"]!["Hash"]!["pattern"]!.GetValue<string>(),
					Is.EqualTo($"^[0-9A-Fa-f]{{{FeedRules.Sha256HexLength}}}$"), $"Hash pattern {edition}");
			}
		});
	}

	[TestCase("""{"op":"remove","path":"/Launchers/0/Downloads"}""")]
	[TestCase("""{"op":"replace","path":"/Launchers/0/Downloads","value":null}""")]
	[TestCase("""{"op":"replace","path":"/Launchers/0/Downloads","value":{}}""")]
	public void Validate_LauncherDownloads_MissingNullOrEmpty_Rejects(string operations)
	{
		var feed = Patched(operations);

		Assert.That(() => FeedSchema.Validate(feed), Throws.ArgumentException.With.Message.Contains("Downloads"));
	}

	[TestCase("Xbox")]
	[TestCase("standard")]
	[TestCase("community")]
	[TestCase(" Standard")]
	public void Validate_LauncherDownloads_UnknownEdition_Rejects(string edition)
	{
		var hash = new string('A', FeedRules.Sha256HexLength);
		var feed = Patched($$$"""{"op":"add","path":"/Launchers/0/Downloads/{{{edition}}}","value":{"S3Path":"Launchers/other.exe","Hash":"{{{hash}}}"}}""");

		Assert.That(() => FeedSchema.Validate(feed), Throws.ArgumentException.With.Message.Contains("Downloads"));
	}

	[TestCase(nameof(LauncherEdition.Standard))]
	[TestCase(nameof(LauncherEdition.Community))]
	public void Validate_LauncherDownloads_SingleCanonicalEdition_RemainsValid(string keptEdition)
	{
		var removedEdition = keptEdition == nameof(LauncherEdition.Standard)
			? nameof(LauncherEdition.Community)
			: nameof(LauncherEdition.Standard);
		var feed = Patched($$"""{"op":"remove","path":"/Launchers/0/Downloads/{{removedEdition}}"}""");

		Assert.Multiple(() =>
		{
			Assert.That(() => FeedSchema.Validate(feed), Throws.Nothing);
			Assert.That(FeedValidator.Validate(FeedJson.Deserialize(feed.ToJsonString())), Is.Empty);
		});
	}

	[TestCase("/mods")]
	[TestCase("/Mods/01/Name")]
	[TestCase("/Mods/0/Name/en")]
	[TestCase("/Mods/0/Items/0/Placement/Kind")]
	[TestCase("/BetaVersions/a~2b")]
	[TestCase("/Launchers/0/Downloads/Unknown")]
	[TestCase("/Launchers/0/Downloads/standard")]
	public void Get_InvalidWirePath_RejectsRequest(string path)
	{
		Assert.That(() => FeedSchema.Get(path), Throws.ArgumentException);
	}

	[Test]
	public void Validate_StoredFeedWithExtensions_AcceptsLauncherWireShape()
	{
		var feed = JsonNode.Parse(FeedFixtures.StoredFeedJson())!;
		feed["FutureField"] = new JsonArray(null, 2);
		feed["SkyrimDownloadInfo"]!["FutureFlag"] = true;

		FeedSchema.Validate(feed);

		Assert.That(feed["SkyrimDownloadInfo"]!["FutureFlag"]!.GetValue<bool>(), Is.True);
	}

	[TestCase("Mods", "[null]")]
	[TestCase("SponsorRoleIds", "[123]")]
	[TestCase("BetaVersions", "[]")]
	[TestCase("BetaVersions", "{\"hash\":null}")]
	[TestCase("SkyrimDownloadInfo", "{}")]
	[TestCase("ModCategories", "[{\"Id\":\"a\",\"Title\":{\"en\":null}}]")]
	public void Validate_MalformedKnownField_RejectsBeforeDefaultsCanHideIt(string field, string json)
	{
		var feed = JsonNode.Parse(FeedFixtures.StoredFeedJson())!;
		feed[field] = JsonNode.Parse(json);

		Assert.That(() => FeedSchema.Validate(feed), Throws.ArgumentException.With.Message.Contains(field));
	}

	[TestCase("""{"op":"replace","path":"/Mods/0/ScreenshotPaths","value":"Shots/1.png"}""")]
	[TestCase("""{"op":"replace","path":"/Mods/0/ScreenshotPaths","value":[1]}""")]
	[TestCase("""{"op":"replace","path":"/Mods/0/ScreenshotPaths","value":null}""")]
	public void Validate_MalformedModScreenshotPaths_RejectsAtModPath(string operation)
	{
		var feed = Patched(operation);

		Assert.That(() => FeedSchema.Validate(feed), Throws.ArgumentException.With.Message.Contains("ScreenshotPaths"));
	}

	[Test]
	public void Validate_RemovingOneOfMultipleScreenshotPaths_RemainsValid()
	{
		var feed = Patched("""{"op":"remove","path":"/Mods/0/ScreenshotPaths/1"}""");

		Assert.Multiple(() =>
		{
			Assert.That(() => FeedSchema.Validate(feed), Throws.Nothing);
			Assert.That(FeedValidator.Validate(FeedJson.Deserialize(feed.ToJsonString())), Is.Empty);
		});
	}

	[Test]
	public void Validate_RemovingScreenshotPathsProperty_RemainsValid()
	{
		var feed = Patched("""{"op":"remove","path":"/Mods/0/ScreenshotPaths"}""");

		Assert.Multiple(() =>
		{
			Assert.That(() => FeedSchema.Validate(feed), Throws.Nothing);
			Assert.That(FeedValidator.Validate(FeedJson.Deserialize(feed.ToJsonString())), Is.Empty);
			Assert.That(feed["Mods"]![0]!.AsObject().ContainsKey("ScreenshotPaths"), Is.False);
		});
	}

	[Test]
	public void Validate_RemovingLastScreenshotPath_RejectsEmptyArray()
	{
		var feed = Patched(
			"""{"op":"replace","path":"/Mods/0/ScreenshotPaths","value":["Shots/only.png"]}""",
			"""{"op":"remove","path":"/Mods/0/ScreenshotPaths/0"}""");

		Assert.That(() => FeedSchema.Validate(feed), Throws.ArgumentException.With.Message.Contains("ScreenshotPaths"));
	}

	[TestCase("""{"Paths":["a"],"$type":"RemoveFileSystemItem"}""", "Actions")]
	[TestCase("""{"$type":"Unknown"}""", "Actions")]
	[TestCase("""{"$type":"ActivateMods","Mods":["x"]}""", "Actions")]
	[TestCase("""{"$type":"InstallMod","DownloadInfo":{"S3Path":"x","Hash":"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"},"ModName":"m","Placement":{"$type":"NextToMod","ModName":"n","Side":"Left"}}""", "Side")]
	public void Validate_InvalidAction_RejectsAtActionPath(string action, string expectedField)
	{
		var feed = JsonNode.Parse(FeedFixtures.StoredFeedJson())!;
		feed["Mods"]![0]!["Items"]![0]!["InstallSteps"] = new JsonArray(new JsonObject
		{
			["Actions"] = new JsonArray(JsonNode.Parse(action)),
		});

		Assert.That(() => FeedSchema.Validate(feed), Throws.ArgumentException.With.Message.Contains(expectedField));
	}

	[TestCase("""{"$type":"Unknown"}""")]
	[TestCase("""{"$type":"Nothing","Extra":1}""")]
	[TestCase("null")]
	[TestCase("\"Nothing\"")]
	public void Validate_InvalidComponentDefaultChoice_RejectsAtDefaultChoicePath(string defaultChoice)
	{
		var feed = JsonNode.Parse(FeedFixtures.StoredFeedJson())!;
		feed["InstallComponents"]![1]!["DefaultChoice"] = JsonNode.Parse(defaultChoice);

		Assert.That(() => FeedSchema.Validate(feed), Throws.ArgumentException.With.Message.Contains("DefaultChoice"));
	}

	[TestCase("InstallMod", "FOMOD|activates|does not resolve dependencies|retained|placement")]
	[TestCase("SelectRequiredMod", "active|installed|fails|SelectedMod|without installing")]
	[TestCase("SelectChoices", "every installation|true|false|unique")]
	[TestCase("ActivateMods", "installed|plugins|opposite state")]
	[TestCase("ActivatePlugins", "plugins.txt|Mod Organizer|missing|opposite state")]
	[TestCase("RemoveFileSystemItem", "mixed literal|recursively|missing paths|FailOnFailedDelete|does not suppress invalid paths|rooted|'..'|Skyrim root|backup|modpack patches never roll back")]
	[TestCase("ExtractArchive", "whole|overwriting|empty DestinationPath|rooted|'..'|backup|modpack patches never roll back")]
	[TestCase("MergePlugins", "relative order|enabled states|can be added|unlisted|loadorder.txt|backup|modpack patches never roll back")]
	[TestCase("ChangeProfile", "existing|subsequent actions|modpack profile")]
	public void Get_Action_DescribesItsConcreteSemantics(string action, string requiredPhrases)
	{
		var variant = ActionVariant(action);

		Assert.That(variant["description"]?.GetValue<string>(), Is.Not.Null.And.Not.Empty);
		foreach (var phrase in requiredPhrases.Split('|'))
		{
			Assert.That(variant["description"]!.GetValue<string>(), Does.Contain(phrase).IgnoreCase, phrase);
		}
	}

	[Test]
	public void Get_ActionFields_UseExistingDescriptionConventionAndClarifyLimits()
	{
		var removal = ActionVariant("RemoveFileSystemItem")["properties"]!;
		var extraction = ActionVariant("ExtractArchive")["properties"]!;
		var merge = ActionVariant("MergePlugins")["properties"]!;

		Assert.Multiple(() =>
		{
			Assert.That(removal["Paths"]!["description"]!.GetValue<string>(), Does.Contain("recursively").And.Contain("missing").And.Contain("Never target"));
			Assert.That(removal["FailOnFailedDelete"]!["description"]!.GetValue<string>(), Does.Contain("default true").And.Contain("does not suppress invalid paths"));
			Assert.That(extraction["DestinationPath"]!["description"]!.GetValue<string>(), Does.Contain("empty string").And.Contain("rooted").And.Contain("'..'"));
			Assert.That(merge["DownloadInfo"]!["description"]!.GetValue<string>(), Does.Contain("relative order").And.Contain("unlisted").And.Contain("loadorder.txt"));
		});
	}

	[Test]
	public void Get_StructuralConstraints_AreKeyedByOwningTypeAndProperty()
	{
		Assert.Multiple(() =>
		{
			Assert.That(FeedSchema.Get("/Mods/0/Items/0/InstallSteps/0/Actions")!["minItems"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(FeedSchema.Get("/Mods/-/ScreenshotPaths")!["minItems"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(FeedSchema.Get("/Mods/0/Items/0/InstallSteps/0/Actions/-/Steps")!["minItems"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(FeedSchema.Get("/Mods/0/Items/0/InstallSteps/0/Actions/-/Steps/-/Options")!["minItems"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(ActionVariant("SelectRequiredMod")["properties"]!["Mods"]!["minItems"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(ActionVariant("ActivateMods")["properties"]!["Mods"]!["minItems"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(ActionVariant("ActivatePlugins")["properties"]!["Plugins"]!["minItems"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(ActionVariant("RemoveFileSystemItem")["properties"]!["Paths"]!["minItems"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(FeedSchema.Get("/Mods/0/Items/0/Dependencies/-/Mods")!["minItems"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(FeedSchema.Get("/Mods/0/Items/0/InstallSteps/0/Condition/StepIndex")!["minimum"]!.GetValue<int>(), Is.EqualTo(0));
		});
	}

	[TestCase("/Mods/-/Name")]
	[TestCase("/Mods/-/CategoryId")]
	[TestCase("/Mods/-/LogoPath")]
	[TestCase("/SkyrimDownloadInfo/S3Path")]
	[TestCase("/Mods/-/Items/-/InstallSteps/-/Condition/Key")]
	[TestCase("/Mods/-/Items/-/InstallSteps/-/Condition/Value")]
	[TestCase("/Mods/-/Items/-/InstallSteps/-/Actions/-/ModName")]
	[TestCase("/Mods/-/Items/-/InstallSteps/-/Actions/-/ProfileName")]
	[TestCase("/Mods/-/Items/-/InstallSteps/-/Actions/-/Steps/-/Options/-/Id")]
	public void Get_RequiredNamesIdsPathsAndConditionValues_AreNonBlank(string path)
	{
		var schema = FeedSchema.Get(path);

		Assert.Multiple(() =>
		{
			Assert.That(schema["type"]!.GetValue<string>(), Is.EqualTo("string"));
			Assert.That(schema["minLength"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(schema["pattern"]!.GetValue<string>(), Is.EqualTo("\\S"));
		});
	}

	[TestCase("/ModCategories/-/Title")]
	[TestCase("/ModCategories/-/Description")]
	[TestCase("/Mods/-/DisplayName")]
	[TestCase("/Mods/-/DescriptionPath")]
	[TestCase("/InstallComponents/-/Options/-/Description")]
	[TestCase("/Mods/-/Items/-/InstallSteps/-/Actions/-/Steps/-/Options/-/Description")]
	public void Get_LocalizedMaps_RequireAtLeastOneNonBlankTranslation(string path)
	{
		var schema = FeedSchema.Get(path);
		var entry = schema["additionalProperties"]!;

		Assert.Multiple(() =>
		{
			Assert.That(schema["minProperties"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(entry["minLength"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(entry["pattern"]!.GetValue<string>(), Is.EqualTo("\\S"));
		});
	}

	[Test]
	public void Get_OptionalFields_PublishDefaultsAndPreserveRequiredActivateSelectionAndDestination()
	{
		var choices = ActionVariant("SelectChoices")["properties"]!["Steps"]!["items"]!;
		var option = choices["properties"]!["Options"]!["items"]!["properties"]!;
		var step = FeedSchema.Get("/Mods/0/Items/0/InstallSteps/0")!;
		var destination = ActionVariant("ExtractArchive")["properties"]!["DestinationPath"]!;

		Assert.Multiple(() =>
		{
			Assert.That(ActionVariant("RemoveFileSystemItem")["properties"]!["FailOnFailedDelete"]!["default"]!.GetValue<bool>(), Is.True);
			Assert.That(step["properties"]!["CanRollback"]!["default"]!.GetValue<bool>(), Is.False);
			Assert.That(option["IsRequired"]!["default"]!.GetValue<bool>(), Is.False);
			Assert.That(option["IsSelectedByDefault"]!["default"]!.GetValue<bool>(), Is.False);
			Assert.That(FeedSchema.Get("/InstallComponents/-/Options/-/IsDefault")!["default"]!.GetValue<bool>(), Is.False);
			Assert.That(FeedSchema.Get("/InstallComponents/-/Options/-")!["required"]!.AsArray()
				.Select(field => field!.GetValue<string>()), Does.Not.Contain("Description"));
			Assert.That(FeedSchema.Get("/InstallComponents/-/Options/-/Description")!["minProperties"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(destination["type"]!.GetValue<string>(), Is.EqualTo("string"));
			Assert.That(destination["pattern"], Is.Null);
			Assert.That(destination["minLength"], Is.Null);
			Assert.That(choices["required"]!.AsArray().Select(x => x!.GetValue<string>()), Does.Contain("SelectionMode"));
			Assert.That(ActionVariant("ActivateMods")["required"]!.AsArray().Select(x => x!.GetValue<string>()), Does.Contain("Activate"));
			Assert.That(ActionVariant("ActivatePlugins")["required"]!.AsArray().Select(x => x!.GetValue<string>()), Does.Contain("Activate"));
			Assert.That(ActionVariant("ExtractArchive")["required"]!.AsArray().Select(x => x!.GetValue<string>()), Does.Contain("DestinationPath"));
		});
	}

	[TestCase("/SkyrimDownloadInfo")]
	[TestCase("/SevenZipDownloadInfo")]
	[TestCase("/Launchers/-/Downloads/Standard")]
	[TestCase("/Launchers/-/Downloads/Community")]
	[TestCase("/Modpacks/-/DownloadInfo")]
	[TestCase("/Modpacks/-/Patches/-/DownloadInfo")]
	[TestCase("/Mods/-/Items/-/ArchiveDownloadInfo")]
	[TestCase("/Mods/-/Items/-/Patches/-/DownloadInfo")]
	[TestCase("/Mods/-/Items/-/InstallSteps/-/Actions/-/DownloadInfo")]
	[TestCase("/Prerequisites/-/DownloadInfo")]
	public void Get_DownloadInfo_RequiresBothPathAndExactSha256Hash(string path)
	{
		var schema = FeedSchema.Get(path);
		var hash = schema["properties"]!["Hash"]!;

		Assert.Multiple(() =>
		{
			Assert.That(schema["required"]!.AsArray().Select(x => x!.GetValue<string>()),
				Is.EquivalentTo(new[] { "S3Path", "Hash" }));
			Assert.That(schema["properties"]!["S3Path"]!["minLength"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(schema["properties"]!["S3Path"]!["pattern"]!.GetValue<string>(), Is.EqualTo("\\S"));
			Assert.That(hash["type"]!.GetValue<string>(), Is.EqualTo("string"));
			Assert.That(hash["format"]!.GetValue<string>(), Is.EqualTo("sha256"));
			Assert.That(hash["minLength"]!.GetValue<int>(), Is.EqualTo(FeedRules.Sha256HexLength));
			Assert.That(hash["maxLength"]!.GetValue<int>(), Is.EqualTo(FeedRules.Sha256HexLength));
			Assert.That(hash["pattern"]!.GetValue<string>(), Is.EqualTo($"^[0-9A-Fa-f]{{{FeedRules.Sha256HexLength}}}$"));
		});
	}

	[TestCase("/Mods/0/Items/0/InstallSteps/0/Actions/-")]
	[TestCase("/Mods/0/Items/0/Patches/0/InstallSteps/0/Actions/-")]
	[TestCase("/Modpacks/0/Patches/0/InstallSteps/0/Actions/-")]
	public void Get_RepeatedInstallSteps_ReturnStandaloneActionSubtrees(string path)
	{
		var actions = FeedSchema.Get(path);
		var arrayPath = path.EndsWith("/-", StringComparison.Ordinal) ? path[..^2] : path;
		var actionsArray = FeedSchema.Get(arrayPath);

		Assert.Multiple(() =>
		{
			Assert.That(actionsArray["minItems"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(actions["oneOf"], Is.Not.Null);
			Assert.That(actions["oneOf"]!.AsArray().Select(x => ActionName(x!)), Is.EquivalentTo(new[]
			{
				"InstallMod", "SelectRequiredMod", "SelectChoices", "ActivateMods", "ActivatePlugins",
				"RemoveFileSystemItem", "ExtractArchive", "MergePlugins", "ChangeProfile",
			}));
		});

		var variant = actions["oneOf"]!.AsArray().Single(x => ActionName(x!) == "RemoveFileSystemItem")!;
		Assert.That(variant["properties"]!["Paths"]!["minItems"]!.GetValue<int>(), Is.EqualTo(1));
		variant["description"] = "mutated";
		Assert.That(FeedSchema.Get(path)["oneOf"]!.AsArray().Single(x => ActionName(x!) == "RemoveFileSystemItem")!["description"]!.GetValue<string>(),
			Is.Not.EqualTo("mutated"));
	}

	[Test]
	public void Get_RootSchema_InlinesConstraintsAcrossModModPatchAndModpackPatchInstallSteps()
	{
		var root = FeedSchema.Get("");
		var modActions = root["properties"]!["Mods"]!["items"]!["properties"]!["Items"]!["items"]!["properties"]!["InstallSteps"]!["items"]!["properties"]!["Actions"]!;
		var modPatchActions = root["properties"]!["Mods"]!["items"]!["properties"]!["Items"]!["items"]!["properties"]!["Patches"]!["items"]!["properties"]!["InstallSteps"]!["items"]!["properties"]!["Actions"]!;
		var modpackPatchActions = root["properties"]!["Modpacks"]!["items"]!["properties"]!["Patches"]!["items"]!["properties"]!["InstallSteps"]!["items"]!["properties"]!["Actions"]!;

		Assert.Multiple(() =>
		{
			Assert.That(ContainsReference(root), Is.False);
			Assert.That(modActions["minItems"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(modPatchActions["minItems"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(modpackPatchActions["minItems"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(modActions["items"]!["oneOf"], Is.Not.Null);
			Assert.That(modPatchActions["items"]!["oneOf"], Is.Not.Null);
			Assert.That(modpackPatchActions["items"]!["oneOf"], Is.Not.Null);
		});
	}

	private static bool ContainsReference(JsonNode node) => node switch
	{
		JsonObject obj => obj.ContainsKey("$ref") || obj.Any(property => ContainsReference(property.Value!)),
		JsonArray array => array.Any(item => ContainsReference(item!)),
		_ => false,
	};

	[Test]
	public void Get_SharedDownloadInfoSchema_KeepsFieldAndMergedDescriptionsAndClones()
	{
		var first = FeedSchema.Get("/Mods/0/Items/0/InstallSteps/0/Actions/-/DownloadInfo");
		var second = FeedSchema.Get("/Modpacks/0/Patches/0/InstallSteps/0/Actions/-/DownloadInfo");

		Assert.Multiple(() =>
		{
			Assert.That(first["description"]!.GetValue<string>(), Does.Contain("InstallMod").And.Contain("ExtractArchive").And.Contain("MergePlugins"));
			Assert.That(first["properties"]!["S3Path"]!["description"]!.GetValue<string>(), Is.Not.Empty);
			Assert.That(first["properties"]!["Hash"]!["description"]!.GetValue<string>(), Does.Contain("SHA-256"));
			Assert.That(JsonNode.DeepEquals(first, second), Is.True);
		});
		first["description"] = "mutated";
		Assert.That(second["description"]!.GetValue<string>(), Is.Not.EqualTo("mutated"));
	}

	[TestCase("""{"op":"replace","path":"/Mods/0/Items/0/InstallSteps/0/Actions","value":[]}""", "Нужно хотя бы одно действие.")]
	[TestCase("""{"op":"add","path":"/Mods/0/Items/0/InstallSteps/0/Actions/-","value":{"$type":"SelectChoices","Title":{"ru":"x"},"Steps":[]}}""", "Страницы")]
	[TestCase("""{"op":"add","path":"/Mods/0/Items/0/InstallSteps/0/Actions/-","value":{"$type":"SelectChoices","Title":{"ru":"x"},"Steps":[{"Title":{"ru":"y"},"SelectionMode":"Any","Options":[]}]}}""", "Варианты")]
	[TestCase("""{"op":"add","path":"/Mods/0/Items/0/InstallSteps/0/Actions/-","value":{"$type":"ActivateMods","Activate":true,"Mods":[]}}""", "Моды")]
	[TestCase("""{"op":"add","path":"/Mods/0/Items/0/InstallSteps/0/Actions/-","value":{"$type":"ActivatePlugins","Activate":false,"Plugins":[]}}""", "Плагины")]
	[TestCase("""{"op":"add","path":"/Mods/0/Items/0/InstallSteps/0/Actions/-","value":{"$type":"RemoveFileSystemItem","Paths":[]}}""", "Пути")]
	[TestCase("""{"op":"replace","path":"/Mods/0/Name","value":" "}""", "› Имя")]
	[TestCase("""{"op":"replace","path":"/ModCategories/0/Id","value":" "}""", "› Идентификатор")]
	[TestCase("""{"op":"replace","path":"/SkyrimDownloadInfo/S3Path","value":" "}""", "› Путь S3")]
	[TestCase("""{"op":"replace","path":"/Mods/4/Items/0/InstallSteps/1/Condition/Key","value":" "}""", "› Условие › Ключ")]
	[TestCase("""{"op":"replace","path":"/Mods/4/Items/0/InstallSteps/1/Condition/Value","value":" "}""", "› Условие › Значение")]
	[TestCase("""{"op":"replace","path":"/ModCategories/0/Title","value":{}}""", "› Заголовок")]
	[TestCase("""{"op":"replace","path":"/ModCategories/0/Title/ru","value":" "}""", "› Заголовок › ru")]
	[TestCase("""{"op":"replace","path":"/Mods/4/Items/0/InstallSteps/1/Condition/StepIndex","value":-1}""", "предыдущий шаг")]
	public void Validate_StructuralBoundary_IsRejectedByFeedValidator(string operation, string expected)
	{
		var feed = Patched(operation);
		var errors = FeedValidator.Validate(FeedJson.Deserialize(feed.ToJsonString()));

		Assert.That(errors.Any(error => error.Location.Contains(expected, StringComparison.Ordinal)
			|| error.Message.Contains(expected, StringComparison.Ordinal)), Is.True,
			$"Expected '{expected}', got: {string.Join("; ", errors.Select(error => $"{error.Location}: {error.Message}"))}");
	}

	[Test]
	public void Validate_ActionPaths_AllowMixedLiteralRecursivePathsAndEmptyDestination()
	{
		var feed = Patched(
			"""{"op":"replace","path":"/Mods/0/Items/0/InstallSteps/0/Actions/1","value":{"$type":"RemoveFileSystemItem","Paths":["Data/file.esp","Data/nested directory/subdir","Data/old.pex"],"FailOnFailedDelete":false}}""",
			"""{"op":"replace","path":"/Mods/0/Items/0/InstallSteps/0/Actions/2","value":{"$type":"ExtractArchive","DownloadInfo":{"S3Path":"Mods/a.7z","Hash":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"},"DestinationPath":""}}""");

		Assert.That(() => FeedSchema.Validate(feed), Throws.Nothing);
	}

	[Test]
	public void Validate_ActionPaths_DoNotImposeRuntimeRootedOrParentRestrictionsAtSchemaTime()
	{
		// The schema only requires nonempty lists and warns in descriptions/guides; runtime path checks reject
		// rooted paths and '..', and callers must never target the Skyrim root.
		var feed = Patched(
			"""{"op":"replace","path":"/Mods/0/Items/0/InstallSteps/0/Actions/1","value":{"$type":"RemoveFileSystemItem","Paths":["..\\outside","C:\\absolute",""]}}""",
			"""{"op":"replace","path":"/Mods/0/Items/0/InstallSteps/0/Actions/2","value":{"$type":"ExtractArchive","DownloadInfo":{"S3Path":"Mods/a.7z","Hash":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"},"DestinationPath":"..\\outside"}}""");

		Assert.That(() => FeedSchema.Validate(feed), Throws.Nothing);
	}

	[TestCase("/SkyrimDownloadInfo/Hash")]
	[TestCase("/Launchers/0/Downloads/Standard/Hash")]
	[TestCase("/Launchers/0/Downloads/Community/Hash")]
	[TestCase("/Modpacks/0/DownloadInfo/Hash")]
	[TestCase("/Modpacks/0/Patches/0/DownloadInfo/Hash")]
	[TestCase("/Mods/0/Items/0/ArchiveDownloadInfo/Hash")]
	[TestCase("/Mods/0/Items/0/InstallSteps/0/Actions/2/DownloadInfo/Hash")]
	[TestCase("/Prerequisites/0/DownloadInfo/Hash")]
	public void Validate_MissingDownloadHash_Rejects(string hashPath)
	{
		var feed = Patched($$"""{"op":"remove","path":"{{hashPath}}"}""");

		Assert.That(() => FeedSchema.Validate(feed), Throws.ArgumentException.With.Message.Contains("Hash"));
	}

	[Test]
	public void Validate_DownloadHash_AcceptsExactAsciiHexAndRejectsInvalidValues()
	{
		foreach (var valid in new[] { new string('a', FeedRules.Sha256HexLength), new string('A', FeedRules.Sha256HexLength) })
		{
			var feed = Patched($$"""{"op":"replace","path":"/SkyrimDownloadInfo/Hash","value":"{{valid}}"}""");
			Assert.That(() => FeedSchema.Validate(feed), Throws.Nothing);
		}

		foreach (var invalid in new[]
		{
			"", "ABC", new string('a', FeedRules.Sha256HexLength - 1), new string('a', FeedRules.Sha256HexLength + 1),
			new string('g', FeedRules.Sha256HexLength), $" {new string('a', FeedRules.Sha256HexLength)} ",
			$"{new string('a', FeedRules.Sha256HexLength)}\n",
		})
		{
			var feed = Patched($$"""{"op":"replace","path":"/SkyrimDownloadInfo/Hash","value":{{JsonSerializer.Serialize(invalid)}}}""");
			Assert.That(() => FeedSchema.Validate(feed), Throws.ArgumentException, invalid);
		}
	}

	[TestCase("""{"op":"replace","path":"/Launchers/0/Downloads/Standard","value":{"S3Path":"Launchers/new.exe"}}""")]
	[TestCase("""{"op":"add","path":"/Mods/0/Items/0/InstallSteps/0/Actions/-","value":{"$type":"InstallMod","DownloadInfo":{"S3Path":"Mods/a.7z"},"ModName":"A"}}""")]
	public void Validate_OmittedDownloadHash_Rejects(string operation)
	{
		var feed = Patched(operation);

		Assert.That(() => FeedSchema.Validate(feed), Throws.ArgumentException.With.Message.Contains("Hash"));
	}

	private static JsonNode ActionVariant(string action) => FeedSchema.Get("/Mods/0/Items/0/InstallSteps/0/Actions/-")["oneOf"]!
		.AsArray().Single(variant => ActionName(variant!) == action)!;

	private static string ActionName(JsonNode variant) =>
		variant["properties"]![TypeDiscriminatorName]!["const"]!.GetValue<string>();

	private const string TypeDiscriminatorName = "$type";

	private static JsonNode Patched(params string[] operations) =>
		FeedDocument.Apply(JsonNode.Parse(FeedFixtures.StoredFeedJson())!,
			JsonElement.Parse($"[{string.Join(",", operations)}]").EnumerateArray().ToArray());
}
