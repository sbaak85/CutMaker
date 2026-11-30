using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CutMaker.Core;

/// <summary>Non-destructive subtitle edits. Every method returns a new project with a new subtitle list.</summary>
public static partial class SubtitleEditor
{
    public static CutProject Add(CutProject project, SubtitleCue cue) => Replace(project, cue, adding: true);

    public static CutProject Replace(CutProject project, SubtitleCue cue) => Replace(project, cue, adding: false);

    private static CutProject Replace(CutProject project, SubtitleCue cue, bool adding)
    {
        ProjectValidator.ValidateSubtitle(cue);
        var track = project.Tracks.FirstOrDefault(item => item.Id == cue.TrackId);
        ProjectValidator.Require(track is { Kind: TrackKind.Subtitle }, "請選擇字幕軌。");
        ProjectValidator.Require(!track!.Locked, "字幕軌已鎖定，請先解除鎖定。");
        var existing = project.Subtitles.FirstOrDefault(item => item.Id == cue.Id);
        ProjectValidator.Require(adding ? existing is null && project.Clips.All(clip => clip.Id != cue.Id) : existing is not null,
            adding ? "字幕 ID 重複。" : "找不到要編輯的字幕。");
        if (existing is not null)
            ProjectValidator.Require(!project.Tracks.First(item => item.Id == existing.TrackId).Locked, "字幕軌已鎖定，請先解除鎖定。");
        ProjectValidator.Require(!Overlaps(project, cue), "這個位置會與同軌的其他字幕重疊。");
        var list = project.Subtitles.Where(item => item.Id != cue.Id).Append(cue).OrderBy(item => item.Start).ToList();
        return project with { Subtitles = list };
    }

    public static bool Overlaps(CutProject project, SubtitleCue cue) => project.Subtitles.Any(item => item.Id != cue.Id &&
        item.TrackId == cue.TrackId && cue.Start < item.End - ProjectValidator.TimeTolerance && cue.End > item.Start + ProjectValidator.TimeTolerance);

    public static CutProject Delete(CutProject project, IEnumerable<string> ids)
    {
        var set = ids.ToHashSet(StringComparer.Ordinal);
        foreach (var cue in project.Subtitles.Where(cue => set.Contains(cue.Id)))
            ProjectValidator.Require(!project.Tracks.First(track => track.Id == cue.TrackId).Locked, "字幕軌已鎖定，請先解除鎖定。");
        return project with { Subtitles = project.Subtitles.Where(cue => !set.Contains(cue.Id)).ToList() };
    }

    /// <summary>The longest cue that fits at a time on a track, up to the preferred length; null when the spot is occupied.</summary>
    public static double? FreeLength(CutProject project, string trackId, double start, double preferred)
    {
        if (project.Subtitles.Any(cue => cue.TrackId == trackId && cue.Start <= start + ProjectValidator.TimeTolerance && cue.End > start + ProjectValidator.TimeTolerance))
            return null;
        var next = project.Subtitles.Where(cue => cue.TrackId == trackId && cue.Start > start).Select(cue => cue.Start).DefaultIfEmpty(double.MaxValue).Min();
        var length = Math.Min(preferred, next - start);
        return length > .05 ? length : null;
    }

    // ---------- SRT ----------

    [GeneratedRegex(@"^\s*(\d+):(\d{1,2}):(\d{1,2})[,.](\d{1,3})\s*-->\s*(\d+):(\d{1,2}):(\d{1,2})[,.](\d{1,3})")]
    private static partial Regex SrtTiming();

