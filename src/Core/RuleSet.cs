namespace ChipGuide.Core;

public sealed record Bounds(int? Min, int? Max)
{
    public bool Contains(int value) => (Min is null || value >= Min) && (Max is null || value <= Max);
}

public sealed record Condition(
    IReadOnlySet<int>? Owned = null,
    IReadOnlySet<int>? Ally = null,
    IReadOnlySet<int>? Map = null,
    IReadOnlySet<int>? Character = null,
    IReadOnlySet<Role>? Roles = null,
    IReadOnlySet<int>? AllyOwned = null,
    Bounds? Level = null,
    Bounds? Round = null)
{
    // 판 진행도를 읽지 못한 상황(로비 미리보기 등)에서는 진행도 조건이 붙은 규칙을 걸지 않는다.
    public bool Matches(Situation situation, Role? role) =>
        (Owned is null || Owned.Overlaps(situation.OwnedRelics))
        && (Ally is null || Ally.Overlaps(situation.AllyHeroes))
        && (Map is null || Map.Contains(situation.MapId))
        && (Character is null || Character.Contains(situation.HeroId))
        && (Roles is null || role is { } known && Roles.Contains(known))
        && (AllyOwned is null || AllyOwned.Overlaps(situation.AllyRelics))
        && (Level is null || situation.Level is { } level && Level.Contains(level))
        && (Round is null || situation.Round is { } round && Round.Contains(round));
}

public sealed record ChipRule(
    IReadOnlySet<int> RelicIds,
    Verdict Verdict,
    string Why,
    int Specificity,
    Condition When,
    Grade? MinGrade = null,
    char? Build = null);

public sealed record BuildDef(char Letter, string Label, IReadOnlySet<int> Core);

public sealed record RuleSet(
    IReadOnlyList<ChipRule> Rules,
    IReadOnlyDictionary<int, Role> Roles,
    IReadOnlyDictionary<int, IReadOnlyList<BuildDef>>? Builds = null)
{
    public static RuleSet Empty { get; } = new(Array.Empty<ChipRule>(), new Dictionary<int, Role>());

    public IReadOnlyList<BuildDef> BuildsOf(int heroId) =>
        Builds is not null && Builds.TryGetValue(heroId, out var builds) ? builds : Array.Empty<BuildDef>();
}
