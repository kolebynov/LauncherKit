using LauncherKit.Core.Choices;
using LauncherKit.Core.Feed;
using LauncherKit.Infrastructure;

namespace LauncherKit.Core.AppTasks.ModpackComponents;

public sealed class ModpackComponentChoices
{
	public static readonly ChoiceText Title = ChoiceText.ModpackComponentsTitle.Instance;

	private readonly ModpackComponentsSelection _selection;
	private readonly List<(string Id, ChoiceStep Step, IReadOnlyList<ModComponentOption> Offers)> _steps = [];

	public IReadOnlyList<ChoiceStep> Steps { get; }

	public ModpackComponentChoices(ModpackComponentsOffer offer, Func<DownloadInfo, long> getDownloadSize)
	{
		_selection = offer.Selection;
		foreach (var component in offer.Components)
		{
			var options = CreateOptions(component, getDownloadSize);
			var step = new ChoiceStep
			{
				Title = new ChoiceText.Content(component.Definition.Title.Resolve()),
				Subtitle = new ChoiceText.Content(component.Definition.Description.Resolve()),
				SelectionMode = ChoiceSelectionMode.ExactlyOne,
				Options = options,
			};
			_steps.Add((component.Definition.Id, step, component.Options));
		}

		Steps = _steps.Select(x => x.Step).ToArray();
	}

	private static List<ChoiceOption> CreateOptions(ModpackComponentOffer component, Func<DownloadInfo, long> getDownloadSize)
	{
		switch (component.Definition.Kind)
		{
			case InstallComponentKind.Mod:
			{
				var defaultChoice = component.Definition.DefaultChoice
					?? throw new InvalidOperationException($"Mod component '{component.Definition.Id}' has no DefaultChoice.");
				var (selectInstall, selectNotInstall) = defaultChoice switch
				{
					ModComponentDefaultChoice.Nothing => (false, false),
					ModComponentDefaultChoice.Install => (true, false),
					ModComponentDefaultChoice.NotInstall => (false, true),
				};
				var options = component.Options
					.Select(option => CreateChoiceOption(ChoiceText.YesOption.Instance, option,
						selectInstall && option.InstallTask != null, getDownloadSize))
					.ToList();
				options.Add(CreateNoneOption(selectNotInstall));
				return options;
			}
			case InstallComponentKind.ModChoice:
			{
				var defaultOption = component.Options.FirstOrDefault(x => x is { IsDefault: true, InstallTask: not null });
				var options = component.Options
					.Select(option => CreateChoiceOption(new ChoiceText.Content(option.Name), option,
						ReferenceEquals(option, defaultOption), getDownloadSize))
					.ToList();
				options.Add(CreateNoneOption(defaultOption == null));
				return options;
			}
			default:
				throw new InvalidOperationException($"Unsupported install component kind '{component.Definition.Kind}'.");
		}
	}

	private static ChoiceOption CreateChoiceOption(ChoiceText name, ModComponentOption option, bool isSelectedByDefault,
		Func<DownloadInfo, long> getDownloadSize) => new()
	{
		Name = name,
		Description = new ChoiceText.ComponentOptionDescription(option.Name, option.OptionDescription,
			option.InstallTask == null ? null : option.Downloads.Sum(getDownloadSize)),
		IsSelectedByDefault = isSelectedByDefault,
		UnavailableReason = option.InstallTask == null ? ChoiceText.UnavailableModNotUpdated.Instance : (ChoiceText?)null,
		FeedMarkdownPath = option.FeedMarkdownPath,
		ScreenshotPaths = option.ScreenshotPaths,
	};

	private static ChoiceOption CreateNoneOption(bool isSelectedByDefault) => new()
	{
		Name = ChoiceText.NoneOption.Instance,
		Description = new ChoiceText.Content(""),
		IsSelectedByDefault = isSelectedByDefault,
	};

	public void Apply(IReadOnlyList<ChoiceStepSelection> selections)
	{
		foreach (var (id, step, offers) in _steps)
		{
			var selected = selections.Single(x => x.Step == step).SelectedOptions.Single();
			var index = 0;
			while (!ReferenceEquals(step.Options[index], selected))
			{
				index++;
			}
			_selection.InstallTasks[id] = index < offers.Count ? offers[index].InstallTask : null;
		}

		_selection.IsApplied = true;
	}
}
