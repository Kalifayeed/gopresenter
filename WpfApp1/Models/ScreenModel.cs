namespace GoPresenter.Models
{
    /// <summary>
    /// Represents a display/monitor choice in the monitor configuration UI.
    /// </summary>
    public class ScreenModel
    {
        public string DeviceName { get; set; } = string.Empty;
        /// <summary>Stable monitor identity (survives \\.\DISPLAYn renumbering); empty for Auto/Disabled.</summary>
        public string DevicePath { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public bool IsPrimary { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }

        public override string ToString() => DisplayName;
    }
}
