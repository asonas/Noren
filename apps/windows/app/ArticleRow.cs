using System.ComponentModel;
using Noren.Core;

namespace Noren;

public sealed partial class ArticleRow : INotifyPropertyChanged
{
    private static readonly Windows.Globalization.DateTimeFormatting.DateTimeFormatter dateFormat = new("year month day", new[] { "ja-JP" });
    internal Article Article { get; private set; }
    public string Title => Article.Title;
    public string Feed { get; private set; } = "";
    public string Date { get; private set; } = "";
    public double DotOpacity => Article.IsRead ? 0 : 1;
    public double TitleOpacity => Article.IsRead ? 0.6 : 1;
    public string AutomationName => $"{Title}、{Feed}、{Date}、{(Article.IsRead ? "既読" : "未読")}";
    public event PropertyChangedEventHandler? PropertyChanged;
    internal ArticleRow(Article article, string feed)
    {
        Article = article;
        Feed = feed;
        UpdateDate();
    }
    internal bool Set(Article article, string feed)
    {
        if (Article == article && Feed == feed) return false;
        Article = article;
        Feed = feed;
        UpdateDate();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        return true;
    }
    private void UpdateDate()
    {
        try { Date = dateFormat.Format(DateTimeOffset.FromUnixTimeSeconds((long)Article.PublishedAt).ToLocalTime()); }
        catch (ArgumentOutOfRangeException) { Date = ""; }
    }
}
