using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LauncherKit.FeedEditor.Mcp;

public static class FeedDocument
{
	private const int MaxDepth = 64;
	private const int MaxOperations = 256;

	public static JsonNode Browse(JsonNode root, string path)
	{
		var node = Resolve(root, Segments(path));
		var summary = Describe(node, path);
		if (node is JsonObject obj)
		{
			var children = new JsonArray();
			foreach (var (name, child) in obj)
				children.Add(Describe(child, path + "/" + name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal)));
			summary["children"] = children;
		}
		else if (node is JsonArray array)
		{
			var children = new JsonArray();
			for (var i = 0; i < array.Count; i++)
				children.Add(Describe(array[i], path + "/" + i.ToString(CultureInfo.InvariantCulture)));
			summary["children"] = children;
		}
		return summary;
	}

	private static JsonObject Describe(JsonNode? node, string path)
	{
		var summary = new JsonObject { ["path"] = path };
		switch (node)
		{
			case JsonArray array:
				summary["type"] = "array";
				summary["count"] = array.Count;
				break;
			case JsonObject obj:
				summary["type"] = "object";
				summary["count"] = obj.Count;
				foreach (var (key, value) in obj)
				{
					if (key is "Name" or "Id" or "Version" or "CategoryId" or "ModName" or "$type" or "S3Path" && value is JsonValue scalar)
						summary[key] = Preview(scalar);
				}
				break;
			default:
				summary["value"] = node is JsonValue leaf ? Preview(leaf) : null;
				break;
		}
		return summary;
	}

	private static JsonNode Preview(JsonValue value)
	{
		const int limit = 120;
		if (value.TryGetValue<string>(out var text) && text.Length > limit)
			return text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)] + "…";
		return value.DeepClone();
	}

	public static JsonNode? Read(JsonNode root, string path) => Resolve(root, Segments(path))?.DeepClone();

	internal static string[] Segments(string path)
	{
		ArgumentNullException.ThrowIfNull(path);
		if (path.Length == 0)
			return [];
		if (path[0] != '/' || path.AsSpan().Count('/') > MaxDepth)
			throw new ArgumentException($"Expected a JSON Pointer with at most {MaxDepth} segments.");
		var tokens = path[1..].Split('/');
		for (var i = 0; i < tokens.Length; i++)
		{
			var token = tokens[i];
			for (var j = 0; j < token.Length; j++)
			{
				if (token[j] == '~' && (++j == token.Length || token[j] is not ('0' or '1')))
					throw new ArgumentException("JSON Pointer escapes must be ~0 or ~1.");
			}
			tokens[i] = token.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
		}
		return tokens;
	}

	internal static bool IsIndex(string token) => TryIndex(token, out _);

	private static bool TryIndex(string token, out int index)
	{
		index = 0;
		return token.Length is > 0 and <= 10 && (token.Length == 1 || token[0] != '0') &&
			!token.AsSpan().ContainsAnyExceptInRange('0', '9') &&
			int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out index);
	}

	private static int Index(JsonArray array, string token, bool insert = false)
	{
		if (insert && token == "-")
			return array.Count;
		if (!TryIndex(token, out var index) || index > array.Count || (!insert && index == array.Count))
			throw new ArgumentException($"Invalid array index '{token}' for {array.Count} items.");
		return index;
	}

	private static JsonNode? Resolve(JsonNode? node, ReadOnlySpan<string> tokens)
	{
		foreach (var token in tokens)
		{
			node = node switch
			{
				JsonObject obj when obj.TryGetPropertyValue(token, out var child) => child,
				JsonArray array => array[Index(array, token)],
				_ => throw new ArgumentException($"Cannot resolve JSON Pointer segment '{token}'.")
			};
		}
		return node;
	}

	// The caller owns this isolated working tree and discards it if any operation fails.
	public static JsonNode Apply(JsonNode root, JsonElement[] operations)
	{
		ArgumentNullException.ThrowIfNull(operations);
		if (operations.Length > MaxOperations)
			throw new ArgumentException($"A patch can contain at most {MaxOperations} operations.");

		// A container makes a root replacement or removal behave like any other property edit.
		var document = new JsonObject { [""] = root };
		long budget = 16 * 1024 * 1024;
		for (var i = 0; i < operations.Length; i++)
		{
			try
			{
				if (operations[i].ValueKind != JsonValueKind.Object)
					throw new ArgumentException("Expected an operation object.");
				ApplyOperation(document, JsonObject.Create(operations[i])!, ref budget);
			}
			catch (ArgumentException ex)
			{
				throw new ArgumentException($"operations[{i}]: {ex.Message}", ex);
			}
		}
		document.Remove("", out var result);
		return result ?? throw new ArgumentException("The patch must leave a non-null feed document.");
	}

	private static string RequiredString(JsonObject operation, string name) =>
		operation[name] is JsonValue field && field.TryGetValue<string>(out var value)
			? value : throw new ArgumentException($"Expected a string '{name}'.");

	private static void ApplyOperation(JsonObject document, JsonObject operation, ref long budget)
	{
		var op = RequiredString(operation, "op");
		var path = RequiredString(operation, "path");
		var tokens = Segments(path);
		JsonNode? value;
		switch (op)
		{
			case "remove":
				Remove(document, tokens);
				return;
			case "move":
			case "copy":
				var from = Segments(RequiredString(operation, "from"));
				if (op == "move" && tokens.AsSpan().StartsWith(from))
				{
					if (tokens.Length > from.Length)
						throw new ArgumentException("Cannot move a value into its descendant.");
					Get(document, from);
					return;
				}
				value = op == "move" ? Remove(document, from) : Get(document, from);
				break;
			case "add":
			case "replace":
			case "test":
				if (!operation.Remove("value", out value))
					throw new ArgumentException($"'{op}' requires a value.");
				if (op == "test")
				{
					if (!JsonNode.DeepEquals(Get(document, tokens), value))
						throw new ArgumentException($"Test failed at '{path}'.");
					return;
				}
				break;
			default:
				throw new ArgumentException($"Unknown operation '{op}'.");
		}

		// Resolve after move's removal: indexes may now refer to different elements.
		var (parent, key) = Target(document, tokens);
		Charge(value, tokens.Length, ref budget);
		if (op == "copy")
			value = value?.DeepClone();
		if (parent is JsonArray array)
		{
			if (op == "replace")
				array[Index(array, key)] = value;
			else
				array.Insert(Index(array, key, insert: true), value);
		}
		else
		{
			if (op == "replace" && !parent.AsObject().ContainsKey(key))
				throw new ArgumentException($"Cannot replace missing property '{key}'.");
			parent[key] = value;
		}
	}

	private static JsonNode? Get(JsonObject document, string[] tokens) =>
		document.TryGetPropertyValue("", out var root) ? Resolve(root, tokens) : throw new ArgumentException("Missing document.");

	private static (JsonNode Parent, string Key) Target(JsonObject document, string[] tokens)
	{
		if (tokens.Length == 0)
			return (document, "");
		var parent = Resolve(document[""], tokens.AsSpan(..^1));
		if (parent is not (JsonObject or JsonArray))
			throw new ArgumentException("The target parent must be an object or array.");
		return (parent, tokens[^1]);
	}

	private static JsonNode? Remove(JsonObject document, string[] tokens)
	{
		var (parent, key) = Target(document, tokens);
		if (parent is JsonArray array)
		{
			var index = Index(array, key);
			var item = array[index];
			array.RemoveAt(index);
			return item;
		}
		return parent.AsObject().Remove(key, out var value) ? value : throw new ArgumentException($"Cannot remove missing property '{key}'.");
	}

	// Charge the whole subtree before cloning. Counting nodes as well as text bounds
	// repeated copies of compact arrays, large strings and deeply nested documents.
	private static void Charge(JsonNode? node, int depth, ref long budget)
	{
		if (depth > MaxDepth || (depth == MaxDepth && node is JsonObject or JsonArray))
			throw new ArgumentException($"Patch exceeds the maximum JSON depth of {MaxDepth}.");
		budget -= 64;
		switch (node)
		{
			case JsonObject obj:
				foreach (var (key, child) in obj)
				{
					budget -= 2L * key.Length;
					Charge(child, depth + 1, ref budget);
				}
				break;
			case JsonArray array:
				foreach (var child in array)
					Charge(child, depth + 1, ref budget);
				break;
			case JsonValue value when value.TryGetValue<string>(out var text):
				budget -= 2L * text.Length;
				break;
			case JsonValue number when number.GetValueKind() == JsonValueKind.Number:
				budget -= number.ToJsonString().Length;
				break;
		}
		if (budget < 0)
			throw new ArgumentException("Patch exceeds the cumulative edit size limit.");
	}
}
