using System.Text.Json;
using System.Text.Json.Nodes;
using LauncherKit.FeedEditor.Mcp;

namespace LauncherKit.FeedEditor.Tests.Mcp;

[TestFixture]
public sealed class FeedDocumentTests
{
	[Test]
	public void Browse_NestedList_IdentifiesItemsWithoutExpandingSubtrees()
	{
		// Arrange
		var root = JsonNode.Parse("""{"Mods":[{"Name":"Shelter","CategoryId":"housing","Versions":[{"Version":"1.0"}]}]}""")!;

		// Act
		var section = FeedDocument.Browse(root, "")["children"]![0]!;
		var item = FeedDocument.Browse(root, section["path"]!.GetValue<string>())["children"]![0]!;

		// Assert
		using (Assert.EnterMultipleScope())
		{
			Assert.That(section["count"]!.GetValue<int>(), Is.EqualTo(1));
			Assert.That(item["path"]!.GetValue<string>(), Is.EqualTo("/Mods/0"));
			Assert.That(item["Name"]!.GetValue<string>(), Is.EqualTo("Shelter"));
			Assert.That(item["CategoryId"]!.GetValue<string>(), Is.EqualTo("housing"));
			Assert.That(item.AsObject().ContainsKey("Versions"), Is.False);
		}
	}

	[Test]
	public void Read_EscapedAndEmptyPropertyNames_RoundTripsBrowsePointers()
	{
		// Arrange
		var root = JsonNode.Parse("""{"":{"a/~1":{"01":null}}}""")!;

		// Act
		var path = FeedDocument.Browse(root, "/")["children"]![0]!["path"]!.GetValue<string>();

		// Assert
		Assert.That(path, Is.EqualTo("//a~1~01"));
		Assert.That(FeedDocument.Read(root, path + "/01"), Is.Null);
	}

	[TestCase("Mods/0")]
	[TestCase("/mods/0")]
	[TestCase("/Mods/0/")]
	[TestCase("/Mods/0/~2")]
	[TestCase("/Mods/0/~")]
	[TestCase("/Mods/0/absent")]
	[TestCase("/Mods/-")]
	[TestCase("/Mods/00")]
	[TestCase("/Mods/+0")]
	[TestCase("/Mods/0 ")]
	[TestCase("/Mods/0\0")]
	[TestCase("/Mods/2147483648")]
	public void Read_InvalidPointerOrMissingField_RejectsPath(string path)
	{
		var root = JsonNode.Parse("""{"Mods":[{"~2":0,"~":1}]}""")!;

		Assert.Throws<ArgumentException>(() => FeedDocument.Read(root, path));
	}

	[Test]
	public void Apply_OrderedEdits_ReindexesAfterMoveAndCopiesIndependently()
	{
		// Arrange
		var root = JsonNode.Parse("""{"Mods":[{"Name":"A"},{"Name":"B"},{"Name":"C"}]}""")!;
		var operations = Patch("""
			[
			  {"op":"move","from":"/Mods/0","path":"/Mods/2"},
			  {"op":"test","path":"/Mods/2/Name","value":"A"},
			  {"op":"copy","from":"/Mods/2","path":"/Mods/-"},
			  {"op":"replace","path":"/Mods/3/Name","value":"D"},
			  {"op":"remove","path":"/Mods/1"},
			  {"op":"add","path":"/Mods/0","value":{"Name":"E"}}
			]
			""");

		// Act
		var result = FeedDocument.Apply(root, operations);

		// Assert
		var expected = JsonNode.Parse("""{"Mods":[{"Name":"E"},{"Name":"B"},{"Name":"A"},{"Name":"D"}]}""");
		Assert.That(JsonNode.DeepEquals(result, expected), Is.True);
	}

	[Test]
	public void Apply_RootAndNullValues_DistinguishesMissingFromNullAndComparesJsonSemantically()
	{
		// Arrange
		var root = JsonNode.Parse("""{"a/b":null,"DestinationPath":"","Order":1}""")!;
		var operations = Patch("""
			[
			  {"op":"test","path":"","value":{"Order":1.0,"DestinationPath":"","a/b":null}},
			  {"op":"test","path":"/DestinationPath","value":""},
			  {"op":"test","path":"/a~1b","value":null},
			  {"op":"replace","path":"","value":{"future":{}}},
			  {"op":"add","path":"/future/~0","value":null}
			]
			""");

		// Act
		var result = FeedDocument.Apply(root, operations);

		// Assert
		Assert.That(JsonNode.DeepEquals(result, JsonNode.Parse("""{"future":{"~":null}}""")), Is.True);
	}

	[TestCase("""{"op":"test","path":"/Mods/0/Name","value":"other"}""")]
	[TestCase("""{"op":"test","path":"/missing","value":null}""")]
	[TestCase("""{"op":"move","from":"/Mods/0","path":"/Mods/0/sub"}""")]
	[TestCase("""{"op":"copy","from":"/Mods/-","path":"/x"}""")]
	[TestCase("""{"op":"copy","path":"/x"}""")]
	[TestCase("""{"op":"replace","path":"/Mods/2","value":{}}""")]
	[TestCase("""{"op":"replace","path":"/unknown","value":null}""")]
	[TestCase("""{"op":"remove","path":"/Mods/-"}""")]
	[TestCase("""{"op":"remove","path":"/Mods/01"}""")]
	[TestCase("""{"op":"remove","path":"/Mods/0/"}""")]
	[TestCase("""{"op":"add","path":"/Mods/3","value":{}}""")]
	[TestCase("""{"op":"add","path":"/missing/x","value":0}""")]
	[TestCase("""{"op":"add","path":"/x"}""")]
	[TestCase("""{"op":"remove","op":"add","path":"/x","value":0}""")]
	[TestCase("""{"op":"Remove","path":"/Mods"}""")]
	[TestCase("""{"op":"remove","path":null}""")]
	[TestCase("null")]
	public void Apply_InvalidOperation_IdentifiesFailingStep(string operation)
	{
		var root = JsonNode.Parse("""{"Mods":[{"Name":"A"},{}]}""")!;
		var operations = Patch("""[{"op":"test","path":"/Mods/0/Name","value":"A"},""" + operation + "]");

		var error = Assert.Throws<ArgumentException>(() => FeedDocument.Apply(root, operations));

		Assert.That(error!.Message, Does.Contain("operations[1]"));
	}

	[Test]
	public void Apply_RepeatedRootCopies_RejectsAmplification()
	{
		var root = new JsonObject { ["text"] = new string('x', 16384), ["copies"] = new JsonArray() };
		var operation = JsonElement.Parse("""{"op":"copy","from":"","path":"/copies/-"}""");

		Assert.Throws<ArgumentException>(() => FeedDocument.Apply(root, [.. Enumerable.Repeat(operation, 12)]));
	}

	private static JsonElement[] Patch(string json) => [.. JsonElement.Parse(json).EnumerateArray()];
}
