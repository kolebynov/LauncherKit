using FomodInstaller.Scripting.XmlScript;
using LauncherKit.Core.Choices;
using LauncherKit.Core.Fomod;
using LauncherKit.Infrastructure;

namespace LauncherKit.Core.Tests.Fomod;

[TestFixture]
public sealed class FomodChoicesTests
{
	[Test]
	public void Steps_RealFixture_MapsEveryOptionGroup()
	{
		// Arrange
		var installSteps = LoadInstallSteps();

		// Act
		var sut = new FomodChoices(installSteps);

		// Assert
		var start = sut.Steps[0];
		var weather = sut.Steps[1];
		Assert.Multiple(() =>
		{
			Assert.That(sut.Steps, Has.Count.EqualTo(installSteps.Sum(x => x.OptionGroups.Count)));
			Assert.That(start.SelectionMode, Is.EqualTo(ChoiceSelectionMode.Any));
			Assert.That(start.Title?.Value, Is.EqualTo(new ChoiceText.Content("Начало")));
			Assert.That(start.Subtitle?.Value, Is.EqualTo(new ChoiceText.Content("")));
			Assert.That(start.Options.Single().IsRequired, Is.True);
			Assert.That(weather.Title?.Value, Is.EqualTo(new ChoiceText.Content("Погодный мод")));
			Assert.That(weather.Subtitle?.Value, Is.EqualTo(new ChoiceText.Content("Выберите погодный мод")));
			Assert.That(weather.SelectionMode, Is.EqualTo(ChoiceSelectionMode.ExactlyOne));
			Assert.That(weather.Options[0].Name.Value, Is.EqualTo(new ChoiceText.Content("Azurite CS")));
			Assert.That(weather.Options[0].IsRequired, Is.False);
		});
	}

