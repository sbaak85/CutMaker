using System.IO;
using System.Text;
using System.Windows;
using CutMaker.Core;

namespace CutMaker.App;

public partial class MainWindow
{
    internal async Task RunSubtitleSmokeAsync(string folder, Action<string>? capture)
    {
        void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Subtitle smoke check failed: " + message); }
        var report = Path.Combine(folder, "subtitle-result.txt");
        File.WriteAllText(report, "RUNNING: subtitle tracks.");
        var original = _project; var originalPath = _projectPath; var dirty = _dirty;
        var undo = _undo.ToArray(); var redo = _redo.ToArray();
        var rendered = UseRenderedPreviewForChecks; var snapping = TimelineSnapEnabled;
        var width = Width; var height = Height; var layout = CaptureLayout();
        TimelineLane Lane(string id) => FindLanes(TrackItems).Single(lane => (string)lane.Tag == id);
        SubtitleCue Cue(string id) => _project.Subtitles.Single(cue => cue.Id == id);
        try
        {
            var image = original.MediaAssets.First(asset => asset.Kind == MediaKind.Image);
            var audio = original.MediaAssets.Where(asset => asset.Kind == MediaKind.Audio).OrderByDescending(asset => asset.Duration).First();
            var length = Math.Min(8, audio.Duration);
            var fixture = CutProject.CreateEmpty("字幕驗證") with
            {
                MediaAssets = [image, audio],
                Tracks = [new("sub-video", "影片", TrackKind.Video), new("sub-audio", "音訊", TrackKind.Audio)],
                Clips = [new("sub-picture", image.Id, "sub-video", 0, 0, 8), new("sub-sound", audio.Id, "sub-audio", 0, 0, length)]
            };
            var path = Path.Combine(folder, "subtitles.cutmaker");
            LoadSmokeProject(fixture, path);
            UseRenderedPreviewForChecks = false;
            SetTimelineSnapping(false);
            Width = 1440; Height = 920; ApplyLayout(new()); UpdateLayout();
            TimelineZoom.Value = 90; TimelinePixelsPerSecond = 90; TimelineOffsetSeconds = 0;
            InvalidatePreview();

            var trackId = AddTrack(TrackKind.Subtitle);
            UpdateLayout();
            Require(_project.Tracks[0].Id == trackId && _project.Tracks[0].Kind == TrackKind.Subtitle && IsSubtitleLane(Lane(trackId)),
                "A new subtitle track is added at the top.");
            var row = TrackItems.Items.Cast<TimelineTrackRow>().Single(item => item.Id == trackId);
            Require(row.Symbol == "T" && !row.IsAudio && row.TrackDetail.StartsWith("字幕"), "The row is labeled as a subtitle track.");

            var undoBefore = _undo.Count;
            var cueId = AddSubtitleAt(null, 1);
            Require(cueId is not null && Cue(cueId).Start == 1 && Cue(cueId).Duration == DefaultSubtitleLength && SelectedSubtitleId == cueId &&
                SubtitleInspector.Visibility == Visibility.Visible && _undo.Count == undoBefore + 1, "Adding a subtitle selects it in the inspector as one edit.");
            Require(Lane(trackId).Clips!.Single() is { IsText: true } view && view.Id == cueId, "The cue is drawn on its lane.");
            Require(AddSubtitleAt(trackId, 2) is null && _project.Subtitles.Count == 1, "An occupied spot is rejected.");

            SubtitleTextBox.Text = "第一句字幕\n第二行 Subtitle";
            SubtitleSizeBox.Text = "8";
            Require(ApplySubtitleInspector() && Cue(cueId!).Text == "第一句字幕\n第二行 Subtitle" && Math.Abs(Cue(cueId!).Size - .08) < 1e-9,
                "Inspector edits update text and size.");

            // Pointer move and trim on the lane.
            var lane = Lane(trackId);
            var cue = Cue(cueId!);
            var middle = new Point((cue.Start + cue.Duration / 2) * TimelinePixelsPerSecond, 40);
            BeginCueDrag(lane, cue, middle, captureMouse: false);
            Require(UpdateCueDrag(lane, middle with { X = middle.X + TimelinePixelsPerSecond }) is { } movedCandidate && Math.Abs(movedCandidate.Start - 2) < 1e-6,
                "Dragging the middle moves the cue.");
            CueDragEnd(commit: true);
            Require(Math.Abs(Cue(cueId!).Start - 2) < 1e-6 && SelectedSubtitleId == cueId, "Releasing commits the move.");
            cue = Cue(cueId!);
            var right = new Point(cue.End * TimelinePixelsPerSecond - 1, 40);
            BeginCueDrag(lane, cue, right, captureMouse: false);
            UpdateCueDrag(lane, right with { X = right.X - TimelinePixelsPerSecond });
            CueDragEnd(commit: true);
            Require(Math.Abs(Cue(cueId!).End - 4) < 1e-6 && Cue(cueId!).Start == 2, "Dragging the end trims the cue.");

            // Live preview draws the subtitle over the picture; text edits keep sound playing.
            SeekPreview(3);
            Require(PreviewLiveView.Visibility == Visibility.Visible && PreviewLiveView.Subtitles.Count == 1 && PreviewLiveView.Subtitles[0].Id == cueId,
                "The live preview shows the subtitle at the playhead.");
            capture?.Invoke("workspace-subtitles.png");
            SeekPreview(5);
            Require(PreviewLiveView.Subtitles.Count == 0, "The subtitle is hidden outside its time span.");
            SeekPreview(2.2);
            await PreparePreviewAsync();
            StartPreviewPlayback();
            var device = _audioDevice;
            SelectSubtitle(cueId);
            SubtitleTextBox.Text = "播放中修改";
            Require(ApplySubtitleInspector() && _previewPlaying && device is not null && ReferenceEquals(device, _audioDevice),
                "Editing subtitle text during live playback keeps the sound playing.");
            await Task.Delay(150);
            Require(PreviewLiveView.Subtitles.SingleOrDefault()?.Text == "播放中修改", "The playing picture shows the edited text.");
            PausePreview();

            Require(ToggleTrackOutput(trackId, audio: false) && !_project.Tracks.Single(track => track.Id == trackId).ShowsSubtitles, "The track menu can hide subtitles.");
            SeekPreview(3);
            Require(PreviewLiveView.Subtitles.Count == 0, "A disabled subtitle track is not drawn.");
            UndoEdit();

            // Files: SRT import, Big5 LRC import, SRT export.
            var srt = Path.Combine(folder, "歌詞 字幕.srt");
            File.WriteAllText(srt, "1\n00:00:00,500 --> 00:00:01,500\n開場\n\n2\n00:00:05,000 --> 00:00:06,000\n副歌\n", new UTF8Encoding(true));
            var srtTrack = ImportSubtitleFile(srt);
            Require(srtTrack is not null && _project.Tracks[0].Id == srtTrack && _project.Subtitles.Count(item => item.TrackId == srtTrack) == 2,
                "SRT import creates a new top subtitle track with every cue.");
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var lrc = Path.Combine(folder, "big5.lrc");
            File.WriteAllBytes(lrc, Encoding.GetEncoding(950).GetBytes("[00:01.00]繁體歌詞\n[00:03.00]第二句\n"));
            var lrcTrack = ImportSubtitleFile(lrc);
            Require(lrcTrack is not null && _project.Subtitles.Where(item => item.TrackId == lrcTrack).Select(item => item.Text).SequenceEqual(["繁體歌詞", "第二句"]),
                "LRC lyrics in Big5 import with correct characters.");
            var exported = Path.Combine(folder, "exported.srt");
            WriteSubtitleFile(exported, _project.Subtitles.Where(item => item.TrackId == srtTrack));
            Require(SubtitleEditor.ParseSrt(File.ReadAllText(exported)).Select(item => item.Text).SequenceEqual(["開場", "副歌"]), "SRT export reads back.");

            ProjectStore.Save(path, _project);
            Require(ProjectStore.Load(path).Subtitles.Count == _project.Subtitles.Count, "Subtitles survive save and reopen.");

            SelectSubtitle(cueId);
            var count = _project.Subtitles.Count;
            Require(DeleteSelectedSubtitle() && _project.Subtitles.Count == count - 1 && SelectedSubtitleId is null, "Delete removes the selected subtitle.");
            UndoEdit();
            Require(_project.Subtitles.Count == count, "Undo restores the deleted subtitle.");
            _selectedTrackId = srtTrack;
            DeleteTrack_Click(this, new RoutedEventArgs());
            Require(_project.Tracks.All(track => track.Id != srtTrack) && _project.Subtitles.All(item => item.TrackId != srtTrack), "Deleting a track removes its subtitles.");
            ProjectValidator.Validate(_project);

            File.WriteAllText(report,
                "PASS: subtitle track added at top; add at playhead with selection and one undo step; occupied spot rejected; inspector text/size; " +
                "pointer move and end trim; live preview overlay inside/outside the cue; text edits during playback keep the audio device; track hide; " +
                "SRT import, Big5 LRC import, SRT export; save/reopen; delete with Undo; deleting a track removes its subtitles.\n");
        }
        finally
        {
            CueDragEnd(commit: false);
            PausePreview();
            UseRenderedPreviewForChecks = rendered;
            SetTimelineSnapping(snapping);
            SelectedSubtitleId = null;
            LoadSmokeProject(original, originalPath ?? Path.Combine(folder, "before-subtitles.cutmaker"));
            _projectPath = originalPath; _dirty = dirty;
            _undo.Clear(); _undo.AddRange(undo); _redo.Clear(); _redo.AddRange(redo);
            Width = width; Height = height; ApplyLayout(layout);
            InvalidatePreview();
            RefreshProject(); RefreshHistoryButtons(); UpdateLayout();
        }
    }
}