    /// <summary>Parses SubRip text. Formatting tags are removed; overlapping cues are trimmed to stay on one track.</summary>
    public static List<(double Start, double End, string Text)> ParseSrt(string content)
    {
        var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').TrimStart('﻿').Split('\n');
        var result = new List<(double, double, string)>();
        for (var index = 0; index < lines.Length; index++)
        {
            var match = SrtTiming().Match(lines[index]);
            if (!match.Success) continue;
            double Time(int group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture) * 3600 +
                int.Parse(match.Groups[group + 1].Value, CultureInfo.InvariantCulture) * 60 +
                int.Parse(match.Groups[group + 2].Value, CultureInfo.InvariantCulture) +
                int.Parse(match.Groups[group + 3].Value.PadRight(3, '0'), CultureInfo.InvariantCulture) / 1000.0;
            var text = new List<string>();
            while (index + 1 < lines.Length && lines[index + 1].Trim().Length > 0) text.Add(StripTags(lines[++index]).Trim());
            var value = string.Join("\n", text.Where(line => line.Length > 0));
            if (value.Length > 0 && Time(5) > Time(1)) result.Add((Time(1), Time(5), value));
        }
        return Normalize(result);
    }

    [GeneratedRegex(@"\[(\d+):(\d{1,2}(?:[.:]\d{1,3})?)\]")]
    private static partial Regex LrcStamp();

    /// <summary>Parses LRC lyrics: each line lasts until the next stamp (the last one for <paramref name="lastLength"/> seconds).</summary>
    public static List<(double Start, double End, string Text)> ParseLrc(string content, double lastLength = 4)
    {
        var stamps = new List<(double Time, string Text)>();
        foreach (var raw in content.Replace("\r\n", "\n").TrimStart('﻿').Split('\n'))
        {
            var matches = LrcStamp().Matches(raw);
            if (matches.Count == 0) continue;
            var text = StripTags(raw[(matches[^1].Index + matches[^1].Length)..]).Trim();
            foreach (Match match in matches)
            {
                var seconds = match.Groups[2].Value.Replace(':', '.');
                stamps.Add((int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * 60 +
                    double.Parse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture), text));
            }
        }
        stamps.Sort((a, b) => a.Time.CompareTo(b.Time));
        var result = new List<(double, double, string)>();
        for (var index = 0; index < stamps.Count; index++)
        {
            // An empty lyric line marks the end of the previous line.
            if (stamps[index].Text.Length == 0) continue;
            var end = index + 1 < stamps.Count ? stamps[index + 1].Time : stamps[index].Time + lastLength;
            if (end > stamps[index].Time) result.Add((stamps[index].Time, end, stamps[index].Text));
        }
        return Normalize(result);
    }

    private static List<(double Start, double End, string Text)> Normalize(List<(double Start, double End, string Text)> cues)
    {
        cues.Sort((a, b) => a.Start.CompareTo(b.Start));
        var result = new List<(double, double, string)>();
        for (var index = 0; index < cues.Count; index++)
        {
            var (start, end, text) = cues[index];
            if (index + 1 < cues.Count) end = Math.Min(end, cues[index + 1].Start);
            if (end - start > .01) result.Add((start, end, text.Length > 2000 ? text[..2000] : text));
        }
        return result;
    }

    [GeneratedRegex(@"<[^>]{1,40}>|\{\\[^}]{0,80}\}")]
    private static partial Regex Tags();
    private static string StripTags(string text) => Tags().Replace(text, "");

    public static string WriteSrt(IEnumerable<SubtitleCue> cues)
    {
        var builder = new StringBuilder();
        var number = 1;
        foreach (var cue in cues.OrderBy(cue => cue.Start))
        {
            builder.Append(number++).Append("\r\n")
                .Append(SrtTime(cue.Start)).Append(" --> ").Append(SrtTime(cue.End)).Append("\r\n")
                .Append(cue.Text.Replace("\r\n", "\n").Replace("\n", "\r\n")).Append("\r\n\r\n");
        }
        return builder.ToString();
    }

    private static string SrtTime(double seconds)
    {
        var milliseconds = (long)Math.Round(Math.Max(0, seconds) * 1000, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture,
            $"{milliseconds / 3_600_000:00}:{milliseconds / 60_000 % 60:00}:{milliseconds / 1000 % 60:00},{milliseconds % 1000:000}");
    }
}
