using System.Text.Json;
using CutMaker.Core;

internal static class SubtitleChecks
{
    internal static void Run()
    {
        void Check(bool ok, string message) { if (!ok) throw new Exception("Subtitle: " + message); }
        void Rejects(Action action, string message)
        {
            try { action(); } catch (ProjectValidationException) { return; }
            throw new Exception("Subtitle: accepted " + message);
        }

        var srt = "﻿1\r\n00:00:01,000 --> 00:00:03,500\r\n<i>第一句</i>\r\n第二行\r\n\r\n2\r\n00:00:03,000 --> 00:00:05,250\r\n{\\an8}重疊的下一句\r\n\r\n" +
            "3\r\n00:01:02.5 --> 00:01:04,000\r\nThird\r\n\r\n4\r\n00:00:09,000 --> 00:00:08,000\r\n倒退時間\r\n";
        var parsed = SubtitleEditor.ParseSrt(srt);
        Check(parsed.Count == 3, "SRT keeps valid cues and drops reversed times");
        Check(parsed[0] == (1, 3, "第一句\n第二行"), "SRT strips tags, keeps lines and trims overlap to the next cue");
        Check(parsed[1].Text == "重疊的下一句" && Math.Abs(parsed[1].End - 5.25) < 1e-9, "SRT strips ASS override tags");
        Check(Math.Abs(parsed[2].Start - 62.5) < 1e-9 && parsed[2].End == 64, "SRT accepts dot milliseconds and minutes");

        var lrc = "[ti:歌名]\n[00:01.00]第一句歌詞\n[00:04.50][00:20.00]重複的副歌\n[00:08.00]\n[00:10.250]下一句";
        var lyrics = SubtitleEditor.ParseLrc(lrc, lastLength: 3);
        Check(lyrics.Count == 4, "LRC expands repeated stamps and skips blank end markers");
        Check(lyrics[0] == (1, 4.5, "第一句歌詞") && lyrics[1] == (4.5, 8, "重複的副歌"), "LRC lines last until the next stamp");
        Check(lyrics[2] == (10.25, 20, "下一句") && lyrics[3] == (20, 23, "重複的副歌"), "LRC sorts stamps and gives the last line a fixed length");

        var project = new CutProject
        {
            MediaAssets = [new("a", "song.mp3", MediaKind.Audio, 30)],
            Tracks = [new("s", "字幕", TrackKind.Subtitle), new("a", "Audio", TrackKind.Audio), new("v", "Video", TrackKind.Video)],
            Clips = [new("clip", "a", "a", 0, 0, 30)]
        };
        var first = new SubtitleCue("c1", "s", 1, 2, "你好\n世界");
        project = SubtitleEditor.Add(project, first);
        project = SubtitleEditor.Add(project, new SubtitleCue("c2", "s", 3, 1, "下一句", .08, SubtitlePosition.Top));
        ProjectValidator.Validate(project);
        Rejects(() => SubtitleEditor.Add(project, new SubtitleCue("c3", "s", 2.5, 1, "重疊")), "an overlapping cue");
        Rejects(() => SubtitleEditor.Add(project, new SubtitleCue("c3", "v", 5, 1, "影片軌")), "a cue on a video track");
        Rejects(() => SubtitleEditor.Add(project, new SubtitleCue("c3", "s", 5, 1, "  ")), "blank text");
        Rejects(() => SubtitleEditor.Add(project, new SubtitleCue("c3", "s", 5, 1, "大", .5)), "an oversized subtitle");
        Rejects(() => SubtitleEditor.Add(project, new SubtitleCue("clip", "s", 5, 1, "ID")), "an ID used by a clip");
        Rejects(() => ProjectValidator.Validate(project with { Clips = [.. project.Clips, new("bad", "a", "s", 0, 0, 1)] }), "a clip on a subtitle track");
        Rejects(() => ProjectValidator.Validate(project with { Subtitles = null! }), "a null subtitle list");
        Check(SubtitleEditor.FreeLength(project, "s", 1.5, 3) is null && SubtitleEditor.FreeLength(project, "s", .2, 3) is { } gap && Math.Abs(gap - .8) < 1e-9 &&
            SubtitleEditor.FreeLength(project, "s", 4, 3) == 3, "free length stops at the next cue and rejects occupied spots");

        var moved = SubtitleEditor.Replace(project, first with { Start = 10 });
        Check(moved.Subtitles.Single(cue => cue.Id == "c1").Start == 10 && project.Subtitles.Single(cue => cue.Id == "c1").Start == 1,
            "replace returns a new list and leaves the old project (undo snapshot) unchanged");
        var locked = project with { Tracks = project.Tracks.Select(track => track.Id == "s" ? track with { Locked = true } : track).ToList() };
        Rejects(() => SubtitleEditor.Replace(locked, first with { Text = "鎖" }), "an edit on a locked track");
        Rejects(() => SubtitleEditor.Delete(locked, ["c1"]), "a delete on a locked track");
        Check(SubtitleEditor.Delete(project, ["c1"]).Subtitles.Select(cue => cue.Id).SequenceEqual(["c2"]), "delete removes only the chosen cue");

        var written = SubtitleEditor.WriteSrt(project.Subtitles);
        Check(written.StartsWith("1\r\n00:00:01,000 --> 00:00:03,000\r\n你好\r\n世界\r\n\r\n2\r\n00:00:03,000 --> 00:00:04,000\r\n", StringComparison.Ordinal),
            "SRT export uses numbered blocks, comma milliseconds and CRLF");
        var reread = SubtitleEditor.ParseSrt(written);
        Check(reread.Count == 2 && reread[0] == (1, 3, "你好\n世界"), "exported SRT reads back unchanged");

        var path = Path.Combine(Path.GetTempPath(), "cutmaker-subtitle-check-" + Guid.NewGuid().ToString("N") + ".cutmaker");
        try
        {
            ProjectStore.Save(path, project);
            var loaded = ProjectStore.Load(path);
            Check(loaded.Subtitles.SequenceEqual(project.Subtitles) && loaded.Tracks[0].Kind == TrackKind.Subtitle, "subtitles and subtitle tracks survive save/load");
            var json = File.ReadAllText(path);
            Check(json.Contains("\"subtitle\"") && json.Contains("\"top\""), "enums are stored as readable names");
            var legacy = JsonSerializer.Serialize(new { schemaVersion = 1, title = "old", video = new { width = 1920, height = 1080, fps = 30 },
                mediaAssets = Array.Empty<object>(), tracks = Array.Empty<object>(), clips = Array.Empty<object>() });
            File.WriteAllText(path, legacy);
            Check(ProjectStore.Load(path).Subtitles.Count == 0, "projects saved before subtitles load with an empty list");
        }
        finally { File.Delete(path); }
    }
}
