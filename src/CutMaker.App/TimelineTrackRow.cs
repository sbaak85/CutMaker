using System.ComponentModel;
using System.Windows;
using CutMaker.Core;

namespace CutMaker.App;

/// <summary>Stable row identity keeps unaffected WPF containers, focus and pointer capture alive.</summary>
internal sealed class TimelineTrackRow(Track track, bool collapsed, IReadOnlyList<TimelineClipView> clips) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private Track _track = track;
    public string Id => _track.Id;
    public string Name => _track.Name;
    public bool IsLocked => _track.Locked;
    public bool IsCollapsed { get; private set; } = collapsed;
    public double RowHeight => IsCollapsed ? 30 : 86;
    public string CollapseGlyph => IsCollapsed ? "▸" : "▾";
    public string CollapseToolTip => IsCollapsed ? "展開軌道" : "收折軌道";
    public bool IsAudio => _track.Kind == TrackKind.Audio;
    public bool IsMuted => _track.Muted;
    public bool IsSubtitle => _track.Kind == TrackKind.Subtitle;
    public bool IsAudioDisabled => !IsSubtitle && !_track.PlaysAudio;
    public bool IsVideoDisabled => IsSubtitle ? !_track.ShowsSubtitles : !IsAudio && !_track.ShowsVideo;
    public string MuteToolTip => IsMuted ? "解除此軌道靜音" : "靜音此軌道";
    public string MenuToolTip => $"軌道選單：{CollapseToolTip}、停用聲音／視訊{OutputState}\n拖曳軌道名稱可調整上下順序";
    public Visibility DetailVisibility => IsCollapsed ? Visibility.Collapsed : Visibility.Visible;
    public string TrackDetail => IsSubtitle ? $"字幕{(IsVideoDisabled ? " · 已停用" : "")}{(IsLocked ? " · 鎖定" : "")}" :
        $"{(IsMuted ? "靜音" : IsAudioDisabled ? "聲音停用" : $"音量 {_track.Volume * 100:0}%")}" +
        $"{(!IsMuted && IsVideoDisabled ? " · 視訊停用" : "")}{(IsLocked ? " · 鎖定" : "")}";
    private string OutputState => IsAudioDisabled || IsVideoDisabled ? "\n目前：" + OutputOffText : "";
    private string OutputOffText => string.Join("、", new[] { IsAudioDisabled ? "聲音停用" : null, IsVideoDisabled ? IsSubtitle ? "字幕停用" : "視訊停用" : null }.OfType<string>());
    /// <summary>Dim a track whose output is entirely off; partially off stays easier to read.</summary>
    public double LaneOpacity => (IsAudio ? IsAudioDisabled : IsSubtitle ? IsVideoDisabled : IsAudioDisabled && IsVideoDisabled) ? .4 : IsAudioDisabled || IsVideoDisabled ? .72 : 1;
    public Visibility OutputOffVisibility => !IsAudio && (IsAudioDisabled || IsVideoDisabled) ? Visibility.Visible : Visibility.Collapsed;
    public string OutputOffBadge => IsSubtitle ? "無字" : IsAudioDisabled && IsVideoDisabled ? "全停" : IsVideoDisabled ? "無畫" : "無聲";
    public string OutputOffToolTip => OutputOffText;
    public string Symbol => IsAudio ? "A" : IsSubtitle ? "T" : "V";
    public IReadOnlyList<TimelineClipView> Clips { get; private set; } = clips;

    internal void Update(Track track, bool collapsed, IReadOnlyList<TimelineClipView> clips)
    {
        var propertiesChanged = _track != track || IsCollapsed != collapsed;
        var clipsChanged = !Clips.SequenceEqual(clips);
        _track = track; IsCollapsed = collapsed;
        if (clipsChanged) Clips = clips;
        if (propertiesChanged) PropertyChanged?.Invoke(this, new(null));
        else if (clipsChanged) PropertyChanged?.Invoke(this, new(nameof(Clips)));
    }
}
