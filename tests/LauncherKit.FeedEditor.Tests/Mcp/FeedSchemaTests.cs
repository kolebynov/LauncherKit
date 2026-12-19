using System.Text.Json.Nodes;
using LauncherKit.FeedEditor.Mcp;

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

	[TestCase("/Mods/1/DisplayName/en")]
	[TestCase("/BetaVersions/hash~1with~0escapes")]
	[TestCase("/Mods/0/Items/9/Dependencies/-/Mods/0/VersionRange")]
	[TestCase("/Modpacks/0/Patches/0/InstallSteps/-/Actions/0/Steps/0/Options/0/Description/ru")]
	[TestCase("/Mods/3/Items/0/Patches/0/InstallSteps/0/Actions/0/DownloadInfo/Hash")]
	[TestCase("/Launchers/-/DownloadInfo/S3Path")]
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
	[TestCase("/ModCategories/-/Description/en", "Inline Markdown")]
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

	[TestCase("/mods")]
	[TestCase("/Mods/01/Name")]
	[TestCase("/Mods/0/Name/en")]
	[TestCase("/Mods/0/Items/0/Placement/Kind")]
	[TestCase("/BetaVersions/a~2b")]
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

	[TestCase("""{"Paths":["a"],"$type":"RemoveFileSystemItem"}""")]
	[TestCase("""{"$type":"Unknown"}""")]
	[TestCase("""{"$type":"ActivateMods","Mods":["x"]}""")]
	[TestCase("""{"$type":"InstallMod","DownloadInfo":{"S3Path":"x"},"ModName":"m","Placement":{"$type":"NextToMod","ModName":"n","Side":"Left"}}""")]
	public void Validate_InvalidAction_RejectsAtActionPath(string action)
	{
		var feed = JsonNode.Parse(FeedFixtures.StoredFeedJson())!;
		feed["Mods"]![0]!["Items"]![0]!["InstallSteps"] = new JsonArray(new JsonObject
		{
			["Actions"] = new JsonArray(JsonNode.Parse(action)),
		});

		Assert.That(() => FeedSchema.Validate(feed), Throws.ArgumentException.With.Message.Contains("Actions"));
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
}
