using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lanhang.Core.Models;
using Lanhang.Core.Services;

namespace Lanhang.Desktop.ViewModels;

public sealed class ProfileFeedItem
{
    public string FeedId { get; init; } = "";
    public string Text { get; init; } = "";
    public string TimeText { get; init; } = "";
    public IReadOnlyList<string> MediaUrls { get; init; } = [];
    public string LikeNames { get; init; } = "";
    public int LikeCount { get; init; }
    public IReadOnlyList<ProfileCommentItem> Comments { get; init; } = [];
    public bool HasMedia => MediaUrls.Count > 0;
    public bool HasText => !string.IsNullOrWhiteSpace(Text);
    public bool HasLikes => LikeCount > 0;
    public bool HasComments => Comments.Count > 0;
    public string LikeSummary => string.IsNullOrWhiteSpace(LikeNames)
        ? $"{LikeCount} 人赞过"
        : LikeNames;
}

public sealed class ProfileCommentItem
{
    public string UserName { get; init; } = "同学";
    public string Body { get; init; } = "";
    public string TimeText { get; init; } = "";
}

/// <summary>指定用户的动态专页，按游标分页并展示完整正文、图片和互动信息。</summary>
public sealed partial class MomentUserPostsViewModel : ObservableObject
{
    private const int PageSize = 10;
    private readonly MomentsApi _moments;
    private readonly RceApi _rce;
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private string _userId = "";
    private string? _cursor;
    private CancellationTokenSource? _loadCts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private string? errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool isBusy;

    [ObservableProperty]
    private bool isLoadingMore;

    [ObservableProperty]
    private bool canLoadMore;

    [ObservableProperty]
    private string displayName = "同学";

    public MomentUserPostsViewModel(MomentsApi moments, RceApi rce)
    {
        _moments = moments;
        _rce = rce;
    }

    public ObservableCollection<ProfileFeedItem> Feeds { get; } = new();
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool ShowEmptyState => !IsBusy && !IsLoadingMore && Feeds.Count == 0 && !HasError;

    public async Task LoadAsync(string userId, string displayName)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;
        _userId = userId;
        _cursor = null;
        _seen.Clear();
        Feeds.Clear();
        CanLoadMore = false;
        ErrorMessage = null;
        DisplayName = displayName;
        IsBusy = true;
        try
        {
            await FetchNextPageAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = $"加载个人动态失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        var loadCts = _loadCts;
        if (!CanLoadMore || IsLoadingMore || loadCts is null) return;

        var ct = loadCts.Token;
        IsLoadingMore = true;
        ErrorMessage = null;
        try
        {
            await FetchNextPageAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = $"加载更多动态失败：{ex.Message}";
        }
        finally
        {
            IsLoadingMore = false;
        }
    }

    private async Task FetchNextPageAsync(CancellationToken ct)
    {
        var ids = await _moments.GetUserTimeLineAsync(_userId, _cursor, PageSize, ct);
        _cursor = ids.LastOrDefault() ?? _cursor;
        CanLoadMore = ids.Count >= PageSize;

        var freshIds = ids.Where(_seen.Add).ToList();
        if (freshIds.Count == 0)
        {
            CanLoadMore = false;
            return;
        }

        var feeds = (await _moments.GetFeedsAsync(freshIds, ct))
            .Where(feed => string.IsNullOrWhiteSpace(feed.UserId) || feed.UserId == _userId)
            .ToList();
        var peopleIds = feeds
            .SelectMany(feed => (feed.Likes ?? []).Select(like => like.UserId)
                .Concat((feed.Comments ?? []).SelectMany(comment => new[] { comment.UserId, comment.ReplyTo })))
            .OfType<string>()
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (peopleIds.Count > 0)
        {
            try
            {
                foreach (var person in await _rce.StaffsBatchAsync(peopleIds, ct))
                {
                    if (!string.IsNullOrWhiteSpace(person.Id) && !string.IsNullOrWhiteSpace(person.Name))
                    {
                        names[person.Id] = person.Name;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // 名字接口不可用时仍展示点赞和评论，用「同学」代替姓名。
            }
        }

        foreach (var feed in feeds)
        {
            var likes = feed.Likes ?? [];
            var comments = (feed.Comments ?? []).Select(comment => new ProfileCommentItem
            {
                UserName = names.GetValueOrDefault(comment.UserId ?? "", "同学"),
                Body = string.IsNullOrWhiteSpace(comment.ReplyTo)
                    ? comment.Content ?? ""
                    : $"回复 {names.GetValueOrDefault(comment.ReplyTo, "同学")}：{comment.Content}",
                TimeText = comment.CreateDt is { } createdAt
                    ? DateTimeOffset.FromUnixTimeMilliseconds(createdAt).ToLocalTime().ToString("MM-dd HH:mm")
                    : "",
            }).ToList();
            var createdAt = feed.Comments?.FirstOrDefault()?.CreateDt
                            ?? likes.FirstOrDefault()?.CreateDt ?? 0;

            Feeds.Add(new ProfileFeedItem
            {
                FeedId = feed.FeedId ?? "",
                Text = FeedContentParser.Text(feed.Content),
                TimeText = createdAt > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(createdAt).ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                    : "",
                MediaUrls = FeedContentParser.Media(feed.Content),
                LikeNames = string.Join("、", likes
                    .Select(like => names.GetValueOrDefault(like.UserId ?? "", "同学"))
                    .Where(name => !string.IsNullOrWhiteSpace(name))),
                LikeCount = likes.Count > 0 ? likes.Count : feed.LikeCount ?? 0,
                Comments = comments,
            });
        }
    }

    public void CancelPendingOperations() => _loadCts?.Cancel();
}
