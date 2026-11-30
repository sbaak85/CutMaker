using System.IO;
using System.Text;
using CutMaker.Core;

namespace CutMaker.App;

public static partial class MediaRenderService
{
    private static readonly string[] SubtitleFontCandidates = ["msjh.ttc", "msyh.ttc", "mingliu.ttc", "simsun.ttc", "arial.ttf", "segoeui.ttf"];

    /// <summary>A CJK-capable Windows font; the live preview uses the same family by name.</summary>
    internal static string? SubtitleFont()
    {
        var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        return SubtitleFontCandidates.Select(name => Path.Combine(fonts, name)).FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Burns visible subtitle cues into the picture. Text is written to UTF-8 files so any
    /// character survives; file names are escaped for both filter option and graph levels.
    /// Upper subtitle tracks are drawn last, so they appear in front.
    /// </summary>
    private static string SubtitleFilters(CutProject project, double rangeStart, double rangeEnd, int height, string filePrefix, List<string> files)
    {
        var tracks = project.Tracks.Select((track, index) => (track, index)).Where(item => item.track.ShowsSubtitles)
            .ToDictionary(item => item.track.Id, item => item.index);
        var cues = project.Subtitles.Where(cue => tracks.ContainsKey(cue.TrackId) && cue.Start < rangeEnd && cue.End > rangeStart)
            .OrderByDescending(cue => tracks[cue.TrackId]).ThenBy(cue => cue.Start).ToArray();
        if (cues.Length == 0) return "";
        var font = SubtitleFont() ?? throw new FileNotFoundException("找不到可顯示中文的字型（例如微軟正黑體），無法加入字幕。");
        var filters = new List<string>();
        foreach (var cue in cues)
        {
            var file = $"{filePrefix}.subtitle{files.Count}.txt";
            File.WriteAllText(file, cue.Text.Replace("\r\n", "\n").Replace('\r', '\n'), new UTF8Encoding(false));
            files.Add(file);
            var size = Math.Max(8, (int)Math.Round(height * cue.Size));
            var border = Math.Max(1, (int)Math.Round(size / 14.0));
            var margin = (int)Math.Round(height * .06);
            var y = cue.Position switch
            {
                SubtitlePosition.Top => $"{margin}",
                SubtitlePosition.Middle => "(h-text_h)/2",
                _ => $"h-text_h-{margin}"
            };
            var start = Math.Max(0, cue.Start - rangeStart);
            var end = Math.Min(rangeEnd, cue.End) - rangeStart;
            filters.Add($"drawtext=fontfile={FilterValue(font)}:textfile={FilterValue(file)}:expansion=none:fontsize={size}:fontcolor=white:" +
                $"borderw={border}:bordercolor=black@0.85:line_spacing={(int)Math.Round(size * .2)}:text_align=C:x=(w-text_w)/2:y={y}:" +
                $"enable='gte(t,{N(start)})*lt(t,{N(end)})'");
        }
        return string.Join(",", filters);
    }

    /// <summary>Escapes a value for an FFmpeg filter option inside a filtergraph (two escaping levels).</summary>
    internal static string FilterValue(string value)
    {
        static string Escape(string text, string special)
        {
            var builder = new StringBuilder(text.Length + 8);
            foreach (var character in text)
            {
                if (special.Contains(character)) builder.Append('\\');
                builder.Append(character);
            }
            return builder.ToString();
        }
        return Escape(Escape(value.Replace('\\', '/'), "\\':"), "\\'[],;");
    }
}
