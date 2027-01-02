using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using LauncherKit.FeedEditor.Feed;
using LauncherKit.FeedEditor.Feed.Json;
using LauncherKit.Infrastructure;

namespace LauncherKit.FeedEditor.Mcp;

/// <summary>The editor's JSON contract, independent of the contents of any particular feed.</summary>
public static class FeedSchema
{
	private const string DiscriminatorDescription = "The first property must be $type. No other $-prefixed properties are allowed.";
	private const string NonBlankPattern = "\\S";

	private static readonly string Sha256Pattern = $"^[0-9A-Fa-f]{{{FeedRules.Sha256HexLength}}}$";

	private static readonly (Type Owner, string Property)[] NonEmptyArrays =
	[
		(typeof(ModModel), nameof(ModModel.ScreenshotPaths)),
		(typeof(ModInstallStepModel), nameof(ModInstallStepModel.Actions)),
		(typeof(SelectChoicesAction), nameof(SelectChoicesAction.Steps)),
		(typeof(ChoiceStepModel), nameof(ChoiceStepModel.Options)),
		(typeof(SelectRequiredModAction), nameof(SelectRequiredModAction.Mods)),
		(typeof(ActivateModsAction), nameof(ActivateModsAction.Mods)),
		(typeof(ActivatePluginsAction), nameof(ActivatePluginsAction.Plugins)),
		(typeof(RemoveFileSystemItemAction), nameof(RemoveFileSystemItemAction.Paths)),
		(typeof(AnotherModDependency), nameof(AnotherModDependency.Mods)),
	];

	private static readonly JsonSchemaExporterOptions Options = new()
	{
		TreatNullObliviousAsNonNullable = true,
		TransformSchemaNode = Transform,
	};

	private static readonly JsonNode Root = FeedJsonContext.Default.FeedModel.GetJsonSchemaAsNode(Options);

	public static JsonNode Get(string path)
	{
		var schema = Root;
		JsonArray? cases = null;
		string? caseField = null;
		foreach (var segment in FeedDocument.Segments(path))
		{
			if (schema["oneOf"] is JsonArray variants && segment != TypeDiscriminator.PropertyName)
			{
				cases = variants;
				caseField = segment;
			}
			else if (caseField != null && schema["items"]?["type"]?.GetValue<string>() != "string")
			{
				caseField = null;
			}

			schema = Child(schema, segment) ?? throw new ArgumentException($"Unknown feed schema path '{path}'.", nameof(path));
		}

		var result = schema.DeepClone();
		if (cases != null && caseField != null)
		{
			// A path does not select a case. Keep the shared wire shape but explain each applicable use.
			var description = CaseDescriptions(cases, caseField);
			result["description"] = description;
			if (result["items"] is JsonObject items && items["type"]?.GetValue<string>() == "string")
			{
				items["description"] = description;
			}
		}

		return result;
	}

	private static string CaseDescriptions(JsonArray cases, string field) => string.Join(" ", cases
		.Where(variant => variant!["properties"]![field] != null)
		.Select(variant => $"{CaseName(variant!)}: {variant!["properties"]![field]!["description"]}"));

	private static JsonNode? Child(JsonNode schema, string segment)
	{
		if (schema["oneOf"] is JsonArray cases)
		{
			if (segment == TypeDiscriminator.PropertyName)
			{
				var names = new JsonArray();
				foreach (var variant in cases)
				{
					names.Add(CaseName(variant!));
				}

				return new JsonObject { ["type"] = "string", ["enum"] = names, ["description"] = DiscriminatorDescription };
			}

			// Fields shared by multiple cases (e.g. DownloadInfo) have the same wire shape.
			return cases.Select(variant => variant!["properties"]![segment]).FirstOrDefault(property => property != null);
		}

		if (schema["items"] is { } items)
		{
			return segment == "-" || FeedDocument.IsIndex(segment) ? items : null;
		}

		return schema["properties"]?[segment] ?? schema["additionalProperties"] as JsonObject;
	}

