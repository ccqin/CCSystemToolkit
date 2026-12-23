using AiImageTool.Core;

namespace AiImageTool.Ui;

/// <summary>历史墙的一行：普通作品一项，双模型结果按 Pair 合并成一项。</summary>
public sealed record GalleryRow(string Key, Work Primary, Work? Partner)
{
    public bool IsComparison => Partner is not null;
    public string Label => IsComparison ? $"{Primary.Created:MM-dd HH:mm} · 双模型对比" : Primary.Label;
    public string Models => IsComparison ? $"{Primary.Options.Model} / {Partner!.Options.Model}" : Primary.Options.Model;

    public static GalleryRow[] Build(IEnumerable<Work> works)
    {
        var rows = new List<GalleryRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = works.OrderByDescending(w => w.Created).ToArray();
        foreach (var work in list)
        {
            var key = work.Pair ?? work.Id;
            if (!seen.Add(key)) continue;
            var partner = work.Pair is null
                ? null
                : list.FirstOrDefault(other => other.Id != work.Id && other.Pair == work.Pair && other.Options.Model != work.Options.Model);
            rows.Add(new GalleryRow(key, work, partner));
            if (partner is not null) seen.Add(partner.Pair!);
        }
        return rows.ToArray();
    }
}
