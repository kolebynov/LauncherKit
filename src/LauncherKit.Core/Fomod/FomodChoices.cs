using FomodInstaller.Scripting.XmlScript;
using LauncherKit.Core.Choices;
using LauncherKit.Infrastructure;

namespace LauncherKit.Core.Fomod;

/// <summary>
/// Presents every option group of each FOMOD install step as a generic <see cref="ChoiceStep"/> page and maps the
/// user's selection back to <see cref="ConfiguredInstallStep"/>s. Pages keep the script's step and group order, even
/// when names are blank or repeated. An option the script marks <see cref="OptionType.NotUsable"/> is shown as
/// unavailable.
/// </summary>
public sealed class FomodChoices
{
	private readonly IReadOnlyList<InstallStep> _installSteps;
	private readonly IReadOnlyDictionary<Option, ChoiceImage>? _images;
	private readonly Dictionary<OptionGroup, Page> _pagesByGroup;
	private readonly Dictionary<ChoiceStep, Page> _pagesByStep;

	public IReadOnlyList<ChoiceStep> Steps { get; }

	public FomodChoices(IEnumerable<InstallStep> installSteps)
		: this(installSteps, images: null)
	{
	}

	internal FomodChoices(IEnumerable<InstallStep> installSteps, IReadOnlyDictionary<Option, ChoiceImage>? images)
	{
		ArgumentNullException.ThrowIfNull(installSteps);
		_installSteps = installSteps.ToArray();
		_images = images;
		var pages = new List<Page>();
		foreach (var installStep in _installSteps)
		{
			foreach (var optionGroup in installStep.OptionGroups)
			{
				ValidateGroup(optionGroup);
				var options = new List<ChoiceOption>(optionGroup.Options.Count);
				var optionsByChoice = new Dictionary<ChoiceOption, Option>();
				foreach (var option in optionGroup.Options)
				{
					var choiceOption = CreateOption(option);
					options.Add(choiceOption);
					optionsByChoice.Add(choiceOption, option);
				}

				var step = new ChoiceStep
				{
					Title = new ChoiceText.Content(installStep.Name),
					Subtitle = new ChoiceText.Content(optionGroup.Name),
					SelectionMode = ToSelectionMode(optionGroup.Type),
					Options = options,
				};
				pages.Add(new Page(optionGroup, step, optionsByChoice));
			}
		}

		_pagesByGroup = pages.ToDictionary(x => x.Group);
		_pagesByStep = pages.ToDictionary(x => x.ChoiceStep);
		Steps = pages.Select(x => x.ChoiceStep).ToArray();
	}

	/// <summary>
	/// Joins the page selections back into one configured step per original install step, preserving the script's
	/// step, group and option order. Every page must be answered once and every selected option must belong to that
	/// page; selections are matched by reference, never by labels.
	/// </summary>
	public IReadOnlyList<ConfiguredInstallStep> ToConfiguredInstallSteps(IReadOnlyList<ChoiceStepSelection> selections)
	{
		ArgumentNullException.ThrowIfNull(selections);
		var selectionsByPage = new Dictionary<ChoiceStep, HashSet<ChoiceOption>>();
		foreach (var selection in selections)
		{
			if (selection.Step is not { } choiceStep || !_pagesByStep.TryGetValue(choiceStep, out var page))
			{
				throw new ArgumentException(
					$"Step '{DescribeStep(selection.Step)}' is not a FOMOD choice page", nameof(selections));
			}

			if (selectionsByPage.ContainsKey(choiceStep))
			{
				throw new ArgumentException(
					$"Step '{DescribeStep(choiceStep)}' was selected more than once", nameof(selections));
			}

			var selectedOptions = new HashSet<ChoiceOption>();
			foreach (var selectedOption in selection.SelectedOptions)
			{
				if (selectedOption is null || !page.OptionsByChoice.ContainsKey(selectedOption))
				{
					throw new ArgumentException(
						$"Option '{DescribeOption(selectedOption)}' does not belong to step '{DescribeStep(choiceStep)}'",
						nameof(selections));
				}

				if (!selectedOptions.Add(selectedOption))
				{
					throw new ArgumentException(
						$"Option '{DescribeOption(selectedOption)}' was selected more than once in step '{DescribeStep(choiceStep)}'",
						nameof(selections));
				}
			}

			selectionsByPage.Add(choiceStep, selectedOptions);
		}

		if (selectionsByPage.Count != _pagesByStep.Count)
		{
			throw new ArgumentException("Every FOMOD choice page must have one selection", nameof(selections));
		}

		var configuredSteps = new List<ConfiguredInstallStep>(_installSteps.Count);
		foreach (var installStep in _installSteps)
		{
			var selectedOptions = new List<Option>();
			foreach (var optionGroup in installStep.OptionGroups)
			{
				var page = _pagesByGroup[optionGroup];
				var selectedChoices = selectionsByPage[page.ChoiceStep];
				var groupOptions = optionGroup.Options;
				for (var index = 0; index < page.ChoiceStep.Options.Count; index++)
				{
					if (selectedChoices.Contains(page.ChoiceStep.Options[index]))
					{
						selectedOptions.Add(groupOptions[index]);
					}
				}
			}

			configuredSteps.Add(new ConfiguredInstallStep { Step = installStep, SelectedOptions = selectedOptions });
		}

		return configuredSteps;
	}

