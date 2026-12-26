using ChipGuide.Core;
using ChipGuide.Plugin.Game;
using ChipGuide.Plugin.Runtime;
using ChipGuide.Plugin.View;
using UnityEngine;

namespace ChipGuide.Plugin;

internal static class Guide
{
    private const float ScanInterval = 0.2f, FileCheckInterval = 2f, NamesRetryInterval = 3f;

    private static readonly Feature Template = new("템플릿 생성");
    private static readonly Feature Badges = new("칩 가이드", BadgeView.Clear);
    private static readonly Feature Settings = new("설정 창 묶음", SettingsSection.Detach);
    private static RuleFiles _files = null!;
    private static RuleSource _rules = null!;
    private static float _nextScan, _nextFileCheck, _nextNamesTry;
    private static bool _namesSynced;
    private static readonly IReadOnlySet<Keyword> NoKeywords = new HashSet<Keyword>();
    private static string _signature = "";
    private static bool _pve;
    private static bool _hidden;

    internal static void Init()
    {
        _files = new RuleFiles(Plugin.Folder);
        Action<string> log = message => Plugin.Logger.LogInfo($"[규칙] {message}");
        _rules = new RuleSource(_files.ReadNames, _files.ReadRules, log, _files.ReadReference);
        Badges.Run(() =>
        {
            _files.Update(Plugin.Version, log);
            _files.Changed();
            _rules.Reload();
        });
    }

    internal static void Tick()
    {
        Template.Run(TickTemplate);
        Badges.Run(TickBadges);
        Settings.Run(SettingsSection.Tick);
    }

    internal static void Refresh() => _signature = "";

    // 게임 업데이트·언어 변경을 따라가도록 세션마다 게임 데이터가 준비되면 한 번 자동으로 맞춘다.
    private static void TickTemplate()
    {
        var now = Time.unscaledTime;
        if (_namesSynced || now < _nextNamesTry) return;
        _nextNamesTry = now + NamesRetryInterval;
        if (ExportNames() is { } count)
        {
            _namesSynced = true;
            Plugin.Logger.LogInfo($"게임 데이터로 names.json을 확인했습니다: 칩 {count}개");
        }
    }

