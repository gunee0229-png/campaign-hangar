using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace CampaignHangar
{
    internal static class CampaignPresentation
    {
        internal static bool Dedicated(Campaign item)
        { return item != null && (item.kind == "dedicated" || item.kind == "external" || item.slot == "external"); }

        static string Clean(string value)
        { return String.IsNullOrWhiteSpace(value) ? null : value.Trim(); }

        static bool HangarName(string value)
        {
            string key = Regex.Replace(value ?? "", @"\s+", "").ToLowerInvariant();
            return new[] { "커캠격납고", "campaignhangar", "gunee0229-png", "namgunhie" }.Contains(key);
        }
        static string GenreValue(string value)
        {
            value = Clean(value);
            if (value == null || value.Length > 80) return null;
            if (new[] { "dedicated", "external", "전용", "전용캠페인", "한글번역", "translated" }
                .Contains(Regex.Replace(value, @"\s+", "").ToLowerInvariant())) return null;
            return value;
        }
        internal static string Genre(Campaign item)
        {
            if (item == null) return "장르 미등록";
            var supplied = new[] { item.genre }.Concat(item.genres ?? new string[0])
                .Select(GenreValue).Where(x => x != null).Distinct().Take(3).ToArray();
            if (supplied.Length != 0) return String.Join(" · ", supplied);
            string text = (item.summary ?? "") + " " + (item.detail ?? "");
            var genres = new List<string>();
            if ((item.categories ?? new string[0]).Contains("roguelike") ||
                text.Contains("로그라이크") || text.Contains("로그라이트")) genres.Add("로그라이크");
            if (text.Contains("퍼즐")) genres.Add("퍼즐");
            if (text.Contains("액션")) genres.Add("액션");
            if (Regex.IsMatch(text, @"\bRPG\b", RegexOptions.IgnoreCase) || text.Contains("디아블로풍"))
                genres.Add("RPG");
            if (text.Contains("종족 교체") || text.Contains("원하는 종족") ||
                Regex.IsMatch(text, @"(테란|저그|프로토스) 대신 (테란|저그|프로토스)") ||
                Regex.IsMatch(text, @"(테란|저그) 병력으로 (군단의 심장|공허의 유산)") ||
                (text.Contains("노바 비밀 작전을") &&
                 (text.Contains("저그 중심") || text.Contains("프로토스 병력")))) genres.Add("종족 전환");
            if (text.Contains("리메이크") || text.Contains("리마스터") || text.Contains("재구성한") ||
                (text.Contains("커스텀 캠페인을") && text.Contains("다시 즐기는")))
                genres.Add("리메이크");
            if (text.Contains("영웅 한 명을 조종")) genres.Add("영웅 전투");
            if (genres.Count == 0 && (text.Contains("이야기") || text.Contains("스토리")))
                genres.Add("스토리 캠페인");
            // These existing public descriptions explicitly identify their
            // campaigns/episodes but omit a dedicated genre field.
            if (genres.Count == 0 && new[] { "dark-story-ko", "odyssey-ko",
                "shadow-of-the-brood-ko", "perfect-soldiers-ko", "annihilation" }.Contains(item.id))
                genres.Add("스토리 캠페인");
            return genres.Count == 0 ? "장르 미등록" : String.Join(" · ", genres.Distinct().Take(3));
        }
        internal static Campaign Display(Campaign stored, IEnumerable<Campaign> catalogue)
        {
            if (stored == null || !Dedicated(stored)) return stored;
            var candidates = (catalogue ?? new Campaign[0]).Where(x => Dedicated(x) &&
                (String.Equals(x.id, stored.id, StringComparison.OrdinalIgnoreCase) ||
                 String.Equals(x.name, stored.name, StringComparison.OrdinalIgnoreCase) ||
                 (x.aliases ?? new string[0]).Any(a => String.Equals(a, stored.name, StringComparison.OrdinalIgnoreCase))))
                .Take(2).ToArray();
            Campaign site = candidates.Length == 1 ? candidates[0] : null;
            Campaign meta = site ?? stored;
            var result = Data.Json.Deserialize<Campaign>(Data.Json.Serialize(stored));
            result.genre = Genre(meta);
            result.genres = null;
            string creator = Clean(meta.originalAuthor) ?? Clean(stored.originalAuthor) ??
                Clean(meta.sourceAuthor) ?? Clean(stored.sourceAuthor);
            string translated = Clean(meta.translator) ?? Clean(stored.translator);
            bool ourTranslation = HangarName(creator) || HangarName(translated) ||
                (translated == null && SiteAuthorSource.HasContract(meta));
            if ((meta.creditLabel ?? "").Contains("번역") && Clean(meta.originalAuthor) == null)
            {
                if (translated == null) translated = creator;
                creator = Clean(stored.originalAuthor);
            }
            if (HangarName(creator)) creator = null;
            // Legacy catalogue omissions; future catalogue originalAuthor wins.
            if (creator == null && meta.id == "mass-allies") creator = "Mass Recall 제작팀";
            // Exact already-verified private imports, without modifying their receipts.
            result.sourceAuthor = creator;
            result.originalAuthor = creator;
            result.translator = ourTranslation ? "커캠격납고" : translated;
            return result;
        }
    }
}