	private static void ValidateGroup(OptionGroup optionGroup)
	{
		var staticTypes = optionGroup.Options
			.Select(option => (option.OptionTypeResolver as StaticOptionTypeResolver)?.Type)
			.ToArray();
		if (optionGroup.Type is OptionGroupType.SelectExactlyOne or OptionGroupType.SelectAtMostOne &&
			staticTypes.Count(type => type == OptionType.Required) > 1)
		{
			throw new InvalidOperationException(
				$"FOMOD option group '{optionGroup.Name}' has more than one required option but allows at most one selection");
		}

		if (optionGroup.Type is OptionGroupType.SelectAtLeastOne or OptionGroupType.SelectExactlyOne &&
			!staticTypes.Any(type => type != OptionType.NotUsable))
		{
			throw new InvalidOperationException(
				$"FOMOD option group '{optionGroup.Name}' requires a selection but has no usable option");
		}
	}

	private ChoiceOption CreateOption(Option option)
	{
		var staticType = (option.OptionTypeResolver as StaticOptionTypeResolver)?.Type;
		ChoiceImage? image = null;
		_images?.TryGetValue(option, out image);
		return new ChoiceOption
		{
			Name = new ChoiceText.Content(option.Name),
			Description = new ChoiceText.Content(option.Description),
			Image = image,
			IsRequired = staticType == OptionType.Required,
			UnavailableReason = staticType == OptionType.NotUsable ? ChoiceText.UnavailableFomodOption.Instance : (ChoiceText?)null,
		};
	}

	private static ChoiceSelectionMode ToSelectionMode(OptionGroupType type) => type switch
	{
		OptionGroupType.SelectAny => ChoiceSelectionMode.Any,
		OptionGroupType.SelectAtLeastOne => ChoiceSelectionMode.AtLeastOne,
		OptionGroupType.SelectAtMostOne => ChoiceSelectionMode.AtMostOne,
		OptionGroupType.SelectExactlyOne => ChoiceSelectionMode.ExactlyOne,
		OptionGroupType.SelectAll => ChoiceSelectionMode.All,
		_ => throw new NotSupportedException($"Option group type {type} is not supported"),
	};

	private static string DescribeStep(ChoiceStep? step) => step?.Title?.Value switch
	{
		ChoiceText.Content content => content.Value,
		_ => "(untitled)",
	};

	private static string DescribeOption(ChoiceOption? option) => option?.Name.Value switch
	{
		ChoiceText.Content content => content.Value,
		_ => "(untitled)",
	};

	private sealed record Page(
		OptionGroup Group,
		ChoiceStep ChoiceStep,
		IReadOnlyDictionary<ChoiceOption, Option> OptionsByChoice);
}
