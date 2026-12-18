using System.Text.Json;

namespace ChipGuide.Core.Tests;

public class ShippedRulesTests
{
    private static readonly string Root = FindRoot();
    internal static readonly string RulesPath = Path.Combine(Root, "rules", "rules.json");
    private static readonly string NamesJson = File.ReadAllText(Path.Combine(Root, "tests", "ChipGuide.Core.Tests", "Fixtures", "names.json"));
    internal static readonly NameTable Names = NameTable.Parse(NamesJson);
    private static readonly RuleLoad Load = RuleBook.Load(File.ReadAllText(RulesPath), Names);
    private static readonly Dictionary<int, Keyword> ChipKeywords = JsonDocument.Parse(NamesJson).RootElement.GetProperty("chips").EnumerateArray()
        .ToDictionary(c => c.GetProperty("id").GetInt32(), c => (Keyword)c.GetProperty("keyword").GetInt32());

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ChipGuide.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("ChipGuide.sln이 있는 폴더를 찾을 수 없습니다");
    }

    private static int Hero(string name) => Names.Hero(name)!.Single();

    private static HashSet<int> ChipIds(IEnumerable<string> names) => names.SelectMany(name => Names.Chip(name)!).ToHashSet();

    private static Situation At(string hero, string when)
    {
        var parts = when.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split(':')).ToDictionary(p => p[0], p => p[1]);
        string[] Value(string key) => parts.TryGetValue(key, out var value) ? value.Split(',') : Array.Empty<string>();
        return new Situation(Hero(hero),
            ChipIds(Value("owned")),
            Value("ally").Select(Hero).ToHashSet(),
            Value("map") is [var map] ? Names.Map(map)!.First() : 0,
            ChipIds(Value("allyOwned")),
            id => ChipKeywords.GetValueOrDefault(id));
    }

    [Fact]
    public void 기본_규칙_파일은_오류_없이_읽힌다() => Assert.Empty(Load.Errors);

    [Fact]
    public void 영어_게임에서도_동봉한_참조표로_모든_규칙을_읽는다()
    {
        var english = NameTable.Parse(File.ReadAllText(Path.Combine(Root, "tests", "ChipGuide.Core.Tests", "Fixtures", "names.en.json")));
        var reference = NameTable.Parse(File.ReadAllText(Path.Combine(Root, "rules", "names.ko.json")));

        var load = RuleBook.Load(File.ReadAllText(RulesPath), english.WithFallback(reference));

        Assert.Empty(load.Errors);
        Assert.Equal(Load.Rules.Rules.Count, load.Rules.Rules.Count);
    }

    [Fact]
    public void 참조표는_한국어_픽스처와_이름이_같다()
    {
        var reference = NameTable.Parse(File.ReadAllText(Path.Combine(Root, "rules", "names.ko.json")));

        var load = RuleBook.Load(File.ReadAllText(RulesPath), reference);

        Assert.Empty(load.Errors);
        Assert.Equal(Load.Rules.Rules.Count, load.Rules.Rules.Count);
    }

    [Fact]
    public void 모든_캐릭터는_코어가_넷_이상이고_코어_키워드는_두_종류를_넘지_않는다()
    {
        using var document = JsonDocument.Parse(NamesJson);
        var chips = document.RootElement.GetProperty("chips").EnumerateArray()
            .ToDictionary(c => c.GetProperty("id").GetInt32(), c => (Base: c.GetProperty("base").GetString()!, Keyword: (Keyword)c.GetProperty("keyword").GetInt32()));
        var heroes = document.RootElement.GetProperty("heroes").EnumerateArray().Select(h => h.GetProperty("name").GetString()!);

        foreach (var hero in heroes)
        {
            var builds = Load.Rules.BuildsOf(Hero(hero));
            // 빌드끼리 칩을 나눠 쓰면 칩 하나로는 빌드 하나만 고를 수 없어, 그 빌드 코어를 모두 가진 판에 키워드 제한까지 적용해 경로를 만든다.
            var situations = builds.Count == 0
                ? new[] { (Label: hero, Situation: At(hero, "")) }
                : builds.Select(b => (Label: $"{hero} 코어 {b.Letter}",
                    Situation: new Situation(Hero(hero), b.Core.ToHashSet(), new HashSet<int>(), 0, new HashSet<int>(), id => ChipKeywords.GetValueOrDefault(id)))).ToArray();
            foreach (var (label, situation) in situations)
            {
                var core = ChipAdvisor.CoreChips(Load.Rules, situation).Select(id => chips[id]).ToList();
                Assert.True(core.Select(c => c.Base).Distinct().Count() >= 4, $"{label}: 코어 {core.Select(c => c.Base).Distinct().Count()}개");
                Assert.True(KeywordLock.Owned(core.Select(c => c.Keyword)).Count <= KeywordLock.Limit, $"{label}: 코어 키워드가 서로 막음");
            }
        }
    }

    [Fact]
    public void 자스민은_표식_칩을_가지면_에너지_공용_코어와_함께_못_가는_스타_이동_빌드를_뺀다() =>
        Assert.Equal(new[] { 'B' }, ChipAdvisor.Builds(Load.Rules, At("자스민", "owned:마킹 스프레이"))!.Select(b => b.Letter));

    [Theory]
    [InlineData("", "AB")]
    [InlineData("owned:비타민 알약", "AB")]
    [InlineData("owned:슈팅 스타", "A")]
    [InlineData("owned:닌자 수리검", "B")]
    public void 미미는_스타라이트와_표식_중_고른_쪽_빌드만_남는다(string when, string open) =>
        Assert.Equal(open, string.Concat(ChipAdvisor.Builds(Load.Rules, At("미미", when))!.Select(b => b.Letter)));

    [Theory]
    [InlineData("니카이도 히로", "", "AB")]
    [InlineData("니카이도 히로", "owned:에너지 소드", "A")]
    [InlineData("니카이도 히로", "owned:손전등", "B")]
    [InlineData("사쿠라바 에마", "", "AB")]
    [InlineData("사쿠라바 에마", "owned:8면체 주사위", "A")]
    [InlineData("사쿠라바 에마", "owned:타겟 보드", "B")]
    public void 히로와_에마는_고른_쪽_빌드만_남는다(string hero, string when, string open) =>
        Assert.Equal(open, string.Concat(ChipAdvisor.Builds(Load.Rules, At(hero, when))!.Select(b => b.Letter)));

    [Theory]
    [InlineData("알라나", "", "ABC")]
    [InlineData("알라나", "owned:전기 코어", "AB")]
    [InlineData("알라나", "owned:커터칼", "AC")]
    [InlineData("알라나", "owned:커터칼,타겟 보드", "C")]
    public void 세_갈래_빌드는_키워드를_고를수록_좁혀진다(string hero, string when, string open) =>
        Assert.Equal(open, string.Concat(ChipAdvisor.Builds(Load.Rules, At(hero, when))!.Select(b => b.Letter)));

    [Theory]
    [InlineData("파파라", "숫돌", Grade.Purple, "owned:커터칼", Verdict.Core)]
    [InlineData("파파라", "숫돌", Grade.Purple, "allyOwned:고기 가득 스튜", Verdict.Core)]
    [InlineData("알라나", "숫돌", Grade.Purple, "owned:커터칼", Verdict.Avoid)]
    [InlineData("알라나", "커터칼", Grade.Purple, "owned:아드레날린", Verdict.Avoid)]
    [InlineData("마무시", "커터칼", Grade.Purple, "", Verdict.Good)]
    [InlineData("마무시", "커터칼", Grade.Purple, "map:영혼 축제", Verdict.Good)]
    [InlineData("자스민", "표준 조준경", Grade.Purple, "", Verdict.Core)]
    [InlineData("자스민", "8면체 주사위", Grade.Blue, "", Verdict.Core)]
    [InlineData("자스민", "표준 조준경", Grade.Purple, "owned:8면체 주사위", Verdict.Avoid)]
    [InlineData("자스민", "손전등", Grade.Purple, "owned:이글 아이 조준경", Verdict.Avoid)]
    [InlineData("자스민", "워프 엔진", Grade.Blue, "owned:이글 아이 조준경", Verdict.Core)]
    [InlineData("자스민", "복싱 글러브", Grade.Blue, "", Verdict.Core)]
    [InlineData("자스민", "8면체 주사위", Grade.Blue, "owned:타겟 보드", Verdict.Avoid)]
    [InlineData("자스민", "타겟 보드", Grade.Blue, "", Verdict.Core)]
    [InlineData("자스민", "타겟 보드", Grade.Blue, "owned:8면체 주사위", Verdict.Avoid)]
    [InlineData("자스민", "표준 조준경", Grade.Purple, "owned:타겟 보드", Verdict.Core)]
    [InlineData("니디 걸", "아드레날린", Grade.Orange, "", Verdict.Good)]
    [InlineData("니디 걸", "커터칼", Grade.Purple, "", Verdict.Core)]
    [InlineData("니디 걸", "커터칼", Grade.Purple, "owned:숫돌", Verdict.Core)]
    [InlineData("니디 걸", "구급 상자", Grade.Blue, "owned:아드레날린", Verdict.Avoid)]
    [InlineData("니디 걸", "아드레날린", Grade.Orange, "owned:커터칼", Verdict.Avoid)]
    [InlineData("니디 걸", "완충 방패", Grade.Blue, "owned:아드레날린", Verdict.Core)]
    [InlineData("도로시 헤이즈", "이글 아이 조준경", Grade.Orange, "", Verdict.Good)]
    [InlineData("미미", "휴대용 선풍기", Grade.Blue, "", Verdict.Avoid)]
    [InlineData("미미", "휴대용 선풍기", Grade.Purple, "", Verdict.Core)]
    [InlineData("테루", "이글 아이 조준경", Grade.Orange, "", Verdict.Avoid)]
    [InlineData("루카", "표준 조준경", Grade.Purple, "", Verdict.Good)]
    [InlineData("루카", "이글 아이 조준경", Grade.Orange, "", Verdict.Avoid)]
    [InlineData("패니", "휴대용 선풍기", Grade.Purple, "ally:린", Verdict.Core)]
    [InlineData("패니", "휴대용 선풍기", Grade.Purple, "", Verdict.Good)]
    [InlineData("패니", "휴대용 선풍기", Grade.Blue, "ally:보니", Verdict.Good)]
    [InlineData("패니", "휴대용 선풍기", Grade.Purple, "ally:보니", Verdict.Core)]
    [InlineData("루루", "휴대용 선풍기", Grade.Blue, "", Verdict.Avoid)]
    [InlineData("루루", "휴대용 선풍기", Grade.Blue, "ally:보니", Verdict.Good)]
    [InlineData("미미", "휴대용 선풍기", Grade.Purple, "ally:보니", Verdict.Core)]
    [InlineData("루루", "마법 화살통", Grade.Purple, "ally:린", null)]
    [InlineData("루루", "마법 화살통", Grade.Purple, "ally:보니", null)]
    [InlineData("메가스", "닌자 수리검", Grade.Orange, "ally:보니", Verdict.Good)]
    [InlineData("린", "복싱 글러브", Grade.Purple, "", Verdict.Avoid)]
    [InlineData("코마치", "은행 카드", Grade.Blue, "", null)]
    [InlineData("알라나", "표준 조준경", Grade.Purple, "", Verdict.Core)]
    [InlineData("알라나", "커터칼", Grade.Purple, "ally:루루", Verdict.Core)]
    [InlineData("알라나", "커터칼", Grade.Purple, "owned:아드레날린;ally:루루", Verdict.Avoid)]
    [InlineData("파파라", "커터칼", Grade.Purple, "owned:아드레날린;ally:루루", Verdict.Core)]
    [InlineData("파루난", "커터칼", Grade.Purple, "ally:루루", null)]
    [InlineData("사이크스", "커터칼", Grade.Purple, "ally:루루", Verdict.Avoid)]
    [InlineData("테루", "스타 코인 해머", Grade.Orange, "", Verdict.Avoid)]
    [InlineData("펭", "슈팅 스타", Grade.Purple, "", null)]
    [InlineData("미사키", "아드레날린", Grade.Orange, "", Verdict.Avoid)]
    [InlineData("마무시", "대형 배낭", Grade.Purple, "", Verdict.Good)]
    [InlineData("질 스팅레이", "우정 배지", Grade.Purple, "allyOwned:아드레날린", Verdict.Good)]
    [InlineData("토노 한나", "우정 배지", Grade.Purple, "allyOwned:아드레날린", Verdict.Avoid)]
    [InlineData("알라나", "아드레날린", Grade.Orange, "ally:질 스팅레이", Verdict.Good)]
    [InlineData("알라나", "아드레날린", Grade.Orange, "ally:도로시 헤이즈", Verdict.Avoid)]
    [InlineData("알라나", "숫돌", Grade.Purple, "ally:판다맨", Verdict.Avoid)]
    [InlineData("파파라", "숫돌", Grade.Purple, "ally:루루", Verdict.Core)]
    [InlineData("테루", "슈팅 스타", Grade.Purple, "owned:복싱 글러브;map:마법 학교", Verdict.Avoid)]
    [InlineData("테루", "ATM기", Grade.Blue, "allyOwned:ATM기", Verdict.Good)]
    [InlineData("마무시", "ATM기", Grade.Blue, "allyOwned:ATM기", null)]
    [InlineData("루루", "ATM기", Grade.Blue, "allyOwned:ATM기", Verdict.Core)]
    [InlineData("유메", "책갈피", Grade.Purple, "", null)]
    [InlineData("나르디스", "커터칼", Grade.Purple, "", Verdict.Good)]
    [InlineData("나르디스", "커터칼", Grade.Purple, "owned:비타민 알약", Verdict.Core)]
    [InlineData("린", "책갈피", Grade.Purple, "", Verdict.Core)]
    [InlineData("린", "전기 코어", Grade.Purple, "", Verdict.Good)]
    [InlineData("타치바나 셰리", "쇼크 글러브", Grade.Purple, "", Verdict.Core)]
    [InlineData("코마치", "휴대용 선풍기", Grade.Blue, "", Verdict.Good)]
    [InlineData("토노 한나", "한나 인형", Grade.Purple, "map:이변 도서관", Verdict.Good)]
    [InlineData("니카이도 히로", "아드레날린", Grade.Orange, "", Verdict.Core)]
    [InlineData("니카이도 히로", "아드레날린", Grade.Orange, "ally:루루", Verdict.Avoid)]
    [InlineData("니카이도 히로", "복싱 글러브", Grade.Blue, "", Verdict.Core)]
    [InlineData("니카이도 히로", "숫돌", Grade.Purple, "", Verdict.Good)]
    [InlineData("니카이도 히로", "에어백", Grade.Purple, "", Verdict.Good)]
    [InlineData("니카이도 히로", "검과 방패 펜던트", Grade.Purple, "map:마법 학교", Verdict.Good)]
    [InlineData("니카이도 히로", "우아한 깃털", Grade.Blue, "", Verdict.Core)]
    [InlineData("니카이도 히로", "타겟 보드", Grade.Blue, "", Verdict.Core)]
    [InlineData("니카이도 히로", "샌드 쿠키", Grade.Orange, "", Verdict.Core)]
    [InlineData("니카이도 히로", "샌드 쿠키", Grade.Blue, "", Verdict.Avoid)]
    [InlineData("니카이도 히로", "에너지 소드", Grade.Blue, "", Verdict.Core)]
    [InlineData("니카이도 히로", "손전등", Grade.Purple, "owned:에너지 소드", Verdict.Avoid)]
    [InlineData("니카이도 히로", "레일건", Grade.Orange, "owned:손전등", Verdict.Avoid)]
    [InlineData("니카이도 히로", "전기 코어", Grade.Purple, "owned:레일건", Verdict.Good)]
    [InlineData("니카이도 히로", "거대 닻", Grade.Blue, "", null)]
    [InlineData("사쿠라바 에마", "비타민 알약", Grade.Purple, "", Verdict.Core)]
    [InlineData("사쿠라바 에마", "마법 비전서", Grade.Purple, "", Verdict.Core)]
    [InlineData("사쿠라바 에마", "은행 카드", Grade.Blue, "", Verdict.Core)]
    [InlineData("사쿠라바 에마", "커터칼", Grade.Purple, "owned:8면체 주사위", Verdict.Avoid)]
    [InlineData("사쿠라바 에마", "은행 카드", Grade.Blue, "owned:타겟 보드", Verdict.Avoid)]
    [InlineData("사쿠라바 에마", "맛있는 사탕", Grade.Purple, "owned:커터칼", Verdict.Core)]
    [InlineData("사쿠라바 에마", "표준 조준경", Grade.Purple, "owned:커터칼", Verdict.Good)]
    [InlineData("사쿠라바 에마", "회원 추천서", Grade.Blue, "", Verdict.Core)]
    [InlineData("사쿠라바 에마", "스마트워치", Grade.Purple, "", Verdict.Good)]
    [InlineData("사쿠라바 에마", "디저트 깃발", Grade.Orange, "map:마법 학교", Verdict.Good)]
    [InlineData("사쿠라바 에마", "검과 방패 펜던트", Grade.Purple, "map:마법 학교", null)]
    [InlineData("린", "디저트 깃발", Grade.Orange, "", Verdict.Good)]
    [InlineData("니카이도 히로", "의례검", Grade.Orange, "map:이변 도서관", null)]
    [InlineData("타치바나 셰리", "하얀 새", Grade.Orange, "map:이변 도서관", null)]
    [InlineData("토노 한나", "마법 빗자루", Grade.Orange, "map:이변 도서관", null)]
    [InlineData("사쿠라바 에마", "꽃 머리핀", Grade.Orange, "map:이변 도서관", null)]
    [InlineData("사이크스", "슈팅 스타", Grade.Orange, "map:유령 골목", Verdict.Core)]
    [InlineData("미미", "슈팅 스타", Grade.Orange, "map:유령 골목", Verdict.Good)]
    [InlineData("펭", "타겟 보드", Grade.Blue, "", Verdict.Good)]
    [InlineData("펭", "천공위성", Grade.Orange, "map:워터 타운", null)]
    [InlineData("미미", "천공위성", Grade.Orange, "map:워터 타운", Verdict.Good)]
    [InlineData("알라나", "커터칼", Grade.Purple, "owned:아드레날린;map:영혼 축제", Verdict.Avoid)]
    [InlineData("파파라", "커터칼", Grade.Purple, "owned:아드레날린;map:영혼 축제", Verdict.Core)]
    [InlineData("최고귀염뽀짝천사", "슈팅 스타", Grade.Purple, "map:마법 학교", Verdict.Avoid)]
    [InlineData("최고귀염뽀짝천사", "슈팅 스타", Grade.Orange, "map:유령 골목", Verdict.Avoid)]
    [InlineData("소우리", "완충 방패", Grade.Blue, "", Verdict.Core)]
    [InlineData("소우리", "아드레날린", Grade.Orange, "", Verdict.Avoid)]
    [InlineData("소우리", "숫돌", Grade.Purple, "", Verdict.Avoid)]
    [InlineData("소우리", "완충 방패", Grade.Blue, "owned:숫돌", Verdict.Core)]
    [InlineData("소우리", "구급 상자", Grade.Blue, "owned:숫돌", Verdict.Good)]
    [InlineData("소우리", "아드레날린", Grade.Orange, "owned:완충 방패", Verdict.Avoid)]
    [InlineData("소우리", "숫돌", Grade.Purple, "owned:아드레날린", Verdict.Avoid)]
    [InlineData("소우리", "추가 배터리", Grade.Purple, "owned:숫돌", Verdict.Core)]
    [InlineData("소우리", "복싱 글러브", Grade.Blue, "", Verdict.Core)]
    [InlineData("소우리", "우정 배지", Grade.Purple, "", Verdict.Avoid)]
    [InlineData("소우리", "워프 엔진", Grade.Blue, "", Verdict.Good)]
    [InlineData("소우리", "잉어 인형", Grade.Purple, "map:용궁 유원지", Verdict.Core)]
    [InlineData("소우리", "완벽한 나뭇가지", Grade.Orange, "map:가을 환상 숲", Verdict.Avoid)]
    [InlineData("알라나", "커터칼", Grade.Purple, "ally:소우리", Verdict.Core)]
    [InlineData("알라나", "아드레날린", Grade.Orange, "ally:소우리", Verdict.Good)]
    [InlineData("알라나", "완벽한 나뭇가지", Grade.Orange, "map:가을 환상 숲", Verdict.Core)]
    [InlineData("자스민", "완벽한 나뭇가지", Grade.Orange, "map:가을 환상 숲", Verdict.Good)]
    [InlineData("코마치", "완벽한 나뭇가지", Grade.Orange, "map:가을 환상 숲", Verdict.Avoid)]
    [InlineData("미미", "완벽한 나뭇가지", Grade.Orange, "map:가을 환상 숲", null)]
    [InlineData("미미", "채집 바구니", Grade.Blue, "map:가을 환상 숲", Verdict.Good)]
    [InlineData("루카", "요정의 날개", Grade.Purple, "map:가을 환상 숲", Verdict.Good)]
    [InlineData("알라나", "커터칼", Grade.Purple, "map:가을 환상 숲", Verdict.Good)]
    [InlineData("알라나", "커터칼", Grade.Purple, "owned:아드레날린;map:가을 환상 숲", Verdict.Avoid)]
    [InlineData("소우리", "숫돌", Grade.Purple, "owned:완충 방패", Verdict.Avoid)]
    [InlineData("링링", "완충 방패", Grade.Blue, "", Verdict.Core)]
    [InlineData("링링", "타겟 보드", Grade.Blue, "", Verdict.Core)]
    [InlineData("링링", "표준 조준경", Grade.Purple, "owned:레일건", Verdict.Core)]
    [InlineData("링링", "완충 방패", Grade.Blue, "owned:레일건", Verdict.Core)]
    [InlineData("링링", "닌자 수리검", Grade.Orange, "owned:타겟 보드", Verdict.Good)]
    [InlineData("알라나", "타겟 보드", Grade.Blue, "owned:전기 코어", Verdict.Core)]
    [InlineData("알라나", "커터칼", Grade.Purple, "owned:전기 코어", Verdict.Core)]
    [InlineData("알라나", "구급 상자", Grade.Blue, "owned:타겟 보드", Verdict.Core)]
    [InlineData("알라나", "타겟 보드", Grade.Blue, "owned:전기 코어,커터칼", Verdict.Avoid)]
    [InlineData("알라나", "전기 코어", Grade.Purple, "owned:커터칼,타겟 보드", Verdict.Avoid)]
    [InlineData("알라나", "닌자 수리검", Grade.Orange, "", Verdict.Good)]
    [InlineData("미미", "ATM기", Grade.Blue, "", Verdict.Core)]
    [InlineData("미미", "비타민 알약", Grade.Purple, "", Verdict.Core)]
    [InlineData("미미", "완충 방패", Grade.Blue, "owned:ATM기", Verdict.Core)]
    [InlineData("미미", "스타 코인 해머", Grade.Orange, "", null)]
    [InlineData("미미", "커터칼", Grade.Purple, "owned:비타민 알약", Verdict.Core)]
    [InlineData("미미", "닌자 수리검", Grade.Orange, "", Verdict.Core)]
    [InlineData("미미", "닌자 수리검", Grade.Orange, "owned:ATM기", Verdict.Avoid)]
    [InlineData("미미", "ATM기", Grade.Blue, "owned:닌자 수리검", Verdict.Avoid)]
    [InlineData("미미", "스타 코인 해머", Grade.Orange, "owned:슈팅 스타", Verdict.Good)]
    [InlineData("미미", "비타민 알약", Grade.Purple, "owned:닌자 수리검", Verdict.Core)]
    public void 상황별_판정(string hero, string chip, Grade grade, string when, Verdict? expected)
    {
        var id = Names.Chip(chip)!.Single(i => Names.ChipGrades[i] == grade);

        var advice = ChipAdvisor.Advise(Load.Rules, At(hero, when), new[] { new ChipOption(id, grade) })[0];

        Assert.Equal(expected, advice?.Verdict);
    }
}