	private static JsonNode Transform(JsonSchemaExporterContext context, JsonNode schema)
	{
		var info = context.TypeInfo;
		if (context.PropertyInfo?.Name == nameof(FeedModel.BetaVersions))
		{
			return new JsonObject
			{
				["type"] = "object",
				["additionalProperties"] = new JsonObject
				{
					["type"] = "string",
					["description"] = "NuGet range of modpack prereleases unlocked by the hashed beta code used as this key.",
				},
			};
		}

		// The exporter can omit "items" entirely for elements handled by a custom converter.
		if (info.ElementType == typeof(ModInstallActionModel))
		{
			var json = FeedJsonContext.Default;
			var items = Cases(
				Case("InstallMod", json.InstallModAction),
				Case("SelectRequiredMod", json.SelectRequiredModAction),
				Case("SelectChoices", json.SelectChoicesAction),
				Case("ActivateMods", json.ActivateModsAction),
				Case("ActivatePlugins", json.ActivatePluginsAction),
				Case("RemoveFileSystemItem", json.RemoveFileSystemItemAction),
				Case("ExtractArchive", json.ExtractArchiveAction),
				Case("MergePlugins", json.MergePluginsAction),
				Case("ChangeProfile", json.ChangeProfileAction));
			return new JsonObject { ["type"] = "array", ["items"] = items };
		}

		if (info.ElementType == typeof(ModDependencyModel))
		{
			var items = Cases(Case("AnotherMod", FeedJsonContext.Default.AnotherModDependency));
			return new JsonObject { ["type"] = "array", ["items"] = items };
		}

		if (info.Type == typeof(ModInstallActionModel) || info.Type == typeof(ModDependencyModel))
		{
			return schema;
		}

		if (info.Type == typeof(ModPlacementModel))
		{
			return Cases(
				CaseObject("UnderSeparator", new JsonObject
				{
					["Separator"] = new JsonObject
					{
						["type"] = "string",
						["minLength"] = 1,
						["pattern"] = NonBlankPattern,
						["description"] = "Displayed separator name without the _separator suffix. Created if missing.",
					},
				}),
				CaseObject("NextToMod", new JsonObject
				{
					["ModName"] = new JsonObject
					{
						["type"] = "string",
						["minLength"] = 1,
						["pattern"] = NonBlankPattern,
						["description"] = "Neighbor in the Mod Organizer list. If absent, placement stays unchanged.",
					},
					["Side"] = new JsonObject
					{
						["type"] = "string",
						["enum"] = new JsonArray("Above", "Below"),
						["description"] = "Position relative to the named mod as displayed in Mod Organizer. Below has higher priority.",
					},
				}));
		}

		if (info.Type == typeof(ModComponentDefaultChoice))
		{
			return Cases(
				CaseObject(nameof(ModComponentDefaultChoice.Nothing), new JsonObject()),
				CaseObject(nameof(ModComponentDefaultChoice.Install), new JsonObject()),
				CaseObject(nameof(ModComponentDefaultChoice.NotInstall), new JsonObject()));
		}

		// The feed graph is acyclic. Inline repeated types so every subtree is a standalone schema.
		if (schema["$ref"] != null)
		{
			return info.GetJsonSchemaAsNode(Options);
		}

		// FeedJson omits null properties. Describe the canonical wire form, not the editor's nullable setters.
		if (schema["type"] is JsonArray types)
		{
			schema["type"] = types.Single(type => type!.GetValue<string>() != "null")!.DeepClone();
		}
		else if (schema["enum"] != null)
		{
			schema["type"] = "string";
		}

		if (info.Kind == JsonTypeInfoKind.Object)
		{
			if (info.Type.GetCustomAttributes(typeof(DescriptionAttribute), inherit: false) is [DescriptionAttribute typeDescription])
			{
				schema["description"] = typeDescription.Description;
			}

			var required = new JsonArray();
			foreach (var property in info.Properties)
			{
				var isRequired = IsRequired(property);
				if (isRequired)
				{
					required.Add(property.Name);
				}

				var field = schema["properties"]![property.Name]!;
				if (property.AttributeProvider?.GetCustomAttributes(typeof(DescriptionAttribute), inherit: false)
					is [DescriptionAttribute attribute])
				{
					Describe(field, attribute.Description, property.PropertyType);
				}

				ApplyMetadata(info.Type, property, field, isRequired);
			}

			if (info.Type == typeof(DownloadInfoModel))
			{
				EnsureRequired(required, nameof(DownloadInfoModel.S3Path));
				EnsureRequired(required, nameof(DownloadInfoModel.Hash));
				var hash = schema["properties"]![nameof(DownloadInfoModel.Hash)]!;
				hash["minLength"] = FeedRules.Sha256HexLength;
				hash["maxLength"] = FeedRules.Sha256HexLength;
				hash["pattern"] = Sha256Pattern;
				hash["format"] = "sha256";
			}

			schema["required"] = required;
		}

		return schema;
	}

