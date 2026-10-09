namespace GoPresenter.Models
{
    /// <summary>
    /// View-layer representation of a presentation theme.
    /// Mirrors <see cref="GoPresenter.Data.ThemeDocument"/> but uses string Id
    /// for convenient UI use.
    /// </summary>
    public class Theme
    {
        public string  Id                  { get; set; } = string.Empty;   // ObjectId.ToString()
        public string  Name                { get; set; } = string.Empty;
        public string? BackgroundImagePath { get; set; }
        public bool    IsDefault           { get; set; } = false;

        /// <summary>Grid thumbnail of the background image. Bind with IsAsync.</summary>
        public System.Windows.Media.ImageSource? Thumbnail => GoPresenter.Helpers.Thumbnails.Load(BackgroundImagePath);

        public override string ToString() => Name;
    }
}
