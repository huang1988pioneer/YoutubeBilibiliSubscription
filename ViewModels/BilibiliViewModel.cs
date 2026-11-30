using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeSubscription.Models;
using YoutubeSubscription.Services;

namespace YoutubeSubscription.ViewModels;

public partial class BilibiliViewModel : ViewModelBase, IDisposable
{
    private readonly BilibiliApiClient _api;
    private readonly FileDialogService _fileDialogs;
    private readonly HashSet<long> _excludedMids;
    private CancellationTokenSource? _loadCts;
    private (DateOnly Start, DateOnly End) _followRange;

    /// <summary>建構期間還原設定時，不要立刻把預設值寫回 settings.json。</summary>
    private bool _settingsLoaded;

    public ObservableCollection<BilibiliFollowing> Channels { get; } = [];
    public ObservableCollection<BilibiliFollowing> FilteredChannels { get; } = [];

    [ObservableProperty]
    public partial string StatusMessage { get; set; } =
        "请手动导入浏览器导出的 cookies.txt 登录 B 站。";

    [ObservableProperty]
    public partial string AccountText { get; set; } = "未登录";

    [ObservableProperty]
    public partial long TotalCount { get; set; }

    [ObservableProperty]
    public partial int SelectedCount { get; set; }

    [ObservableProperty]
    public partial string FirstCountText { get; set; } = "33";

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool IsAuthenticated { get; set; }

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    /// <summary>排除已互粉的 UP：列表隐藏，且全选 / 前 N 个不会选中他们。</summary>
    [ObservableProperty]
    public partial bool ExcludeMutual { get; set; } = true;

    [ObservableProperty]
    public partial int MutualCount { get; set; }

    public string ExcludeMutualText => $"排除已互粉（{MutualCount}）";

    /// <summary>排除分身名单中的 UP：列表隐藏，且全选 / 前 N 个不会选中他们。</summary>
    [ObservableProperty]
    public partial bool ExcludeAlts { get; set; } = true;

    [ObservableProperty]
    public partial int AltCount { get; set; }

    public string ExcludeAltText => $"排除分身（{AltCount}）";

    [ObservableProperty]
    public partial bool ExcludeFollowedRange { get; set; }

    [ObservableProperty]
    public partial DateTime? FollowRangeStart { get; set; }