    private static int? ExportNames()
    {
        // 핫업데이트 어셈블리가 로드되기 전에는 설정 테이블 클래스가 없다.
        if (RuntimeObject.FindClass("", "StaticConfigure") == IntPtr.Zero) return null;
        try
        {
            return GameTables.ExportNames(Path.Combine(Plugin.Folder, "names.json"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Plugin.Logger.LogWarning($"names.json을 쓰지 못했습니다({ex.Message}). 잠시 뒤 다시 시도합니다.");
            return null;
        }
    }

    private static void TickBadges()
    {
        var now = Time.unscaledTime;
        if (now >= _nextFileCheck)
        {
            _nextFileCheck = now + FileCheckInterval;
            if (_files.Changed()) _rules.Reload();
        }

        if (Input.GetKeyDown(Plugin.ToggleKey.Value))
        {
            _hidden = !_hidden;
            Plugin.Logger.LogInfo(_hidden ? "칩 가이드 표시를 숨겼습니다." : "칩 가이드 표시를 다시 켰습니다.");
        }
        var root = GameUi.Root();
        if (!Plugin.Enabled.Value || _hidden || root == null)
        {
            _pve = false;
            Hide();
            return;
        }

        var scan = now >= _nextScan;
        if (scan)
        {
            _nextScan = now + ScanInterval;
            _pve = PveGate.Open();
        }
        if (!_pve)
        {
            Hide();
            return;
        }
        if (BadgeView.Showing)
        {
            if (!BadgeView.StillAttached()) Hide();
            else BadgeView.Update(root);
        }
        if (scan) Scan(root);
    }

    private static void Scan(RuntimeObject root)
    {
        var screen = ChipScreen.Read(root);
        if (screen == null)
        {
            Hide();
            return;
        }
        var signature = $"{_rules.Version}|{string.Join(",", screen.Cards.Select(c => $"{c.Item.Pointer:X}:{c.RelicId}"))}";
        if (signature == _signature) return;
        var situation = GameState.Read();
        if (situation == null)
        {
            Hide();
            return;
        }

        var infos = screen.Cards.Select(card => GameTables.ChipInfo(card.RelicId)).ToList();
        var options = screen.Cards.Select((card, i) => new ChipOption(card.RelicId, infos[i].Grade)).ToList();
        var advice = ChipAdvisor.Advise(_rules.Current, situation, options);
        var ownedKeywords = situation.OwnedRelics.Select(id => GameTables.ChipInfo(id).Keyword).ToList();
        var owned = KeywordLock.Owned(ownedKeywords);
        var recommend = Plugin.Recommendation.Value;
        var warn = Plugin.KeywordWarning.Value;
        var core = recommend && warn && owned.Count == KeywordLock.Limit - 1
            ? ChipAdvisor.CoreChips(_rules.Current, situation).Select(id => (GameTables.ChipName(id), GameTables.ChipInfo(id).Keyword)).ToList()
            : null;
        var warnings = infos.Select(info => warn ? KeywordLock.Warning(owned, info.Keyword, core) : null).ToList();
        var panel = Plugin.KeywordPanel.Value
            ? KeywordLock.Keywords.Select(k => new KeywordRow(k, KeywordLock.State(owned, k), ownedKeywords.Count(o => o == k), GameTables.KeywordChips(k, situation.MapId))).ToList()
            : null;
        var coreChips = recommend && Plugin.CoreStrip.Value ? CoreChips(situation) : null;
        var builds = ChipAdvisor.Builds(_rules.Current, situation);
        var roles = screen.Cards.Select(card => GameTables.ChipRoleOf(card.RelicId)).ToList();
        var showRoles = Plugin.ShowRoleWeights.Value;
        var weights = showRoles && GameTables.HeroWeights(situation.HeroId) is { } baseWeights
            ? situation.OwnedRelics.Aggregate(baseWeights, (sum, id) => sum.Add(GameTables.ChipRoleOf(id).Added))
            : null;
        BadgeView.Show(screen.Container,
            screen.Cards.Select((card, i) => new CardView(card.Item, GameTables.ChipName(card.RelicId), recommend ? advice[i] : null, warnings[i], warn ? KeywordLock.WouldLock(owned, infos[i].Keyword) : NoKeywords, roles[i],
                infos[i].Keyword, KeywordLock.State(owned, infos[i].Keyword), recommend ? BuildCaption(advice[i], builds) : null)).ToList(),
            panel, coreChips, recommend && Plugin.BuildPanel.Value ? builds : null, weights, showRoles);
        _signature = signature;

        if (Plugin.Diagnostics.Value)
            Plugin.Logger.LogInfo($"[진단] 캐릭터={situation.HeroId} 보유={string.Join(",", situation.OwnedRelics)} 아군={string.Join(",", situation.AllyHeroes)} 아군 칩={string.Join(",", situation.AllyRelics)} 맵={situation.MapId} 레벨={situation.Level?.ToString() ?? "모름"} 라운드={situation.Round?.ToString() ?? "모름"} "
                + $"보유 키워드={string.Join(",", owned)} 가중치={weights?.ToString() ?? "없음"} 빌드={(builds == null ? "없음" : string.Join(",", builds.Select(b => b.Letter)))} "
                + $"판정={string.Join(" / ", options.Select((o, i) => $"{o.RelicId}({o.Grade},{infos[i].Keyword})={advice[i]?.Verdict.ToString() ?? "없음"}{(warnings[i] != null ? "+키워드경고" : "")}"))}");
    }

    private static string? BuildCaption(Advice? advice, IReadOnlyList<BuildLine>? builds)
    {
        if (advice == null || advice.Builds.Count == 0) return null;
        var letters = string.Join("·", advice.Builds);
        var labels = advice.Builds.Select(letter => builds?.FirstOrDefault(build => build.Letter == letter)?.Label).OfType<string>().ToList();
        return labels.Count == 0 ? $"코어 {letters}" : $"코어 {letters} ({string.Join("·", labels)})";
    }

    // 등급만 다른 칩은 이름으로 합쳐, 어느 등급이든 하나 가졌으면 보유로 보고 빌드 글자도 모은다.
    private static IReadOnlyList<CoreChip> CoreChips(Situation situation)
    {
        var ownedNames = situation.OwnedRelics.Select(GameTables.ChipName).ToHashSet();
        var chips = new List<ChipIcon>();
        var letters = new Dictionary<string, SortedSet<char>>();
        foreach (var advice in ChipAdvisor.CoreAdvice(_rules.Current, situation))
        {
            if (GameTables.ChipIconOf(advice.Option.RelicId, situation.MapId) is not { } chip) continue;
            if (!letters.TryGetValue(chip.Name, out var set))
            {
                letters[chip.Name] = set = new SortedSet<char>();
                chips.Add(chip);
            }
            set.UnionWith(advice.Builds);
        }
        // 글자 없는 공용 코어('\0')가 A·B·C보다 앞에 온다. OrderBy는 안정 정렬이라 같은 그룹 안에서는 원래 순서가 남는다.
        return chips
            .Select(chip => new CoreChip(chip, ownedNames.Contains(chip.Name), letters[chip.Name].ToList()))
            .OrderBy(chip => chip.Builds.FirstOrDefault())
            .ToList();
    }

    private static void Hide()
    {
        if (BadgeView.Showing) BadgeView.Clear();
        _signature = "";
    }
}