	/// <summary>Applies structural constraints keyed by the owning type and property, never by field name alone.</summary>
	private static void ApplyMetadata(Type owner, JsonPropertyInfo property, JsonNode field, bool required)
	{
		var name = property.Name;
		if (owner == typeof(LauncherModel) && name == nameof(LauncherModel.Downloads))
		{
			// The map is closed: only the canonical edition names are allowed, and at least one must be present.
			var downloadInfo = field["additionalProperties"]!.DeepClone();
			field["properties"] = new JsonObject
			{
				[nameof(LauncherEdition.Standard)] = WithDescription(downloadInfo.DeepClone(),
					"Launcher setup executable for the Standard edition; requires S3Path and Hash."),
				[nameof(LauncherEdition.Community)] = WithDescription(downloadInfo,
					"Launcher setup executable for the Community edition; requires S3Path and Hash."),
			};
			field["additionalProperties"] = false;
			field["minProperties"] = 1;
			return;
		}

		if (NonEmptyArrays.Contains((owner, name)))
		{
			field["minItems"] = 1;
		}

		if (owner == typeof(ModInstallConditionModel) && name == nameof(ModInstallConditionModel.StepIndex))
		{
			field["minimum"] = 0;
		}

		if (typeof(IReadOnlyDictionary<string, string>).IsAssignableFrom(property.PropertyType))
		{
			field["minProperties"] = 1;
			if (field["additionalProperties"] is JsonObject entry)
			{
				ApplyNonBlank(entry);
			}
		}

		if (property.PropertyType == typeof(bool) && !required)
		{
			field["default"] = owner == typeof(RemoveFileSystemItemAction)
				&& name == nameof(RemoveFileSystemItemAction.FailOnFailedDelete);
		}

		// DestinationPath permits empty (Skyrim itself), and prerequisite Arguments permits empty (no arguments).
		if (property.PropertyType == typeof(string) && required
			&& !(owner == typeof(ExtractArchiveAction) && name == nameof(ExtractArchiveAction.DestinationPath))
			&& !(owner == typeof(PrerequisiteModel) && name == nameof(PrerequisiteModel.Arguments)))
		{
			ApplyNonBlank(field);
		}
	}

	private static void ApplyNonBlank(JsonNode field)
	{
		field["minLength"] = 1;
		field["pattern"] = NonBlankPattern;
	}

	private static JsonNode WithDescription(JsonNode schema, string description)
	{
		schema["description"] = description;
		return schema;
	}

	private static void EnsureRequired(JsonArray required, string name)
	{
		if (!required.Any(item => item?.GetValue<string>() == name))
		{
			required.Add(name);
		}
	}

	private static void Describe(JsonNode field, string description, Type propertyType)
	{
		if (typeof(IReadOnlyDictionary<string, string>).IsAssignableFrom(propertyType))
		{
			field["additionalProperties"]!["description"] = $"Nonblank translation for this language. {description}";
			description += " Map by language code; include the exact DefaultLanguage key.";
		}
		else if (field["items"] is JsonObject items && items["type"]?.GetValue<string>() == "string")
		{
			items["description"] = description;
		}

		field["description"] = field["oneOf"] == null ? description : $"{description} {DiscriminatorDescription}";
	}

	// The editor supplies defaults for creating new entries; the launcher requires these fields on the wire.
	private static bool IsRequired(JsonPropertyInfo property) =>
		!property.IsExtensionData && !property.IsSetNullable
		&& property.AttributeProvider?.IsDefined(typeof(OmitWhenEmptyAttribute), inherit: false) != true
		&& property.Name is not (nameof(FeedModel.InstallComponents) or nameof(FeedModel.Prerequisites) or nameof(InstallComponentModel.Order))
		&& (property.PropertyType != typeof(bool) || property.Name == nameof(ActivateModsAction.Activate));

	private static JsonObject Cases(params JsonNode[] variants) => new()
	{
		["description"] = DiscriminatorDescription,
		["oneOf"] = new JsonArray(variants),
	};

	private static JsonNode Case(string name, JsonTypeInfo info) => WithDiscriminator(name, info.GetJsonSchemaAsNode(Options));