	[Test]
	public void Steps_SyntheticInstallSteps_MapsOnePagePerGroupInOrderWithIndependentModesAndOptions()
	{
		// Arrange
		var firstStep = CreateStep("",
			CreateGroup("", OptionGroupType.SelectAny,
				CreateOption("Shared", OptionType.Required),
				CreateOption("Shared", OptionType.Optional)),
			CreateGroup("Choose one", OptionGroupType.SelectExactlyOne,
				CreateOption("A", OptionType.Optional),
				CreateOption("B", OptionType.NotUsable)));
		var repeatedStep = CreateStep("Repeated",
			CreateGroup("Group C", OptionGroupType.SelectAtMostOne, CreateOption("Same", OptionType.Optional)),
			CreateGroup("Group D", OptionGroupType.SelectAll, CreateOption("Same", OptionType.Optional)),
			CreateGroup("Group E", OptionGroupType.SelectAtLeastOne, CreateOption("Dynamic", OptionType.Optional)));
		var lastStep = CreateStep("Repeated",
			CreateGroup("Dynamic group", OptionGroupType.SelectAny,
				new Option("Conditional", "", "", new ConditionalOptionTypeResolver(OptionType.Required))));

		// Act
		var sut = new FomodChoices([firstStep, repeatedStep, lastStep]);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(sut.Steps, Has.Count.EqualTo(6));
			Assert.That(sut.Steps[0].Title?.Value, Is.EqualTo(new ChoiceText.Content("")));
			Assert.That(sut.Steps[0].Subtitle?.Value, Is.EqualTo(new ChoiceText.Content("")));
			Assert.That(sut.Steps[0].SelectionMode, Is.EqualTo(ChoiceSelectionMode.Any));
			Assert.That(sut.Steps[0].Options[0].IsRequired, Is.True);
			Assert.That(sut.Steps[0].Options[1].IsRequired, Is.False);
			Assert.That(sut.Steps[0].Options[0].IsAvailable, Is.True);
			Assert.That(sut.Steps[0].Options[1].IsAvailable, Is.True);
			Assert.That(sut.Steps[1].Title?.Value, Is.EqualTo(new ChoiceText.Content("")));
			Assert.That(sut.Steps[1].Subtitle?.Value, Is.EqualTo(new ChoiceText.Content("Choose one")));
			Assert.That(sut.Steps[1].SelectionMode, Is.EqualTo(ChoiceSelectionMode.ExactlyOne));
			Assert.That(sut.Steps[1].Options[1].IsAvailable, Is.False);
			Assert.That(sut.Steps[1].Options[1].UnavailableReason?.Value, Is.EqualTo(ChoiceText.UnavailableFomodOption.Instance));
			Assert.That(sut.Steps[2].Title?.Value, Is.EqualTo(new ChoiceText.Content("Repeated")));
			Assert.That(sut.Steps[2].Subtitle?.Value, Is.EqualTo(new ChoiceText.Content("Group C")));
			Assert.That(sut.Steps[2].SelectionMode, Is.EqualTo(ChoiceSelectionMode.AtMostOne));
			Assert.That(sut.Steps[3].Subtitle?.Value, Is.EqualTo(new ChoiceText.Content("Group D")));
			Assert.That(sut.Steps[3].SelectionMode, Is.EqualTo(ChoiceSelectionMode.All));
			Assert.That(sut.Steps[4].Subtitle?.Value, Is.EqualTo(new ChoiceText.Content("Group E")));
			Assert.That(sut.Steps[4].SelectionMode, Is.EqualTo(ChoiceSelectionMode.AtLeastOne));
			Assert.That(sut.Steps[5].Title?.Value, Is.EqualTo(new ChoiceText.Content("Repeated")));
			Assert.That(sut.Steps[5].Subtitle?.Value, Is.EqualTo(new ChoiceText.Content("Dynamic group")));
			Assert.That(sut.Steps[5].Options.Single().IsRequired, Is.False);
			Assert.That(sut.Steps[5].Options.Single().IsAvailable, Is.True);
		});
	}

	[Test]
	public void ToConfiguredInstallSteps_MultiGroupStep_RegroupsSelectedOptionsInOriginalStepGroupAndOptionOrder()
	{
		// Arrange
		var firstStep = CreateStep("Step",
			CreateGroup("G1", OptionGroupType.SelectAny,
				CreateOption("A"), CreateOption("B")),
			CreateGroup("G2", OptionGroupType.SelectAny,
				CreateOption("C"), CreateOption("D")));
		var stepWithoutGroups = CreateStep("No groups");
		var lastStep = CreateStep("Last",
			CreateGroup("G3", OptionGroupType.SelectAny,
				CreateOption("E"), CreateOption("F")));
		var sut = new FomodChoices([firstStep, stepWithoutGroups, lastStep]);
		var firstPage = sut.Steps[0];
		var secondPage = sut.Steps[1];
		var lastPage = sut.Steps[2];

		// Act
		var configured = sut.ToConfiguredInstallSteps(
		[
			new ChoiceStepSelection { Step = firstPage, SelectedOptions = [firstPage.Options[1]] },
			new ChoiceStepSelection { Step = secondPage, SelectedOptions = [secondPage.Options[1], secondPage.Options[0]] },
			new ChoiceStepSelection { Step = lastPage, SelectedOptions = [] },
		]);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(configured, Has.Count.EqualTo(3));
			Assert.That(configured.Select(x => x.Step), Is.EqualTo(new[] { firstStep, stepWithoutGroups, lastStep }));
			Assert.That(configured[0].SelectedOptions, Is.EqualTo(new[]
			{
				firstStep.OptionGroups[0].Options[1],
				firstStep.OptionGroups[1].Options[0],
				firstStep.OptionGroups[1].Options[1],
			}));
			Assert.That(configured[1].SelectedOptions, Is.Empty);
			Assert.That(configured[2].SelectedOptions, Is.Empty);
		});
	}

	[Test]
	public void ToConfiguredInstallSteps_RealFixtureSelection_ReturnsOriginalStepsAndOptions()
	{
		// Arrange
		var installSteps = LoadInstallSteps();
		var sut = new FomodChoices(installSteps);
		var weather = sut.Steps[1];
		var selections = sut.Steps
			.Select(step => new ChoiceStepSelection
			{
				Step = step,
				SelectedOptions = ReferenceEquals(step, weather) ? [weather.Options[1]] : [],
			})
			.ToArray();

		// Act
		var configured = sut.ToConfiguredInstallSteps(selections);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(configured.Select(x => x.Step), Is.EqualTo(installSteps));
			Assert.That(configured[0].SelectedOptions, Is.Empty);
			Assert.That(configured[1].SelectedOptions, Is.EqualTo(new[] { installSteps[1].OptionGroups[0].Options[1] }));
		});
	}

	[Test]
	public void Steps_NotUsableOption_IsUnavailableAndOtherOptionsStayAvailable()
	{
		// Arrange
		var group = CreateGroup("Group", OptionGroupType.SelectAny,
			CreateOption("Unusable", OptionType.NotUsable),
			CreateOption("Optional"));
		var installStep = CreateStep("Step", group);

		// Act
		var sut = new FomodChoices([installStep]);

		// Assert
		var options = sut.Steps.Single().Options;
		Assert.Multiple(() =>
		{
			Assert.That(options[0].IsAvailable, Is.False);
			Assert.That(options[0].UnavailableReason?.Value, Is.EqualTo(ChoiceText.UnavailableFomodOption.Instance));
			Assert.That(options[1].IsAvailable, Is.True);
		});
	}

	[Test]
	public void Steps_OtherPageOption_ThrowsArgumentException()
	{
		// Arrange
		var sut = new FomodChoices(
		[
			CreateStep("First", CreateGroup("G1", OptionGroupType.SelectAny, CreateOption("A")),
				CreateGroup("G2", OptionGroupType.SelectAny, CreateOption("B"))),
		]);
		var page = sut.Steps[0];
		var otherPage = sut.Steps[1];
		var selections = sut.Steps
			.Select(step => new ChoiceStepSelection
			{
				Step = step,
				SelectedOptions = ReferenceEquals(step, page) ? [otherPage.Options[0]] : [],
			})
			.ToArray();

		// Act
		// Assert
		Assert.That(() => sut.ToConfiguredInstallSteps(selections), Throws.ArgumentException);
	}

	[Test]
	public void ToConfiguredInstallSteps_OptionFromOtherChoices_ThrowsArgumentException()
	{
		// Arrange
		var installSteps = LoadInstallSteps();
		var sut = new FomodChoices(installSteps);
		var foreignPage = new FomodChoices(installSteps).Steps[1];
		var selections = sut.Steps
			.Select(step => new ChoiceStepSelection
			{
				Step = step,
				SelectedOptions = ReferenceEquals(step, sut.Steps[1]) ? [foreignPage.Options[0]] : [],
			})
			.ToArray();

		// Act
		// Assert
		Assert.That(() => sut.ToConfiguredInstallSteps(selections), Throws.ArgumentException);
	}

	[Test]
	public void ToConfiguredInstallSteps_ForeignMissingOrDuplicatePage_ThrowsArgumentException()
	{
		// Arrange
		var installSteps = LoadInstallSteps();
		var sut = new FomodChoices(installSteps);
		var foreignPage = new FomodChoices(installSteps).Steps[0];
		var missingPage = sut.Steps
			.Skip(1)
			.Select(step => new ChoiceStepSelection { Step = step, SelectedOptions = [] })
			.ToArray();
		var foreignSelection = new ChoiceStepSelection { Step = foreignPage, SelectedOptions = [] };
		var duplicatePage = sut.Steps
			.Select(step => new ChoiceStepSelection { Step = step, SelectedOptions = [] })
			.Append(new ChoiceStepSelection { Step = sut.Steps[0], SelectedOptions = [] })
			.ToArray();

		// Act
		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(() => sut.ToConfiguredInstallSteps(missingPage), Throws.ArgumentException);
			Assert.That(() => sut.ToConfiguredInstallSteps([foreignSelection]), Throws.ArgumentException);
			Assert.That(() => sut.ToConfiguredInstallSteps(duplicatePage), Throws.ArgumentException);
		});
	}

	[Test]
	public void ToConfiguredInstallSteps_DuplicateOptionInSelection_ThrowsArgumentException()
	{
		// Arrange
		var installSteps = LoadInstallSteps();
		var sut = new FomodChoices(installSteps);
		var targetPage = sut.Steps[1];
		var selections = sut.Steps
			.Select(step => new ChoiceStepSelection
			{
				Step = step,
				SelectedOptions = ReferenceEquals(step, targetPage)
					? [targetPage.Options[0], targetPage.Options[0]]
					: [],
			})
			.ToArray();

		// Act
		// Assert
		Assert.That(() => sut.ToConfiguredInstallSteps(selections), Throws.ArgumentException);
	}

	[TestCase(OptionGroupType.SelectExactlyOne, OptionType.Required, OptionType.Required)]
	[TestCase(OptionGroupType.SelectAtMostOne, OptionType.Required, OptionType.Required)]
	[TestCase(OptionGroupType.SelectAtLeastOne, OptionType.NotUsable)]
	[TestCase(OptionGroupType.SelectExactlyOne, OptionType.NotUsable)]
	[TestCase(OptionGroupType.SelectExactlyOne)]
	[TestCase(OptionGroupType.SelectAtLeastOne)]
	public void Construction_ImpossibleGroup_ThrowsInvalidOperationException(OptionGroupType groupType, params OptionType[] optionTypes)
	{
		// Arrange
		var group = CreateGroup("Impossible", groupType, optionTypes.Select(x => CreateOption("Option", x)).ToArray());
		var installStep = CreateStep("Step", group);

		// Act
		var exception = Assert.Throws<InvalidOperationException>(() => new FomodChoices([installStep]));

		// Assert
		Assert.That(exception.Message, Does.Contain("Impossible"));
	}

	[Test]
	public void Steps_SelectAllWithOnlyUnusableOptions_IsValidWithEmptySelection()
	{
		// Arrange
		var group = CreateGroup("Unavailable group", OptionGroupType.SelectAll,
			CreateOption("Unusable A", OptionType.NotUsable),
			CreateOption("Unusable B", OptionType.NotUsable));
		var installStep = CreateStep("Step", group);

		// Act
		var sut = new FomodChoices([installStep]);
		var page = sut.Steps.Single();
		var configured = sut.ToConfiguredInstallSteps(
		[
			new ChoiceStepSelection { Step = page, SelectedOptions = [] },
		]);

		// Assert
		Assert.Multiple(() =>
		{
			Assert.That(page.SelectionMode, Is.EqualTo(ChoiceSelectionMode.All));
			Assert.That(page.Options.All(x => !x.IsAvailable), Is.True);
			Assert.That(configured.Single().SelectedOptions, Is.Empty);
		});
	}

	[Test]
	public void Steps_ConditionalOptionTypes_StayOptionalAndAvailable()
	{
		// Arrange
		var group = CreateGroup("Conditional", OptionGroupType.SelectExactlyOne,
			new Option("First", "", "", new ConditionalOptionTypeResolver(OptionType.Required)),
			new Option("Second", "", "", new ConditionalOptionTypeResolver(OptionType.NotUsable)));
		var installStep = CreateStep("Step", group);

		// Act
		var sut = new FomodChoices([installStep]);

		// Assert
		var page = sut.Steps.Single();
		Assert.Multiple(() =>
		{
			Assert.That(page.Options, Has.Count.EqualTo(2));
			Assert.That(page.Options.All(x => !x.IsRequired && x.IsAvailable), Is.True);
		});
	}

	private static IReadOnlyList<InstallStep> LoadInstallSteps()
	{
		var xml = File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "ModuleConfig.xml"));
		return new XmlScriptType().LoadScript(xml, true).InstallSteps.ToArray();
	}

	private static InstallStep CreateStep(string name, params OptionGroup[] groups)
	{
		var step = new InstallStep(name, null, SortOrder.Explicit);
		foreach (var group in groups)
		{
			step.OptionGroups.Add(group);
		}

		return step;
	}

	private static OptionGroup CreateGroup(string name, OptionGroupType type, params Option[] options)
	{
		var group = new OptionGroup(name, type, SortOrder.Explicit);
		foreach (var option in options)
		{
			group.Options.Add(option);
		}

		return group;
	}

	private static Option CreateOption(string name, OptionType type = OptionType.Optional) =>
		new(name, "", "", new StaticOptionTypeResolver(type));
}
