using System.Collections.Frozen;

namespace Aetherfolio.Core;

/// <summary>八制作职业用位集保存，标签结果集按当前个人数据重新派生。</summary>
public sealed record RecipeViewFilter(string Text = "", byte CraftJobs = byte.MaxValue, int MinLevel = 1, int MaxLevel = 100,
    RecipeProgressFilter Progress = RecipeProgressFilter.Uncrafted, RecipeKind? Kind = null, bool IncludeUnknown = true,
    bool UseRegex = true, RecipeSort Sort = RecipeSort.Level, string Tag = "", ItemTypeFilter? OutputType = null,
    uint? OutputItemId = null, RecipeNotebookFilter Notebook = RecipeNotebookFilter.General, string IngredientText = "",
    RecipeSpecialFilter? SpecialSection = null)
{
    public RecipeBrowserQuery ToQuery(PersonalData personal)
    {
        HashSet<uint>? outputs = OutputItemId is { } id ? [id] : null;
        if (Tag.Length > 0)
        {
            var tagged = personal.Items.Where(x => !x.Item.IsHQ && x.Tags.Contains(Tag, StringComparer.OrdinalIgnoreCase))
                .Select(x => x.Item.ItemId).ToHashSet();
            if (outputs is null)
                outputs = tagged;
            else
                outputs.IntersectWith(tagged);
        }
        return new(Text, Enumerable.Range(0, 8).Where(job => (CraftJobs & (1 << job)) != 0).Select(job => (uint)job).ToFrozenSet(),
            MinLevel, MaxLevel, Progress, Kind, outputs?.ToFrozenSet(), IncludeUnknown, UseRegex, Sort,
            Tag: Tag, OutputType: OutputType, Notebook: Notebook,
            SpecialSection: Notebook == RecipeNotebookFilter.Special ? SpecialSection : null);
    }
}

public sealed record NotebookViewState
{
    public RecipeViewFilter Recipes { get; init; } = new();
    public GatheringNotebookQuery Gathering { get; init; } = new();
    public AchievementQuery Achievements { get; init; } = new();
    public string RetainerVentureText { get; init; } = "";
    public uint? SelectedRecipeId
    {
        get; init;
    }
    public uint? SelectedAchievementId
    {
        get; init;
    }
}

/// <summary>只包含可重建查询条件和详情选中键，不含完成状态、计数或目录。</summary>
public sealed class NotebookViewStateStore
{
    public const int MaximumBytes = CharacterViewStateFile<NotebookViewState>.MaximumBytes;
    private readonly CharacterViewStateFile<NotebookViewState> file;
    public string FilePath => file.FilePath;
    public string BackupPath => file.BackupPath;
    public NotebookViewStateStore(string path, string scope) => file = new(path, scope, Validate);
    public ViewStateLoadResult<NotebookViewState> Load() => file.Load();
    public void Save(NotebookViewState state) => file.Save(state);

    public static void Validate(NotebookViewState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Recipes is not { } recipe || state.Gathering is not { } gathering || state.Achievements is not { } achievement
            || !Text(state.RetainerVentureText, 512)
            || state.SelectedRecipeId == 0 || state.SelectedAchievementId == 0
            || !Text(recipe.Text, 512) || !Text(recipe.Tag, 64) || !Text(recipe.IngredientText, 256)
            || !Range(recipe.MinLevel, recipe.MaxLevel)
            || !Enum.IsDefined(recipe.Progress) || !Enum.IsDefined(recipe.Sort) || !Enum.IsDefined(recipe.Notebook)
            || recipe.SpecialSection is { } section && (recipe.Notebook != RecipeNotebookFilter.Special
                || section.CategoryId == 0 || section.DivisionId == 0)
            || recipe.Kind is { } kind && !Enum.IsDefined(kind)
            || recipe.OutputItemId == 0 || recipe.OutputType is { } type && !Text(type.Category, 256)
            || !Text(gathering.Text, 128) || !Range(gathering.MinLevel, gathering.MaxLevel)
            || (gathering.Jobs & ~GatheringJobMask.All) != 0 || gathering.Map is { TerritoryId: 0 }
            || gathering.Completion is { } completion && !Enum.IsDefined(completion)
            || !Text(achievement.Text, 512) || achievement.Kind == 0 || achievement.Category == 0
            || achievement.RewardItemId == 0 || achievement.Completion is { } status && !Enum.IsDefined(status))
            throw new InvalidDataException("Invalid notebook view conditions.");
    }
    private static bool Text(string? value, int limit) => value is not null && value.Length <= limit;
    private static bool Range(int min, int max) => min >= 1 && max <= 100 && min <= max;
}
