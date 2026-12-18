using System;
using Lanhang.Desktop.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 单条动态详情。
///
/// 时间线卡片已经把正文/图/赞/评论全展开了，详情页的价值是**不被打断**：
/// 在看某一条时不必滚回列表，评论发完就地刷新这一条。
/// </summary>
public sealed partial class MomentDetailDialog : ContentDialog
{
    private readonly MomentsViewModel _moments;

    public MomentDetailDialog(MomentFeedItem item, MomentsViewModel moments)
    {
        Item = item;
        _moments = moments;

        InitializeComponent();
    }

    public MomentFeedItem Item { get; }

    private async void OnSendCommentClick(object sender, RoutedEventArgs e)
    {
        var text = CommentBox.Text?.Trim() ?? "";
        if (text.Length == 0) return;

        await _moments.AddCommentCommand.ExecuteAsync(
            new MomentsViewModel.AddCommentRequest(Item.FeedId, text));

        CommentBox.Text = "";
        Hide();
    }

    private async void OnLikeClick(object sender, RoutedEventArgs e)
    {
        await _moments.ToggleLikeCommand.ExecuteAsync(Item);
    }

    /// <summary>点图 → 大图查看器（同一动态的多图可左右翻页，← → 切换，Esc 关闭）</summary>
    private void OnImageTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string url }) return;
        if (Item.MediaUrls.Count == 0) return;

        // 找出点的是这组图里的第几张，翻页从它开始
        var index = 0;
        for (var i = 0; i < Item.MediaUrls.Count; i++)
        {
            if (Item.MediaUrls[i] == url)
            {
                index = i;
                break;
            }
        }

        new ImageViewerWindow(Item.MediaUrls, index).Activate();
    }
}
