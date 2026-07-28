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
        public string  BackgroundColor     { get; set; } = "#000000";
        public string? BackgroundImagePath { get; set; }
        public string  FontFamily          { get; set; } = "Segoe UI";
        public double  FontSize            { get; set; } = 54;
        public string  FontColor           { get; set; } = "#FFFFFF";
        public bool    IsDefault           { get; set; } = false;

        public override string ToString() => Name;
    }
}
