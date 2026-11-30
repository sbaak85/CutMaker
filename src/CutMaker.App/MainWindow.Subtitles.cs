using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CutMaker.Core;
using Microsoft.Win32;

namespace CutMaker.App;

/// <summary>Subtitle tracks: selection, pointer move/trim, inspector edits and SRT/LRC files.</summary>
public partial class MainWindow
{
    public static readonly DependencyProperty SelectedSubtitleIdProperty = DependencyProperty.Register(
        nameof(SelectedSubtitleId), typeof(string), typeof(MainWindow), new PropertyMetadata(null));
    public string? SelectedSubtitleId { get => (string?)GetValue(SelectedSubtitleIdProperty); set => SetValue(SelectedSubtitleIdProperty, value); }

    internal const double DefaultSubtitleLength = 3;
    private static readonly string[] SubtitlePositionNames = ["下方", "中央", "上方"];
    private SubtitleCue? _cueOriginal;
    private SubtitleCue? _cueCandidate;
    private TimelineLane? _cueLane;
    private PointerEdit _cueMode;
    private Point _cueOrigin;
    private double _cueDownTime;
    private bool _cueMoved;

    private SubtitleCue? SelectedCue => _project.Subtitles.FirstOrDefault(cue => cue.Id == SelectedSubtitleId);
    private bool IsSubtitleLane(TimelineLane lane) => _project.Tracks.FirstOrDefault(track => track.Id == (string)lane.Tag)?.Kind == TrackKind.Subtitle;

    private TimelineClipView[] SubtitleViews(string trackId) => _project.Subtitles.Where(cue => cue.TrackId == trackId)
        .Select(cue => new TimelineClipView(cue.Id, "T  " + cue.Text.Replace("\r\n", " ／ ").Replace("\n", " ／ "), MediaKind.Image, cue.Start, cue.Duration, IsText: true)).OrderBy(view => view.Start).ToArray();

    internal void SelectSubtitle(string? id)
    {
        if (id is not null) SetClipSelection([]);
        SelectedSubtitleId = id;
        if (SelectedCue is { } cue) _selectedTrackId = cue.TrackId;
        RemoveClipButton.IsEnabled = SelectedTimelineClipId is not null;
        RefreshSelectionInspector();
    }

    private void RefreshSubtitleInspector()
    {
        if (SelectedSubtitleId is not null && SelectedCue is null) SelectedSubtitleId = null;
        var cue = SelectedCue;
        SubtitleInspector.Visibility = cue is null ? Visibility.Collapsed : Visibility.Visible;
        if (SubtitlePositionBox.Items.Count == 0) SubtitlePositionBox.ItemsSource = SubtitlePositionNames;
        if (cue is null) return;
        ClipNameText.Text = "字幕 · " + _project.Tracks.First(track => track.Id == cue.TrackId).Name;
        if (!SubtitleTextBox.IsKeyboardFocusWithin) SubtitleTextBox.Text = cue.Text;
        SubtitleStartBox.Text = cue.Start.ToString("0.###", CultureInfo.InvariantCulture);
        SubtitleDurationBox.Text = cue.Duration.ToString("0.###", CultureInfo.InvariantCulture);
        SubtitleSizeBox.Text = (cue.Size * 100).ToString("0.#", CultureInfo.InvariantCulture);
        SubtitlePositionBox.SelectedIndex = (int)cue.Position;
    }

    private bool CommitSubtitles(Func<CutProject> operation, string message)
    {
        try
        {
            var candidate = operation();
            ProjectValidator.Validate(candidate);
            RecordUndo(); _project = candidate;
            FinishEdit(message);
            return true;
        }
        catch (ProjectValidationException error) { StatusText.Text = error.Message; return false; }
    }

    private void AddSubtitle_Click(object sender, RoutedEventArgs e) => AddSubtitleAt(null, PlayheadSeconds);

