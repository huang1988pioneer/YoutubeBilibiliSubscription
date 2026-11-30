using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace YoutubeSubscription.Models;

/// <summary>
/// One UP the signed-in Bilibili account is following (订阅/关注).
/// </summary>
public partial class BilibiliFollowing : ObservableObject
{
    public long Mid { get; init; }

    public string Name { get; set; } = string.Empty;

    public string Sign { get; set; } = string.Empty;

    public string FaceUrl { get; set; } = string.Empty;

    public string VideosUrl => Mid > 0 ? $"https://space.bilibili.com/{Mid}/upload/video" : string.Empty;

    public DateOnly? FollowedOn { get; init; }

    public string OfficialText { get; set; } = string.Empty;

    /// <summary>对方也关注了本账号（B 站关系 attribute = 6）。</summary>
    public bool IsMutual { get; init; }

    /// <summary>UID 在设定的分身名单中（settings.json → ExcludedMids）。</summary>
    public bool IsAlt { get; set; }

    /// <summary>列表右侧的关系徽章文字：已互粉 / 已关注。</summary>
    public string RelationBadgeText => IsMutual ? "已互粉" : "已关注";

    /// <summary>e.g. mid · 已关注</summary>
    public string MetaLine { get; set; } = string.Empty;

    public int SortIndex { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    public partial Bitmap? Face { get; set; }
}
