using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using CutMaker.Core;

namespace CutMaker.App;

/// <summary>Per-track arrow menu (collapse, output switches) and header drag reordering.</summary>
public partial class MainWindow
{
    private ContextMenu? _trackMenu;
    private string? _trackDragId;
    private Point _trackDragOrigin;
    private bool _trackDragging;
    private int _trackDropIndex = -1;

    internal ContextMenu? TrackMenuForChecks => _trackMenu;

    internal ContextMenu OpenTrackMenu(string id, FrameworkElement placement)
    {
        var track = _project.Tracks.First(item => item.Id == id);
        var menu = new ContextMenu { PlacementTarget = placement, Placement = PlacementMode.Bottom };
        MenuItem Item(string name, string header, Action action, bool isChecked = false, bool checkable = false, bool enabled = true, string? tip = null)
        {
            var item = new MenuItem { Name = name, Header = header, IsCheckable = checkable, IsChecked = isChecked, IsEnabled = enabled, ToolTip = tip };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
        Item("CollapseTrackItem", IsTrackCollapsed(id) ? "展開軌道" : "收折軌道", () => ToggleTrackCollapsed(id));
        menu.Items.Add(new Separator());
        var subtitle = track.Kind == TrackKind.Subtitle;
        Item("DisableTrackAudioItem", "停用該軌道聲音", () => ToggleTrackOutput(id, audio: true), !subtitle && !track.PlaysAudio, checkable: true,
            enabled: !subtitle,
            tip: subtitle ? "字幕軌沒有聲音" : track.Kind == TrackKind.Audio ? "與軌道上的 MUTE 相同；預覽與匯出都不播放此軌" : "此軌影片片段的原音都不播放，畫面照常顯示");
        Item("DisableTrackVideoItem", subtitle ? "停用該軌道字幕" : "停用該軌道視訊", () => ToggleTrackOutput(id, audio: false),
            subtitle ? !track.ShowsSubtitles : track.Kind == TrackKind.Video && !track.ShowsVideo,
            checkable: true, enabled: track.Kind != TrackKind.Audio,
            tip: subtitle ? "此軌字幕在預覽與匯出中都不顯示" : track.Kind == TrackKind.Video ? "此軌畫面都不顯示，下層軌道會露出；聲音照常播放" : "音訊軌沒有視訊");
        if (subtitle)
        {
            menu.Items.Add(new Separator());
            Item("AddSubtitleItem", "在播放頭加入字幕", () => AddSubtitleAt(id, PlayheadSeconds));
            Item("ImportSubtitleItem", "匯入字幕（SRT／LRC）…", () => ImportSubtitles_Click(this, new RoutedEventArgs()));
            Item("ExportSubtitleItem", "匯出此軌字幕（SRT）…", () => ExportSubtitleTrack(id));
        }
        _trackMenu = menu;
        menu.Closed += (_, _) => { if (ReferenceEquals(_trackMenu, menu)) _trackMenu = null; };
        menu.IsOpen = true;
        return menu;
    }

    /// <summary>Turns one output of a whole track off or on; one undo step, saved with the project.</summary>
    internal bool ToggleTrackOutput(string id, bool audio)
    {
        var track = _project.Tracks.FirstOrDefault(item => item.Id == id);
        if (track is null || (!audio && track.Kind == TrackKind.Audio) || (audio && track.Kind == TrackKind.Subtitle)) return false;
        EndMarqueeSelection(cancel: true);
        CancelPointerEdit();
        var audioOn = track.PlaysAudio; var videoOn = track.Kind == TrackKind.Subtitle ? track.ShowsSubtitles : track.ShowsVideo;
        if (audio) audioOn = !audioOn; else videoOn = !videoOn;
        // Audio tracks keep using MUTE so the row button and this menu always agree. A video track
        // that was fully muted is expressed as two independent switches from now on.
        var replacement = track.Kind switch
        {
            TrackKind.Audio => track with { Muted = !audioOn, AudioDisabled = false, VideoDisabled = false },
            TrackKind.Subtitle => track with { Muted = false, AudioDisabled = false, VideoDisabled = !videoOn },
            _ => track with { Muted = false, AudioDisabled = !audioOn, VideoDisabled = !videoOn }
        };
        if (!ApplyTrackSettings(replacement)) return false;
        TrackItems.UpdateLayout();
        FindLanes(TrackItems).FirstOrDefault(lane => (string)lane.Tag == id)?.Focus();
        StatusText.Text = audio
            ? audioOn ? $"已啟用「{track.Name}」的聲音" : $"已停用「{track.Name}」的聲音 · 預覽及匯出都不播放此軌聲音"
            : track.Kind == TrackKind.Subtitle ? videoOn ? $"已啟用「{track.Name}」的字幕" : $"已停用「{track.Name}」的字幕 · 預覽及匯出都不顯示"
            : videoOn ? $"已啟用「{track.Name}」的視訊" : $"已停用「{track.Name}」的視訊 · 預覽及匯出都不顯示此軌畫面";
        return true;
    }

    private void TimelineTrack_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id } header) return;
        SelectTimelineTrack(id);
        _trackDragId = id; _trackDragging = false; _trackDropIndex = -1;
        _trackDragOrigin = e.GetPosition(TrackItems);
        header.CaptureMouse();
        e.Handled = true;
    }

    private void TrackHeader_MouseMove(object sender, MouseEventArgs e)
    {
        if (_trackDragId is null || sender is not FrameworkElement header || !header.IsMouseCaptured) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndTrackDrag(commit: false); return; }
        var point = e.GetPosition(TrackItems);
        if (!_trackDragging)
        {
            if (Math.Abs(point.Y - _trackDragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance + 2) return;
            if (_project.Tracks.FirstOrDefault(track => track.Id == _trackDragId) is { Locked: true })
            { StatusText.Text = "鎖定的軌道不能拖曳排序，請先解除鎖定"; EndTrackDrag(commit: false); return; }
            _trackDragging = true;
            header.Opacity = .55;
        }
        ScrollTracksDuringDrag(e.GetPosition(TimelineTrackScroll).Y);
        UpdateTrackDrop(point.Y);
        e.Handled = true;
    }

    private void TrackHeader_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_trackDragId is null) return;
        EndTrackDrag(commit: _trackDragging);
        e.Handled = true;
    }

    private void TrackHeader_LostCapture(object sender, MouseEventArgs e)
    {
        // Esc, focus loss or another capture ends the gesture without changing the order.
        if (_trackDragId is not null) EndTrackDrag(commit: false);
    }

    internal bool TrackDragActive => _trackDragId is not null;
    internal void CancelTrackDrag() { if (_trackDragId is not null) { EndTrackDrag(commit: false); StatusText.Text = "已取消軌道排序"; } }

    /// <summary>Insertion slot 0..Count from a y coordinate in TrackItems space; shows the drop line.</summary>
    internal int UpdateTrackDrop(double y)
    {
        var rows = TrackRowBounds();
        if (rows.Count == 0) return -1;
        var slot = rows.Count(row => row.Top + row.Height / 2 < y);
        _trackDropIndex = slot;
        var lineY = slot < rows.Count ? rows[slot].Top - 3 : rows[^1].Top + rows[^1].Height;
        var offset = TrackItems.TranslatePoint(new Point(0, lineY), (UIElement)TrackDropLine.Parent);
        TrackDropLine.Width = ((FrameworkElement)TrackDropLine.Parent).ActualWidth;
        Canvas.SetLeft(TrackDropLine, 0); Canvas.SetTop(TrackDropLine, offset.Y);
        TrackDropLine.Visibility = Visibility.Visible;
        var from = _project.Tracks.FindIndex(track => track.Id == _trackDragId);
        var target = TargetIndex(from, slot);
        StatusText.Text = target == from ? "拖曳到其他位置後放開；Esc 取消" : $"放開移到第 {target + 1} 條 · 上方影片軌顯示於前景；Esc 取消";
        return slot;
    }

    private static int TargetIndex(int from, int slot) => slot > from ? slot - 1 : slot;

    private List<Rect> TrackRowBounds()
    {
        var rows = new List<Rect>();
        for (var index = 0; index < TrackItems.Items.Count; index++)
            if (TrackItems.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement row && row.IsVisible)
                rows.Add(row.TransformToAncestor(TrackItems).TransformBounds(new Rect(row.RenderSize)));
        return rows;
    }

    private void EndTrackDrag(bool commit)
    {
        var id = _trackDragId; var slot = _trackDropIndex;
        _trackDragId = null; _trackDragging = false; _trackDropIndex = -1;
        TrackDropLine.Visibility = Visibility.Collapsed;
        foreach (var header in Descendants(TrackItems).OfType<Border>().Where(border => border.Name == "TrackHeaderBorder"))
        {
            header.Opacity = 1;
            if (header.IsMouseCaptured) header.ReleaseMouseCapture();
        }
        if (!commit || id is null || slot < 0) return;
        var from = _project.Tracks.FindIndex(track => track.Id == id);
        var target = TargetIndex(from, slot);
        if (target == from) { StatusText.Text = "軌道順序未變更"; return; }
        if (MoveTrackTo(id, target)) { _selectedTrackId = id; RefreshSelectionInspector(); }
    }
}