    /// <summary>Adds a cue at a time; without a subtitle track one is created in the same undo step.</summary>
    internal string? AddSubtitleAt(string? trackId, double time, string text = "字幕")
    {
        var start = TimelinePlacement.RoundToFrame(Math.Max(0, time), _project.Video.Fps);
        var tracks = _project.Tracks.Where(track => track.Kind == TrackKind.Subtitle).ToList();
        var track = tracks.FirstOrDefault(item => item.Id == trackId) ?? tracks.FirstOrDefault(item => item.Id == _selectedTrackId)
            ?? tracks.FirstOrDefault(item => !item.Locked && SubtitleEditor.FreeLength(_project, item.Id, start, DefaultSubtitleLength) is not null);
        var project = _project;
        if (track is null)
        {
            track = new Track(Guid.NewGuid().ToString("N"), $"字幕 {tracks.Count + 1}", TrackKind.Subtitle);
            project = project with { Tracks = [track, .. project.Tracks] };
        }
        if (track.Locked) { StatusText.Text = "字幕軌已鎖定，請先解除鎖定。"; return null; }
        if (SubtitleEditor.FreeLength(project, track.Id, start, DefaultSubtitleLength) is not { } length)
        { StatusText.Text = "這個位置已有字幕；請移動播放頭到空白處，或改用其他字幕軌。"; return null; }
        var cue = new SubtitleCue(Guid.NewGuid().ToString("N"), track.Id, start, length, text);
        if (!CommitSubtitles(() => SubtitleEditor.Add(project, cue), "已加入字幕 · 在右側輸入文字後按「套用字幕」")) return null;
        SelectSubtitle(cue.Id); RefreshTimeline();
        Dispatcher.BeginInvoke(() => { SubtitleTextBox.Focus(); SubtitleTextBox.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
        return cue.Id;
    }

    private void ApplySubtitle_Click(object sender, RoutedEventArgs e) => ApplySubtitleInspector();
    private void SubtitleTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { ApplySubtitleInspector(); e.Handled = true; }
    }

    internal bool ApplySubtitleInspector()
    {
        if (SelectedCue is not { } cue) return false;
        if (!double.TryParse(SubtitleStartBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var start) ||
            !double.TryParse(SubtitleDurationBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) ||
            !double.TryParse(SubtitleSizeBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var size))
        { StatusText.Text = "請輸入有效的起點、長度與大小數字。"; return false; }
        var position = (SubtitlePosition)Math.Max(0, SubtitlePositionBox.SelectedIndex);
        var replacement = cue with { Text = SubtitleTextBox.Text.Replace("\r\n", "\n").Trim('\n', ' '), Start = start, Duration = duration, Size = size / 100, Position = position };
        var styleAll = SubtitleStyleAllBox.IsChecked == true;
        return CommitSubtitles(() =>
        {
            var project = SubtitleEditor.Replace(_project, replacement);
            if (!styleAll) return project;
            return project with
            {
                Subtitles = project.Subtitles.Select(item => item.TrackId == cue.TrackId ? item with { Size = replacement.Size, Position = position } : item).ToList()
            };
        }, styleAll ? "已套用字幕，大小與位置已套用到整條字幕軌" : "已套用字幕 · Ctrl+Z 復原");
    }

    private void DeleteSubtitle_Click(object sender, RoutedEventArgs e) => DeleteSelectedSubtitle();
    internal bool DeleteSelectedSubtitle()
    {
        if (SelectedCue is not { } cue) return false;
        var ok = CommitSubtitles(() => SubtitleEditor.Delete(_project, [cue.Id]), "已刪除字幕 · Ctrl+Z 復原");
        if (ok) SelectSubtitle(null);
        return ok;
    }

    private void SubtitleLane_MouseDown(TimelineLane lane, MouseButtonEventArgs e)
    {
        var point = e.GetPosition(lane);
        var time = Math.Max(0, TimelineOffsetSeconds + point.X / TimelinePixelsPerSecond);
        var trackId = (string)lane.Tag;
        _selectedTrackId = trackId;
        _previewPlayWhenReady = false;
        PausePreview();
        Keyboard.Focus(lane);
        var cue = _project.Subtitles.LastOrDefault(item => item.TrackId == trackId && item.Start <= time && time < item.End);
        if (e.ClickCount >= 2)
        {
            if (cue is null) AddSubtitleAt(trackId, time);
            else { SelectSubtitle(cue.Id); SubtitleTextBox.Focus(); SubtitleTextBox.SelectAll(); }
            e.Handled = true; return;
        }
        if (cue is null)
        {
            SetClipSelection([]); SelectSubtitle(null);
            SeekPreview(time);
            StatusText.Text = "雙擊字幕軌空白處可加入字幕";
            e.Handled = true; return;
        }
        SelectSubtitle(cue.Id);
        BeginCueDrag(lane, cue, point);
        SeekPreview(time);
        e.Handled = true;
    }

    internal void BeginCueDrag(TimelineLane lane, SubtitleCue cue, Point point, bool captureMouse = true)
    {
        if (lane.IsLocked) { StatusText.Text = "字幕軌已鎖定，請先解除鎖定。"; return; }
        var hit = lane.HitEdit(cue.Start, cue.Duration, 0, 0, point);
        _cueMode = hit is PointerEdit.TrimStart or PointerEdit.TrimEnd ? hit : PointerEdit.Move;
        _cueOriginal = cue; _cueCandidate = null; _cueLane = lane; _cueOrigin = point; _cueMoved = false;
        _cueDownTime = TimelineOffsetSeconds + point.X / TimelinePixelsPerSecond;
        if (captureMouse) lane.CaptureMouse();
        lane.Cursor = _cueMode == PointerEdit.Move ? Cursors.SizeAll : Cursors.SizeWE;
        StatusText.Text = "已選取字幕 · 拖曳中央移動、兩端修剪 · 雙擊編輯文字";
    }

    private bool CueDragMove(MouseEventArgs e)
    {
        if (_cueOriginal is null || _cueLane is not { } lane) return false;
        if (e.LeftButton != MouseButtonState.Pressed) { CueDragEnd(commit: false); return true; }
        var local = e.GetPosition(lane);
        if (!_cueMoved && Math.Abs(local.X - _cueOrigin.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(local.Y - _cueOrigin.Y) < SystemParameters.MinimumVerticalDragDistance) return true;
        ScrollTracksDuringDrag(e.GetPosition(TimelineContent).Y);
        var target = _cueMode == PointerEdit.Move ? FindLanes(TrackItems).FirstOrDefault(item =>
        {
            var point = item.TranslatePoint(new Point(0, 0), lane);
            var position = e.GetPosition(item);
            return position.Y >= 0 && position.Y <= item.ActualHeight && IsSubtitleLane(item);
        }) ?? lane : lane;
        UpdateCueDrag(target, e.GetPosition(target));
        return true;
    }

    /// <summary>Plans the dragged cue; returns the candidate, or null when the spot is not allowed.</summary>
    internal SubtitleCue? UpdateCueDrag(TimelineLane target, Point point)
    {
        if (_cueOriginal is not { } original) return null;
        _cueMoved = true;
        MediaWorkScheduler.NotifyInteraction();
        foreach (var item in FindLanes(TrackItems)) item.SetDropPreview(null, 0, false);
        ScrollDuringDrag(point.X, target.ActualWidth);
        var time = Math.Max(0, TimelineOffsetSeconds + point.X / TimelinePixelsPerSecond);
        var delta = time - _cueDownTime;
        var minimum = Math.Max(.1, 1 / _project.Video.Fps);
        var next = _cueMode switch
        {
            PointerEdit.TrimStart => SnapEditTime(Math.Clamp(original.Start + delta, 0, original.End - minimum), original.Id) is var start
                ? original with { Start = Math.Min(start, original.End - minimum), Duration = original.End - Math.Min(start, original.End - minimum) } : original,
            PointerEdit.TrimEnd => SnapEditTime(Math.Max(original.Start + minimum, original.End + delta), original.Id) is var end
                ? original with { Duration = Math.Max(minimum, end - original.Start) } : original,
            _ => original with { Start = SnapEditTime(Math.Max(0, original.Start + delta), original.Id, original.Duration), TrackId = (string)target.Tag }
        };
        var track = _project.Tracks.First(item => item.Id == next.TrackId);
        var reason = track.Locked ? "字幕軌已鎖定" : SubtitleEditor.Overlaps(_project, next) ? "會與同軌的其他字幕重疊" : null;
        _cueCandidate = reason is null ? next : null;
        target.SetDropPreview(next.Start, next.Duration, reason is null);
        var action = _cueMode == PointerEdit.Move ? "移動字幕" : "修剪字幕";
        var text = reason ?? $"{action}\n起點 {next.Start:0.###} 秒 · 長度 {next.Duration:0.###} 秒";
        ShowPointerFeedback(target, point, text);
        StatusText.Text = reason ?? $"{action} · 起點 {FormatDuration(next.Start)} · 長度 {FormatDuration(next.Duration)} · 放開套用";
        return _cueCandidate;
    }

    internal bool CueDragEnd(bool commit)
    {
        if (_cueOriginal is null) return false;
        var candidate = _cueCandidate; var moved = _cueMoved; var lane = _cueLane;
        _cueOriginal = null; _cueCandidate = null; _cueLane = null; _cueMoved = false;
        HidePointerFeedback();
        foreach (var item in FindLanes(TrackItems)) item.SetDropPreview(null, 0, false);
        if (lane is not null) { lane.Cursor = Cursors.Arrow; if (lane.IsMouseCaptured) lane.ReleaseMouseCapture(); }
        if (commit && moved && candidate is not null)
        {
            if (CommitSubtitles(() => SubtitleEditor.Replace(_project, candidate), "已更新字幕時間 · Ctrl+Z 復原")) SelectSubtitle(candidate.Id);
        }
        return true;
    }

    private void ShowSubtitleMenu(TimelineLane lane, MouseButtonEventArgs e)
    {
        var time = Math.Max(0, TimelineOffsetSeconds + e.GetPosition(lane).X / TimelinePixelsPerSecond);
        var trackId = (string)lane.Tag;
        var cue = _project.Subtitles.LastOrDefault(item => item.TrackId == trackId && item.Start <= time && time < item.End);
        _selectedTrackId = trackId;
        if (cue is not null) SelectSubtitle(cue.Id);
        lane.Focus();
        var menu = new ContextMenu { PlacementTarget = lane };
        void Item(string text, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            item.Click += (_, _) => action(); menu.Items.Add(item);
        }
        Item("在此加入字幕", () => AddSubtitleAt(trackId, time), cue is null);
        Item("編輯字幕文字", () => { SubtitleTextBox.Focus(); SubtitleTextBox.SelectAll(); }, cue is not null);
        Item("刪除字幕", () => DeleteSelectedSubtitle(), cue is not null);
        menu.Items.Add(new Separator());
        Item("匯入字幕（SRT／LRC）…", () => ImportSubtitles_Click(this, new RoutedEventArgs()));
        Item("匯出此軌字幕（SRT）…", () => ExportSubtitleTrack(trackId));
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void ImportSubtitles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "字幕或歌詞 (*.srt;*.lrc)|*.srt;*.lrc|所有檔案 (*.*)|*.*", Title = "匯入字幕" };
        if (dialog.ShowDialog(this) == true) ImportSubtitleFile(dialog.FileName);
    }

    /// <summary>Imports into a new subtitle track at the top; one undo step. Returns the track ID.</summary>
    internal string? ImportSubtitleFile(string path)
    {
        List<(double Start, double End, string Text)> parsed;
        try
        {
            var content = ReadSubtitleText(path);
            parsed = string.Equals(Path.GetExtension(path), ".lrc", StringComparison.OrdinalIgnoreCase)
                ? SubtitleEditor.ParseLrc(content) : SubtitleEditor.ParseSrt(content);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or OverflowException)
        { StatusText.Text = "無法讀取字幕檔：" + error.Message; return null; }
        if (parsed.Count == 0) { StatusText.Text = "字幕檔中沒有可用的時間與文字。"; return null; }
        var count = _project.Tracks.Count(track => track.Kind == TrackKind.Subtitle);
        var track = new Track(Guid.NewGuid().ToString("N"), $"字幕 {count + 1} · {Path.GetFileNameWithoutExtension(path)}", TrackKind.Subtitle);
        var cues = parsed.Select(item => new SubtitleCue(Guid.NewGuid().ToString("N"), track.Id, item.Start, item.End - item.Start, item.Text)).ToList();
        var beyond = cues.Count(cue => cue.Start >= PreviewDuration);
        var ok = CommitSubtitles(() => _project with { Tracks = [track, .. _project.Tracks], Subtitles = [.. _project.Subtitles, .. cues] },
            $"已匯入 {cues.Count} 則字幕到新字幕軌" + (beyond > 0 && PreviewDuration > 0 ? $" · 其中 {beyond} 則超出目前時間軸長度，不會顯示" : ""));
        if (!ok) return null;
        _selectedTrackId = track.Id; SelectSubtitle(null);
        return track.Id;
    }

    /// <summary>UTF-8 (with or without BOM) or UTF-16; otherwise the common Traditional Chinese Big5 code page.</summary>
    private static string ReadSubtitleText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length > 2 * 1024 * 1024) throw new IOException("字幕檔超過 2 MiB。");
        if (bytes.Length >= 2 && (bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF))
            return new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true).ReadToEnd();
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('﻿'); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(950).GetString(bytes);
        }
    }

    private void ExportSubtitles_Click(object sender, RoutedEventArgs e)
    {
        var track = _project.Tracks.FirstOrDefault(item => item.Id == (SelectedCue?.TrackId ?? _selectedTrackId) && item.Kind == TrackKind.Subtitle)
            ?? _project.Tracks.FirstOrDefault(item => item.Kind == TrackKind.Subtitle && _project.Subtitles.Any(cue => cue.TrackId == item.Id));
        if (track is null) { StatusText.Text = "目前沒有字幕可匯出。"; return; }
        ExportSubtitleTrack(track.Id);
    }

    private void ExportSubtitleTrack(string trackId)
    {
        var cues = _project.Subtitles.Where(cue => cue.TrackId == trackId).ToArray();
        if (cues.Length == 0) { StatusText.Text = "這條字幕軌沒有字幕。"; return; }
        var dialog = new SaveFileDialog { Filter = "SubRip 字幕 (*.srt)|*.srt", FileName = MakeSafeFileName(_project.Title) + ".srt", Title = "匯出字幕" };
        if (dialog.ShowDialog(this) != true) return;
        try { WriteSubtitleFile(dialog.FileName, cues); StatusText.Text = $"已匯出 {cues.Length} 則字幕：{dialog.FileName}"; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { StatusText.Text = "匯出字幕失敗：" + error.Message; }
    }

    internal void WriteSubtitleFile(string path, IEnumerable<SubtitleCue> cues)
    {
        var full = Path.GetFullPath(path);
        if (_project.MediaAssets.Any(asset => string.Equals(Path.GetFullPath(asset.Path), full, StringComparison.OrdinalIgnoreCase)) ||
            (_projectPath is not null && string.Equals(Path.GetFullPath(_projectPath), full, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("不能覆蓋來源素材或目前專案。");
        var temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            // UTF-8 with BOM is what most players and YouTube expect for non-English SRT.
            File.WriteAllText(temporary, SubtitleEditor.WriteSrt(cues), new UTF8Encoding(true));
            File.Move(temporary, full, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string MakeSafeFileName(string title)
    {
        var name = string.Concat((string.IsNullOrWhiteSpace(title) ? "字幕" : title).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        return name.Length > 80 ? name[..80] : name;
    }
}