	private static JsonNode CaseObject(string name, JsonObject properties)
	{
		var required = new JsonArray();
		foreach (var property in properties)
		{
			required.Add(property.Key);
		}

		return WithDiscriminator(name, new JsonObject
		{
			["type"] = "object",
			["properties"] = properties,
			["required"] = required,
			["additionalProperties"] = false,
		});
	}

	private static JsonNode WithDiscriminator(string name, JsonNode schema)
	{
		schema["properties"]!.AsObject().Insert(0, TypeDiscriminator.PropertyName, new JsonObject
		{
			["const"] = name,
			["description"] = DiscriminatorDescription,
		});
		schema["required"]!.AsArray().Insert(0, TypeDiscriminator.PropertyName);
		return schema;
	}

	private static string CaseName(JsonNode variant) => variant["properties"]![TypeDiscriminator.PropertyName]!["const"]!.GetValue<string>();

	/// <summary>Check wire shape before the editor can coerce missing values to defaults. FeedValidator owns domain rules.</summary>
	public static void Validate(JsonNode root) => Validate(root, Root);

	private static void Validate(JsonNode value, JsonNode schema)
	{
		if (schema["oneOf"] is JsonArray cases)
		{
			if (value is not JsonObject { Count: > 0 } obj || obj.GetAt(0) is not (TypeDiscriminator.PropertyName, JsonValue tag)
				|| !tag.TryGetValue(out string? name))
			{
				throw new ArgumentException($"{value.GetPath()} must start with a string $type.");
			}

			schema = cases.FirstOrDefault(variant => CaseName(variant!) == name)
				?? throw new ArgumentException($"Unknown $type '{name}' at {value.GetPath()}.");
			ValidateObject(obj, schema, discriminated: true);
			return;
		}

		var type = schema["type"]!.GetValue<string>();
		switch (type)
		{
			case "object" when value is JsonObject fields:
				ValidateObject(fields, schema);
				return;
			case "array" when value is JsonArray items:
				if (schema["minItems"] is JsonValue minItems && items.Count < minItems.GetValue<int>())
				{
					throw new ArgumentException(
						$"{value.GetPath()} must contain at least {minItems.GetValue<int>()} item(s).");
				}

				for (var i = 0; i < items.Count; i++)
				{
					Validate(items[i] ?? throw new ArgumentException($"{items.GetPath()}[{i}] cannot be null."), schema["items"]!);
				}

				return;
			case "string" when value.GetValueKind() == JsonValueKind.String:
				if (schema["enum"] is JsonArray names && !names.Any(name => JsonNode.DeepEquals(value, name)))
				{
					throw new ArgumentException($"{value.GetPath()} must be one of {names}.");
				}

				if (schema["format"]?.GetValue<string>() == "sha256" && FeedRules.Sha256(value.GetValue<string>()) != null)
				{
					throw new ArgumentException($"{value.GetPath()} must contain exactly {FeedRules.Sha256HexLength} hexadecimal digits (SHA-256).");
				}

				return;
			case "integer" when value is JsonValue number && number.TryGetValue<int>(out _):
			case "boolean" when value.GetValueKind() is JsonValueKind.True or JsonValueKind.False:
				return;
			default:
				throw new ArgumentException($"{value.GetPath()} must be a JSON {type}.");
		}
	}

	private static void ValidateObject(JsonObject fields, JsonNode schema, bool discriminated = false)
	{
		if (schema["required"] is JsonArray required)
		{
			foreach (var property in required)
			{
				var name = property!.GetValue<string>();
				if (!fields.ContainsKey(name))
				{
					throw new ArgumentException($"{fields.GetPath()} requires '{name}'.");
				}
			}
		}

		if (schema["minProperties"] is JsonValue minimum && fields.Count < minimum.GetValue<int>())
		{
			throw new ArgumentException($"{fields.GetPath()} must contain at least {minimum.GetValue<int>()} property(ies).");
		}

		foreach (var (name, value) in fields)
		{
			var property = schema["properties"]?[name] ?? schema["additionalProperties"];
			if (property is JsonValue || (discriminated && name is ['$', ..] && name != TypeDiscriminator.PropertyName))
			{
				throw new ArgumentException($"Unexpected property '{name}' at {fields.GetPath()}.");
			}

			// FeedEntity preserves extension data; the discriminator was checked when selecting the case.
			if (property != null && property["const"] == null)
			{
				Validate(value ?? throw new ArgumentException($"{fields.GetPath()}.{name} cannot be null."), property);
			}
		}
	}
}
