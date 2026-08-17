namespace GoPresenter.Views
{
    public interface IViewProvider
    {
        System.Windows.UIElement? PreviewPanel { get; }
        System.Windows.UIElement? LivePanel { get; }
    }
}