    [ObservableProperty]
    public partial DateTime? FollowRangeEnd { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExcludeFollowedRangeText))]
    public partial int FollowRangeCount { get; set; }

    public string ExcludeFollowedRangeText => $"排除日期区间（{FollowRangeCount}）";

    public bool IsRangeValid => FollowRangeStart?.Date <= FollowRangeEnd?.Date;
    public bool CanToggleRange => IsRangeValid || ExcludeFollowedRange;
    public string RangeError => ExcludeFollowedRange
        ? $"请输入有效的起止日期。目前仍排除 {_followRange.Start:yyyy-MM-dd} 至 {_followRange.End:yyyy-MM-dd}。"
        : "请选择完整日期区间，开始日期须早于或等于结束日期。";

    [ObservableProperty]
    public partial bool IsConfirmUnfollowVisible { get; set; }

    /// <summary>全选后取消关注的第二次确认（更强警告）。</summary>
    [ObservableProperty]
    public partial bool IsConfirmUnfollowSecondVisible { get; set; }

    /// <summary>全选后在浏览器打开的确认。</summary>
    [ObservableProperty]
    public partial bool IsConfirmOpenBrowserVisible { get; set; }

    [ObservableProperty]
    public partial string ConfirmMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ConfirmSecondMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ConfirmOpenBrowserMessage { get; set; } = string.Empty;

    /// <summary>
    /// Sort options matching bilibili.com 关注列表（最常访问 / 最近关注），
    /// 并额外提供两种排序的反向版本。
    /// Changing selection re-fetches so order matches the server.
    /// </summary>
    public IReadOnlyList<BilibiliSortOptionItem> SortOptions { get; } =
    [
        new(BilibiliFollowingSortMode.RecentFollow, "最近关注"),
        new(BilibiliFollowingSortMode.RecentFollowReversed, "最近关注（反向）"),
        new(BilibiliFollowingSortMode.MostVisited, "最常访问"),
        new(BilibiliFollowingSortMode.MostVisitedReversed, "最常访问（反向）"),
    ];

    [ObservableProperty]
    public partial BilibiliSortOptionItem? SelectedSortOption { get; set; }

    /// <summary>Avoid re-fetch when binding initially sets SelectedSortOption.</summary>
    private bool _suppressSortReload;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalCountText))]
    public partial int RemainingCount { get; set; }

    public string TotalCountText => $"关注 UP 总数：{TotalCount} · 排除后剩余：{RemainingCount}";
    public string SelectedCountText => $"已勾选：{SelectedCount}";

    public FileDialogService FileDialogs => _fileDialogs;

    public BilibiliViewModel() : this(new BilibiliApiClient(), new FileDialogService())
    {
    }

    public BilibiliViewModel(BilibiliApiClient api, FileDialogService fileDialogs)
    {
        _api = api;
        _fileDialogs = fileDialogs;
        var settings = AppSettingsStore.Load();
        _excludedMids = (settings.ExcludedMids ?? []).ToHashSet();
        _suppressSortReload = true;
        SelectedSortOption = ResolveSavedSortOption(settings.BilibiliSortMode);
        _suppressSortReload = false;
        ExcludeAlts = settings.ExcludeAlts;
        var today = DateTime.Today;
        var hasSavedRange = settings.FollowRangeStart <= settings.FollowRangeEnd;
        FollowRangeStart = hasSavedRange ? settings.FollowRangeStart!.Value.ToDateTime(TimeOnly.MinValue) : today;
        FollowRangeEnd = hasSavedRange ? settings.FollowRangeEnd!.Value.ToDateTime(TimeOnly.MinValue) : today;
        ExcludeFollowedRange = hasSavedRange && settings.ExcludeFollowedRange;
        _settingsLoaded = true;
        Channels.CollectionChanged += OnChannelsCollectionChanged;
        _ = TryRestoreSessionAsync();
    }

    public void Dispose()
    {
        _loadCts?.Cancel();
        _api.Dispose();
    }

    partial void OnTotalCountChanged(long value) => OnPropertyChanged(nameof(TotalCountText));
    partial void OnSelectedCountChanged(int value) => OnPropertyChanged(nameof(SelectedCountText));
    partial void OnMutualCountChanged(int value) => OnPropertyChanged(nameof(ExcludeMutualText));
    partial void OnAltCountChanged(int value) => OnPropertyChanged(nameof(ExcludeAltText));
    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnExcludeMutualChanged(bool value)
    {
        DeselectFilteredOut();
        ApplyFilter();
    }

    partial void OnExcludeAltsChanged(bool value)
    {
        DeselectFilteredOut();
        ApplyFilter();

        if (_settingsLoaded)
            AppSettingsStore.Update(s => s.ExcludeAlts = value);
    }

    partial void OnFollowRangeStartChanged(DateTime? value) => UpdateFollowRange();
    partial void OnFollowRangeEndChanged(DateTime? value) => UpdateFollowRange();
    partial void OnExcludeFollowedRangeChanged(bool value) => UpdateFollowRange();

    private void UpdateFollowRange()
    {
        if (IsRangeValid)
            _followRange = (DateOnly.FromDateTime(FollowRangeStart!.Value), DateOnly.FromDateTime(FollowRangeEnd!.Value));

        OnPropertyChanged(nameof(IsRangeValid));
        OnPropertyChanged(nameof(CanToggleRange));
        OnPropertyChanged(nameof(RangeError));
        DeselectFilteredOut();
        ApplyFilter();
        if (_settingsLoaded)
            AppSettingsStore.Update(s =>
            {
                s.ExcludeFollowedRange = ExcludeFollowedRange;
                s.FollowRangeStart = _followRange.Start;
                s.FollowRangeEnd = _followRange.End;
            });
    }

    private bool IsInFollowRange(BilibiliFollowing channel) =>
        channel.FollowedOn >= _followRange.Start && channel.FollowedOn <= _followRange.End;

    /// <summary>取消已被「排除」条件隐藏的勾选，避免被排除后仍被取消关注。</summary>
    private void DeselectFilteredOut()
    {
        var changed = false;
        foreach (var ch in Channels.Where(c => c.IsSelected && IsFilteredOut(c)))
        {
            ch.IsSelected = false;
            changed = true;
        }

        if (changed)
            RecalculateSelectedCount();
    }

    private bool IsFilteredOut(BilibiliFollowing channel) =>
        (ExcludeMutual && channel.IsMutual) || (ExcludeAlts && channel.IsAlt)
        || (ExcludeFollowedRange && IsInFollowRange(channel));

    partial void OnSelectedSortOptionChanged(BilibiliSortOptionItem? value)
    {
        if (_suppressSortReload || value is null || !IsAuthenticated)
            return;

        // 记住上次选择的排序，下次启动直接沿用。
        AppSettingsStore.Update(s => s.BilibiliSortMode = value.Mode.ToString());

        // Re-fetch with API order so list matches bilibili.com 关注列表 sorting.
        _ = ReloadWithCurrentSortAsync();
    }

    /// <summary>Restore the last sort choice; unknown/missing values fall back to 最近关注.</summary>
    private BilibiliSortOptionItem ResolveSavedSortOption(string? savedMode) =>
        SortOptions.FirstOrDefault(o =>
            string.Equals(o.Mode.ToString(), savedMode, StringComparison.OrdinalIgnoreCase))
        ?? SortOptions[0];

    private async Task ReloadWithCurrentSortAsync()
    {
        if (IsBusy || !IsAuthenticated)
            return;

        IsBusy = true;
        try
        {
            await LoadAfterLoginAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnChannelsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (BilibiliFollowing item in e.OldItems)
                item.PropertyChanged -= OnChannelPropertyChanged;
        }

        if (e.NewItems is not null)
        {
            foreach (BilibiliFollowing item in e.NewItems)
                item.PropertyChanged += OnChannelPropertyChanged;
        }

        RecalculateSelectedCount();
        ApplyFilter();
    }

    private void OnChannelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BilibiliFollowing.IsSelected))
            RecalculateSelectedCount();
    }

    private void RecalculateSelectedCount() =>
        SelectedCount = Channels.Count(c => c.IsSelected);

    private void ApplyFilter()
    {
        MutualCount = Channels.Count(c => c.IsMutual);
        AltCount = Channels.Count(c => c.IsAlt);
        FollowRangeCount = Channels.Count(IsInFollowRange);

        var q = (FilterText ?? string.Empty).Trim();
        var eligible = Channels.Where(c => !IsFilteredOut(c)).ToList();
        RemainingCount = eligible.Count;
        IEnumerable<BilibiliFollowing> source = eligible;

        if (!string.IsNullOrEmpty(q))
        {
            source = source.Where(c =>
                c.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || c.Sign.Contains(q, StringComparison.OrdinalIgnoreCase)
                || c.Mid.ToString().Contains(q, StringComparison.OrdinalIgnoreCase)
                || c.MetaLine.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        FilteredChannels.Clear();
        foreach (var ch in source.OrderBy(c => c.SortIndex))
            FilteredChannels.Add(ch);
    }

    private async Task TryRestoreSessionAsync()
    {
        if (!_api.TryLoadSavedCredential())
            return;

        IsBusy = true;
        StatusMessage = "正在恢复 B 站登录…";
        try
        {
            await LoadAfterLoginAsync();
        }
        catch (Exception ex)
        {
            _api.ClearCredential();
            IsAuthenticated = false;
            StatusMessage = $"登录已失效：{ex.Message}。请重新导入 cookies.txt。";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>手动选择 cookies.txt 并登录（B 站唯一登录入口）。</summary>
    [RelayCommand]
    private async Task ImportCookiesTxtAsync()
    {
        if (IsBusy)
            return;

        var path = await _fileDialogs.PickCookiesTxtAsync();
        if (path is null)
        {
            StatusMessage = "已取消选择 cookies.txt。";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "正在导入 cookies.txt…";
            _api.LoginWithCookiesTxt(path);
            StatusMessage = "cookies.txt 已导入，正在载入…";
            await LoadAfterLoginAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"导入 cookies.txt 失败：{ex.Message}";
            IsAuthenticated = false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task LogoutAsync()
    {
        _loadCts?.Cancel();
        _api.ClearCredential();
        Channels.Clear();
        FilteredChannels.Clear();
        TotalCount = 0;
        SelectedCount = 0;
        IsAuthenticated = false;
        AccountText = "未登录";
        StatusMessage = "已登出 B 站。请重新导入 cookies.txt。";
        await Task.CompletedTask;
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (!IsAuthenticated || IsBusy)
            return;

        IsBusy = true;
        try
        {
            await LoadAfterLoginAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadAfterLoginAsync()
    {
        var (mid, name, followingCount) = await _api.GetNavAsync();
        IsAuthenticated = true;
        AccountText = $"{name}（UID {mid}）";
        TotalCount = followingCount;
        StatusMessage = "正在载入关注列表…";

        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var token = _loadCts.Token;
        var progress = new Progress<string>(msg => StatusMessage = msg);
        var sortMode = SelectedSortOption?.Mode ?? BilibiliFollowingSortMode.RecentFollow;

        var (list, total) = await _api.ListFollowingsAsync(mid, sortMode, progress, token);
        foreach (var ch in list)
            ch.IsAlt = _excludedMids.Contains(ch.Mid);

        Channels.Clear();
        foreach (var ch in list)
            Channels.Add(ch);

        TotalCount = total > 0 ? total : list.Count;
        ApplyFilter();
        var sortLabel = sortMode switch
        {
            BilibiliFollowingSortMode.MostVisited => "最常访问",
            BilibiliFollowingSortMode.MostVisitedReversed => "最常访问（反向）",
            BilibiliFollowingSortMode.RecentFollowReversed => "最近关注（反向）",
            _ => "最近关注",
        };
        StatusMessage = $"已载入 {Channels.Count} 个关注 UP（总数 {TotalCount}，排序：{sortLabel}）。";

        _ = LoadFacesAsync(list, token);
    }

    private async Task LoadFacesAsync(IReadOnlyList<BilibiliFollowing> list, CancellationToken token)
    {
        using var gate = new SemaphoreSlim(8);
        var tasks = list.Select(async ch =>
        {
            await gate.WaitAsync(token);
            try
            {
                var bmp = await ThumbnailLoader.LoadAsync(ch.FaceUrl, token);
                if (bmp is not null)
                    ch.Face = bmp;
            }
            finally
            {
                gate.Release();
            }
        });

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException)
        {
            // ignore
        }
    }

    [RelayCommand]
    private void SelectAll()
    {
        var targets = Channels.Where(c => !IsFilteredOut(c)).ToList();

        foreach (var ch in Channels)
            ch.IsSelected = false;
        foreach (var ch in targets)
            ch.IsSelected = true;

        RecalculateSelectedCount();
        var skipped = Channels.Count - targets.Count;
        StatusMessage = skipped > 0
            ? $"已全选 {targets.Count} 个关注 UP（已按条件排除 {skipped} 个）。"
            : $"已全选全部 {targets.Count} 个关注 UP。";
    }

    /// <summary>勾选当前列表（含搜索排序）前 N 个 UP。</summary>
    [RelayCommand]
    private void SelectFirst()
    {
        if (!int.TryParse(FirstCountText, out var count) || count < 1)
        {
            StatusMessage = "请输入大于 0 的整数。";
            return;
        }

        foreach (var ch in Channels)
            ch.IsSelected = false;

        var targets = FilteredChannels.Take(count).ToList();
        foreach (var ch in targets)
            ch.IsSelected = true;

        RecalculateSelectedCount();
        StatusMessage = targets.Count == 0
            ? "目前列表没有可勾选的 UP。"
            : $"已勾选前 {targets.Count} 个 UP。";
    }

    [RelayCommand]
    private void DeselectAll()
    {
        foreach (var ch in Channels)
            ch.IsSelected = false;
        RecalculateSelectedCount();
        StatusMessage = "已取消所有勾选。";
    }

    /// <summary>是否为全选状态（已勾选数等于全部频道数，且至少 1 个）。</summary>
    private bool IsAllSelected =>
        Channels.Count > 0 && SelectedCount == Channels.Count;

    /// <summary>在浏览器打开所有已勾选 UP 空间；全选时先跳确认。</summary>
    [RelayCommand]
    private async Task OpenSelectedInBrowserAsync()
    {
        if (IsBusy)
            return;

        var targets = SelectedBrowserTargets();

        if (targets.Count == 0)
        {
            StatusMessage = "请先勾选要在浏览器打开的 UP。";
            return;
        }

        // 全选后打开浏览器：二次确认，避免一次开出大量分页
        if (IsAllSelected)
        {
            ConfirmOpenBrowserMessage =
                $"您已全选全部 {targets.Count} 个关注 UP。\n" +
                $"将每秒打开一个，共需至少 {targets.Count} 秒。确定继续吗？";
            IsConfirmOpenBrowserVisible = true;
            return;
        }

        await ExecuteOpenInBrowserAsync(targets, LaunchSpace);
    }

    [RelayCommand]
    private void CancelConfirmOpenBrowser()
    {
        IsConfirmOpenBrowserVisible = false;
        ConfirmOpenBrowserMessage = string.Empty;
    }

    [RelayCommand]
    private async Task ConfirmOpenBrowserAsync()
    {
        if (IsBusy)
            return;

        var targets = SelectedBrowserTargets();

        IsConfirmOpenBrowserVisible = false;
        ConfirmOpenBrowserMessage = string.Empty;

        if (targets.Count == 0)
        {
            StatusMessage = "没有已勾选的 UP。";
            return;
        }

        await ExecuteOpenInBrowserAsync(targets, LaunchSpace);
    }

    private List<BilibiliFollowing> SelectedBrowserTargets() =>
        Channels.Where(c => c.IsSelected && !string.IsNullOrWhiteSpace(c.SpaceUrl))
                .OrderBy(c => c.SortIndex).ToList();

    private async Task ExecuteOpenInBrowserAsync(List<BilibiliFollowing> targets, Action<string> launch)
    {
        var opened = 0;
        var failed = 0;
        IsBusy = true;
        try
        {
            foreach (var ch in targets)
            {
                StatusMessage = $"正在逐个打开（{opened + failed + 1}/{targets.Count}）：{ch.Name}";
                await Task.Delay(TimeSpan.FromSeconds(1));
                try
                {
                    launch(ch.SpaceUrl);
                    opened++;
                }
                catch
                {
                    failed++;
                }
            }

            StatusMessage = failed == 0
                ? $"已在浏览器打开 {opened} 个 UP 空间。"
                : $"已打开 {opened} 个，失败 {failed} 个。";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static void LaunchSpace(string url) =>
        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });

    [RelayCommand]
    private void RequestUnfollow()
    {
        if (SelectedCount == 0)
        {
            StatusMessage = "请先勾选要取消关注的 UP。";
            return;
        }

        ConfirmMessage =
            $"确定要取消关注已勾选的 {SelectedCount} 个 UP 吗？\n此操作无法复原（需重新关注）。";
        IsConfirmUnfollowSecondVisible = false;
        ConfirmSecondMessage = string.Empty;
        IsConfirmUnfollowVisible = true;
    }

    [RelayCommand]
    private void CancelConfirmUnfollow()
    {
        IsConfirmUnfollowVisible = false;
        IsConfirmUnfollowSecondVisible = false;
        ConfirmMessage = string.Empty;
        ConfirmSecondMessage = string.Empty;
    }

    /// <summary>
    /// 第一次确认：一般情况直接执行；全选时改显示第二次确认。
    /// </summary>
    [RelayCommand]
    private async Task ConfirmUnfollowAsync()
    {
        if (IsBusy)
            return;

        var targets = Channels.Where(c => c.IsSelected).ToList();
        if (targets.Count == 0)
        {
            IsConfirmUnfollowVisible = false;
            IsConfirmUnfollowSecondVisible = false;
            StatusMessage = "没有已勾选的 UP。";
            return;
        }

        // 全选后取消关注：第一次确认通过后，再跳第二次确认
        if (IsAllSelected && !IsConfirmUnfollowSecondVisible)
        {
            IsConfirmUnfollowVisible = false;
            ConfirmSecondMessage =
                $"您已全选全部 {targets.Count} 个关注 UP。\n" +
                "再次确认：真的要全部取消关注吗？\n" +
                "此操作无法复原，需逐一手动重新关注。";
            IsConfirmUnfollowSecondVisible = true;
            return;
        }

        await ExecuteUnfollowAsync(targets);
    }

    /// <summary>第二次确认（全选路径）通过后执行取消关注。</summary>
    [RelayCommand]
    private async Task ConfirmUnfollowSecondAsync()
    {
        if (IsBusy)
            return;

        var targets = Channels.Where(c => c.IsSelected).ToList();
        if (targets.Count == 0)
        {
            IsConfirmUnfollowVisible = false;
            IsConfirmUnfollowSecondVisible = false;
            StatusMessage = "没有已勾选的 UP。";
            return;
        }

        await ExecuteUnfollowAsync(targets);
    }

    private async Task ExecuteUnfollowAsync(List<BilibiliFollowing> targets)
    {
        IsConfirmUnfollowVisible = false;
        IsConfirmUnfollowSecondVisible = false;
        ConfirmMessage = string.Empty;
        ConfirmSecondMessage = string.Empty;
        IsBusy = true;
        var success = 0;
        var failed = new List<string>();
        var abortedByRisk = false;

        try
        {
            for (var i = 0; i < targets.Count; i++)
            {
                var ch = targets[i];
                StatusMessage = $"取消关注中 ({i + 1}/{targets.Count})：{ch.Name}";
                try
                {
                    await _api.UnfollowAsync(ch.Mid);
                    Channels.Remove(ch);
                    success++;
                    // Slower pacing reduces -352 risk control on bulk unfollow.
                    await Task.Delay(800 + Random.Shared.Next(200, 600));
                }
                catch (Exception ex)
                {
                    failed.Add($"{ch.Name}: {ex.Message}");

                    // Consecutive risk-control hits: stop the batch to avoid more bans.
                    if (IsRiskControlError(ex.Message)
                        && failed.Count >= 2
                        && failed.TakeLast(2).All(f => IsRiskControlError(f)))
                    {
                        abortedByRisk = true;
                        var remaining = targets.Count - i - 1;
                        if (remaining > 0)
                            failed.Add($"已中止剩余 {remaining} 个（连续触发风控 -352）。");
                        break;
                    }
                }
            }

            TotalCount = Math.Max(0, TotalCount - success);
            if (TotalCount < Channels.Count)
                TotalCount = Channels.Count;

            ApplyFilter();
            RecalculateSelectedCount();

            if (failed.Count == 0)
            {
                StatusMessage = $"已成功取消关注 {success} 个 UP。目前剩余 {Channels.Count} 个。";
            }
            else if (abortedByRisk)
            {
                StatusMessage =
                    $"成功 {success} 个，失败/中止 {failed.Count} 条。\n" +
                    "B 站风控（-352）：请重新在浏览器导出完整 cookies.txt 并导入，" +
                    "稍后分批取消（例如每次 10 个）。\n" +
                    string.Join("\n", failed.Take(4));
            }
            else
            {
                StatusMessage =
                    $"成功 {success} 个，失败 {failed.Count} 个。\n" +
                    string.Join("\n", failed.Take(5));
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static bool IsRiskControlError(string message) =>
        message.Contains("-352", StringComparison.Ordinal)
        || message.Contains("风控", StringComparison.Ordinal);

    [RelayCommand]
    private void OpenSpace(BilibiliFollowing? channel)
    {
        if (channel is null || string.IsNullOrWhiteSpace(channel.SpaceUrl))
            return;
        try
        {
            LaunchSpace(channel.SpaceUrl);
        }
        catch (Exception ex)
        {
            StatusMessage = $"无法开启空间：{ex.Message}";
        }
    }

}
