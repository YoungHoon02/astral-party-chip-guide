using System.Text.Json;

namespace ChipGuide.Core;

public sealed record RuleLoad(RuleSet Rules, IReadOnlyList<string> Errors);

public static class RuleBook
{
    public static RuleLoad Load(string json, NameTable names)
    {
        using var document = Json.Parse(json, "rules.json");
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Json.Int(root, "version") != 1)
            throw new RuleFormatException("rules.json: version이 1인 객체여야 합니다");

        var builder = new Builder(names);
        if (root.TryGetProperty("roles", out var roles)) builder.ReadRoles(roles);
        if (root.TryGetProperty("characters", out var characters)) builder.ReadCharacters(characters);
        if (root.TryGetProperty("rules", out var rules)) builder.ReadRules(rules);
        return new RuleLoad(new RuleSet(builder.Rules, builder.Roles, builder.Builds), builder.Errors);
    }

    private sealed class Builder
    {
        private static readonly (string Key, Verdict Verdict)[] Lists =
            { ("core", Verdict.Core), ("good", Verdict.Good), ("avoid", Verdict.Avoid) };

        private readonly NameTable _names;
        public readonly List<ChipRule> Rules = new();
        public readonly Dictionary<int, Role> Roles = new();
        public readonly Dictionary<int, IReadOnlyList<BuildDef>> Builds = new();
        public readonly List<string> Errors = new();

        public Builder(NameTable names) => _names = names;

        public void ReadRoles(JsonElement roles)
        {
            if (!Expect(roles, JsonValueKind.Object, "roles")) return;
            foreach (var scope in roles.EnumerateObject())
            {
                var path = $"roles.{scope.Name}";
                if (RoleScope(scope.Name) is not { } target)
                {
                    Errors.Add($"{path}: common, dealer, support, skill 중 하나여야 합니다");
                    continue;
                }
                if (!Expect(scope.Value, JsonValueKind.Object, path)) continue;
                ReadLists(scope.Value, path, target.Label, target.Specificity, new Condition(Roles: target.Roles), null);
            }
        }

        public void ReadCharacters(JsonElement characters)
        {
            if (!Expect(characters, JsonValueKind.Object, "characters")) return;
            foreach (var character in characters.EnumerateObject())
            {
                var path = $"characters.{character.Name}";
                var heroes = _names.Hero(character.Name);
                if (heroes is null)
                {
                    Errors.Add($"{path}: '{character.Name}' 캐릭터를 찾을 수 없습니다");
                    continue;
                }
                var body = character.Value;
                if (!Expect(body, JsonValueKind.Object, path)) continue;
                if (body.TryGetProperty("role", out var roleElement))
                {
                    if (ParseRole(roleElement) is { } role)
                        foreach (var id in heroes) Roles[id] = role;
                    else
                        Errors.Add($"{path}.role: dealer, support, flex, skill 중 하나여야 합니다");
                }
                var whyMap = body.TryGetProperty("why", out var why) ? ReadWhyMap(why, $"{path}.why") : null;
                var firstRule = Rules.Count;
                ReadLists(body, path, character.Name, 2, new Condition(Character: heroes), whyMap);
                if (body.TryGetProperty("builds", out var builds))
                {
                    var sharedCore = new HashSet<int>();
                    var sharedListed = new HashSet<int>();
                    foreach (var rule in Rules.Skip(firstRule))
                        (rule.Verdict == Verdict.Core ? sharedCore : sharedListed).UnionWith(rule.RelicIds);
                    ReadBuilds(builds, path, character.Name, heroes, sharedCore, sharedListed, whyMap);
                }
            }
        }

        private void ReadBuilds(JsonElement builds, string path, string name, IReadOnlySet<int> heroes,
            IReadOnlySet<int> sharedCore, IReadOnlySet<int> sharedListed, IReadOnlyDictionary<int, string>? characterWhy)
        {
            path += ".builds";
            if (!Expect(builds, JsonValueKind.Object, path)) return;
            var defs = new List<BuildDef>();
            var rules = new List<ChipRule>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in builds.EnumerateObject())
            {
                var buildPath = $"{path}.{entry.Name}";
                if (entry.Name is not ("A" or "B" or "C"))
                {
                    Errors.Add($"{buildPath}: A, B, C 중 하나여야 합니다");
                    continue;
                }
                if (!seen.Add(entry.Name))
                {
                    Errors.Add($"{buildPath}: 중복된 빌드입니다");
                    continue;
                }
                if (ReadBuild(entry.Value, buildPath, entry.Name[0], name, heroes, sharedCore, sharedListed, characterWhy) is not { } read) continue;
                defs.Add(read.Def);
                rules.AddRange(read.Rules);
            }
            if (defs.Count < 2)
            {
                Errors.Add($"{path}: 빌드가 둘 이상 필요합니다");
                return;
            }
            Rules.AddRange(rules);
            IReadOnlyList<BuildDef> ordered = defs.OrderBy(d => d.Letter).ToList();
            foreach (var id in heroes) Builds[id] = ordered;
        }

        private (BuildDef Def, List<ChipRule> Rules)? ReadBuild(JsonElement body, string path, char letter, string name,
            IReadOnlySet<int> heroes, IReadOnlySet<int> sharedCore, IReadOnlySet<int> sharedListed, IReadOnlyDictionary<int, string>? characterWhy)
        {
            if (!Expect(body, JsonValueKind.Object, path)) return null;
            var label = TextSafety.Clean(Json.String(body, "label"));
            if (label.Length == 0)
            {
                Errors.Add($"{path}.label: 빌드 설명이 필요합니다");
                return null;
            }
            if (label.Length > 10)
            {
                Errors.Add($"{path}.label: 10자 이하여야 합니다");
                return null;
            }

            var whyMap = new Dictionary<int, string>();
            if (characterWhy is not null)
                foreach (var pair in characterWhy) whyMap[pair.Key] = pair.Value;
            if (body.TryGetProperty("why", out var why))
                foreach (var pair in ReadWhyMap(why, $"{path}.why")) whyMap[pair.Key] = pair.Value;

            var rules = new List<ChipRule>();
            var core = new HashSet<int>();
            void ReadList(string key, Verdict verdict, Condition condition)
            {
                if (!body.TryGetProperty(key, out var list) || !Expect(list, JsonValueKind.Array, $"{path}.{key}")) return;
                var index = 0;
                foreach (var item in list.EnumerateArray())
                {
                    var itemPath = $"{path}.{key}[{index++}]";
                    if (ReadChipRef(item, itemPath) is not { } chip) continue;
                    if (verdict == Verdict.Core && sharedCore.Overlaps(chip.Ids))
                    {
                        Errors.Add($"{itemPath}: '{ChipName(item)}'은(는) 공용 코어에 이미 있습니다");
                        continue;
                    }
                    if (verdict == Verdict.Core && sharedListed.Overlaps(chip.Ids))
                        Errors.Add($"{itemPath}: '{ChipName(item)}'은(는) 캐릭터 good/avoid에도 있습니다(같은 단계라 한쪽 판정만 남습니다)");
                    if (verdict == Verdict.Core) core.UnionWith(chip.Ids);
                    var reason = chip.Why ?? FirstWhy(whyMap, chip.Ids) ?? $"{name} {BuildLabel(verdict, letter)}";
                    rules.Add(new ChipRule(chip.Ids, verdict, TextSafety.Clean(reason), 2, condition, chip.MinGrade, letter));
                }
            }

            if (!body.TryGetProperty("core", out _))
            {
                Errors.Add($"{path}.core: 칩이 하나 이상 필요합니다");
                return null;
            }
            ReadList("core", Verdict.Core, new Condition(Character: heroes));
            if (core.Count == 0)
            {
                Errors.Add($"{path}.core: 칩이 하나 이상 필요합니다");
                return null;
            }
            var owned = new Condition(Owned: core, Character: heroes);
            ReadList("good", Verdict.Good, owned);
            ReadList("avoid", Verdict.Avoid, owned);
            return (new BuildDef(letter, label, core), rules);
        }

        private static string? ChipName(JsonElement item) =>
            item.ValueKind == JsonValueKind.String ? item.GetString() : Json.String(item, "chip");

        private static string BuildLabel(Verdict verdict, char letter) => verdict switch
        {
            Verdict.Core => $"코어 {letter}",
            Verdict.Good => $"빌드 {letter} 무난",
            _ => $"빌드 {letter} 보류",
        };

        public void ReadRules(JsonElement rules)
        {
            if (!Expect(rules, JsonValueKind.Array, "rules")) return;
            var index = 0;
            foreach (var rule in rules.EnumerateArray())
            {
                var path = $"rules[{index++}]";
                if (!Expect(rule, JsonValueKind.Object, path)) continue;
                if (ReadCondition(rule, path) is not { } condition) continue;
                if (!rule.TryGetProperty("verdict", out var verdictElement) || ParseVerdict(verdictElement) is not { } verdict)
                {
                    Errors.Add($"{path}.verdict: core, good, avoid 중 하나여야 합니다");
                    continue;
                }
                var why = Json.String(rule, "why");
                if (string.IsNullOrWhiteSpace(why))
                {
                    Errors.Add($"{path}.why: 조건부 규칙에는 이유 문구가 필요합니다");
                    continue;
                }
                if (!rule.TryGetProperty("chip", out var chipElement))
                {
                    Errors.Add($"{path}.chip: 칩이 없습니다");
                    continue;
                }
                if (ReadChipRef(chipElement, $"{path}.chip") is not { } chip) continue;
                var minGrade = chip.MinGrade;
                if (rule.TryGetProperty("minGrade", out var gradeElement))
                {
                    minGrade = ParseGrade(gradeElement);
                    if (minGrade is null)
                    {
                        Errors.Add($"{path}.minGrade: blue, purple, orange 중 하나여야 합니다");
                        continue;
                    }
                }
                Rules.Add(new ChipRule(chip.Ids, verdict, TextSafety.Clean(why), 2 + condition.Kinds, condition.Value, minGrade));
            }
        }

        private void ReadLists(JsonElement scope, string path, string label, int specificity, Condition condition,
            IReadOnlyDictionary<int, string>? whyMap)
        {
            foreach (var (key, verdict) in Lists)
            {
                if (!scope.TryGetProperty(key, out var list)) continue;
                if (!Expect(list, JsonValueKind.Array, $"{path}.{key}")) continue;
                var index = 0;
                foreach (var item in list.EnumerateArray())
                {
                    if (ReadChipRef(item, $"{path}.{key}[{index++}]") is not { } chip) continue;
                    var why = chip.Why ?? FirstWhy(whyMap, chip.Ids) ?? $"{label} {VerdictLabel(verdict)}";
                    Rules.Add(new ChipRule(chip.Ids, verdict, TextSafety.Clean(why), specificity, condition, chip.MinGrade));
                }
            }
        }

        private (IReadOnlySet<int> Ids, Grade? MinGrade, string? Why)? ReadChipRef(JsonElement item, string path)
        {
            string? name;
            Grade? minGrade = null;
            string? why = null;
            if (item.ValueKind == JsonValueKind.String)
            {
                name = item.GetString();
            }
            else if (item.ValueKind == JsonValueKind.Object)
            {
                name = Json.String(item, "chip");
                why = Json.String(item, "why");
                if (string.IsNullOrWhiteSpace(why)) why = null;
                if (item.TryGetProperty("minGrade", out var gradeElement))
                {
                    minGrade = ParseGrade(gradeElement);
                    if (minGrade is null)
                    {
                        Errors.Add($"{path}.minGrade: blue, purple, orange 중 하나여야 합니다");
                        return null;
                    }
                }
            }
            else
            {
                Errors.Add($"{path}: 칩 이름 문자열이나 {{ \"chip\": \"이름\" }} 객체여야 합니다");
                return null;
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                Errors.Add($"{path}: 칩 이름이 비어 있습니다");
                return null;
            }
            if (_names.Chip(name) is not { } ids)
            {
                Errors.Add($"{path}: '{name}' 칩을 찾을 수 없습니다");
                return null;
            }
            return (ids, minGrade, why);
        }

        private (Condition Value, int Kinds)? ReadCondition(JsonElement rule, string path)
        {
            if (!rule.TryGetProperty("when", out var whenElement) || whenElement.ValueKind != JsonValueKind.Object)
            {
                Errors.Add($"{path}.when: 조건 객체가 필요합니다");
                return null;
            }
            IReadOnlySet<int>? owned = null, ally = null, map = null, character = null, allyOwned = null;
            IReadOnlySet<Role>? roles = null;
            Bounds? level = null, round = null;
            var kinds = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in whenElement.EnumerateObject())
            {
                var conditionPath = $"{path}.when.{property.Name}";
                if (!seen.Add(property.Name))
                {
                    Errors.Add($"{conditionPath}: 중복된 조건입니다");
                    return null;
                }
                kinds++;
                if (property.Name == "role")
                {
                    if (ReadRoles(property.Value, conditionPath) is not { } parsed) return null;
                    roles = parsed;
                    continue;
                }
                if (property.Name is "level" or "round")
                {
                    if (ReadBounds(property.Value, conditionPath) is not { } bounds) return null;
                    if (property.Name == "level") level = bounds;
                    else round = bounds;
                    continue;
                }
                Func<string, IReadOnlySet<int>?>? resolve = property.Name switch
                {
                    "owned" or "allyOwned" => _names.Chip,
                    "ally" or "character" => _names.Hero,
                    "map" => _names.Map,
                    _ => null,
                };
                if (resolve is null)
                {
                    Errors.Add($"{conditionPath}: owned, allyOwned, ally, map, character, role, level, round 중 하나여야 합니다");
                    return null;
                }
                if (ReadNames(property.Value, conditionPath, resolve) is not { } ids) return null;
                switch (property.Name)
                {
                    case "owned": owned = ids; break;
                    case "allyOwned": allyOwned = ids; break;
                    case "ally": ally = ids; break;
                    case "character": character = ids; break;
                    default: map = ids; break;
                }
            }
            if (kinds == 0)
            {
                Errors.Add($"{path}.when: 조건이 비어 있습니다");
                return null;
            }
            return (new Condition(owned, ally, map, character, roles, allyOwned, level, round), kinds);
        }

        private Bounds? ReadBounds(JsonElement value, string path)
        {
            if (value.ValueKind != JsonValueKind.Object)
            {
                Errors.Add($"{path}: {{ \"min\": 숫자, \"max\": 숫자 }} 형태여야 합니다");
                return null;
            }
            int? min = null, max = null;
            foreach (var bound in value.EnumerateObject())
            {
                if (bound.Name is not ("min" or "max") || bound.Value.ValueKind != JsonValueKind.Number || !bound.Value.TryGetInt32(out var number) || number < 0)
                {
                    Errors.Add($"{path}.{bound.Name}: min, max에 0 이상의 정수만 쓸 수 있습니다");
                    return null;
                }
                if (bound.Name == "min") min = number;
                else max = number;
            }
            if (min is null && max is null || min > max)
            {
                Errors.Add($"{path}: min과 max 중 하나 이상이 필요하고 min은 max보다 클 수 없습니다");
                return null;
            }
            return new Bounds(min, max);
        }

        private IReadOnlySet<Role>? ReadRoles(JsonElement list, string path)
        {
            var result = new HashSet<Role>();
            if (list.ValueKind == JsonValueKind.Array)
                foreach (var item in list.EnumerateArray())
                {
                    if (ParseRole(item) is not { } role)
                    {
                        result.Clear();
                        break;
                    }
                    result.Add(role);
                }
            if (result.Count > 0) return result;
            Errors.Add($"{path}: dealer, support, flex, skill 중 하나 이상이 든 배열이어야 합니다");
            return null;
        }

        private IReadOnlySet<int>? ReadNames(JsonElement list, string path, Func<string, IReadOnlySet<int>?> resolve)
        {
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
            {
                Errors.Add($"{path}: 이름이 하나 이상 든 배열이어야 합니다");
                return null;
            }
            var result = new HashSet<int>();
            foreach (var item in list.EnumerateArray())
            {
                var name = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                if (string.IsNullOrWhiteSpace(name) || resolve(name) is not { } ids)
                {
                    Errors.Add($"{path}: '{name}'을(를) 찾을 수 없습니다");
                    return null;
                }
                result.UnionWith(ids);
            }
            return result;
        }

        private Dictionary<int, string> ReadWhyMap(JsonElement why, string path)
        {
            var result = new Dictionary<int, string>();
            if (!Expect(why, JsonValueKind.Object, path)) return result;
            foreach (var property in why.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String || _names.Chip(property.Name) is not { } ids)
                {
                    Errors.Add($"{path}.{property.Name}: 칩 이름과 문구 문자열이어야 합니다");
                    continue;
                }
                var text = property.Value.GetString()!;
                if (string.IsNullOrWhiteSpace(text))
                {
                    Errors.Add($"{path}.{property.Name}: 이유 문구가 비어 있습니다");
                    continue;
                }
                foreach (var id in ids) result[id] = text;
            }
            return result;
        }

        private bool Expect(JsonElement element, JsonValueKind kind, string path)
        {
            if (element.ValueKind == kind) return true;
            Errors.Add($"{path}: {(kind == JsonValueKind.Object ? "객체여야 합니다" : "배열이어야 합니다")}");
            return false;
        }

        private static string? FirstWhy(IReadOnlyDictionary<int, string>? whyMap, IReadOnlySet<int> ids)
        {
            if (whyMap is null) return null;
            foreach (var id in ids)
                if (whyMap.TryGetValue(id, out var why)) return why;
            return null;
        }

        private static (int Specificity, IReadOnlySet<Role>? Roles, string Label)? RoleScope(string name) => name switch
        {
            "common" => (0, null, "공용"),
            "dealer" => (1, new HashSet<Role> { Role.Dealer, Role.Flex }, "딜러 공용"),
            "support" => (1, new HashSet<Role> { Role.Support, Role.Flex }, "서포터 공용"),
            "skill" => (1, new HashSet<Role> { Role.Skill }, "스킬 딜러 공용"),
            _ => null,
        };

        private static string VerdictLabel(Verdict verdict) => verdict switch
        {
            Verdict.Core => "코어",
            Verdict.Good => "무난",
            _ => "보류",
        };

        private static Role? ParseRole(JsonElement element) =>
            (element.ValueKind == JsonValueKind.String ? element.GetString()?.ToLowerInvariant() : null) switch
            {
                "dealer" => Role.Dealer,
                "support" => Role.Support,
                "flex" => Role.Flex,
                "skill" => Role.Skill,
                _ => null,
            };

        private static Verdict? ParseVerdict(JsonElement element) =>
            (element.ValueKind == JsonValueKind.String ? element.GetString()?.ToLowerInvariant() : null) switch
            {
                "core" => Verdict.Core,
                "good" => Verdict.Good,
                "avoid" => Verdict.Avoid,
                _ => null,
            };

        private static Grade? ParseGrade(JsonElement element)
        {
            var grade = NameTable.ParseGrade(element.ValueKind == JsonValueKind.String ? element.GetString() : null);
            return grade == Grade.None ? null : grade;
        }
    }
}
