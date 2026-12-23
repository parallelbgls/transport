namespace Transport.ModScanSim.UiTests
{
    /// <summary>
    ///     Machine-readable mirror of docs/ui-standard-modscansim.md (the repo's
    ///     first-hand fact source for the ModScan32/ModSim32 pixel standard,
    ///     extracted from C:\HermesWorkspace\screenshot and
    ///     independently re-measured by the orchestrator). Screenshots are
    ///     96 DPI / scale 1.00, so every pixel value below is 1:1 Avalonia DIP.
    ///     🔴 Do not restate numbers from memory — edit only together with the
    ///     fact-source document.
    /// </summary>
    public static class UiStandard
    {
        public const double Scale = 1.0;
        public const int ReferenceWindowWidth = 1424;
        public const int ReferenceWindowHeight = 744;

        public const int MenuBarHeight = 18;
        public const int ToolbarRowHeight = 22;
        public const int StatusBarHeight = 21;
        public const int MdiChildTitleHeight = 30;

        public const int ToolbarButtonWidth = 23;
        public const int ToolbarButtonHeight = 22;
        public const int ToolbarGroupGap = 8;
        public const int ToolbarRow1ButtonCount = 11;
        public const int ToolbarRow2ButtonCount = 8;
        public static readonly (int X0, int X1)[] ToolbarRow1Buttons =
        [
            (6, 28), (29, 51), (52, 74),
            (83, 105), (106, 128),
            (137, 159), (160, 182), (183, 205),
            (214, 236), (237, 259), (260, 282),
        ];
        public static readonly int[] ToolbarRow2ButtonX0 = [6, 29, 52, 75, 106, 129, 160, 183];

        public const int EditBoxAddressWidth = 64;
        public const int EditBoxAddressHeight = 24;
        public const int EditBoxLengthWidth = 64;
        public const int EditBoxLengthHeight = 24;
        public const int EditBoxDeviceIdWidth = 32;
        public const int EditBoxDeviceIdHeight = 24;
        public const int ComboBoxWidth = 199;
        public const int ComboBoxHeight = 23;
        public const int ComboBoxDropdownButtonWidth = 17;
        public const int CounterBoxWidth = 244;
        public const int CounterBoxHeight = 36;
        public const int ResetCtrsButtonWidth = 80;
        public const int ResetCtrsButtonHeight = 24;
        public const int EditRowPitch = 32;
        public const int PanelLabelInkHeight = 10;
        public const int CounterLinePitch = 16;

        public static readonly (int R, int G, int B) DataBackground = (192, 192, 192);
        public static readonly (int R, int G, int B) DataInk = (0, 0, 0);
        public static readonly (int R, int G, int B) WarningInk = (255, 0, 0);
        public static readonly (int R, int G, int B) MdiBackground = (171, 171, 171);
        public const int CharPitch = 8;

        public const int ModScanEntryPitch = 128;
        public const int ModScanLinePitch = 13;
        public const int ModScanEntriesPerRow = 9;
        public const int ModScanDataInkHeight = 9;
        public const string ModScanCellPattern = @"^\d{5}: <\d{5}>$";      // "40001: <00000>" (space after colon)
        public const string ModSimCellPattern = @"^\d{5}:<\d{5}>$";       // "40001:<00000>" (NO space)

        public const int ModSimEntryPitch = 144;
        public const int ModSimLinePitch = 16;
        public const int ModSimEntriesPerRow = 6;
        public const int ModSimDataInkHeight = 10;
        public const int ModSimDataBorderThickness = 1;

        public const int MenuTextInkHeight = 13;
        public const int TitleTextInkHeight = 12;
        public const int StatusTextInkHeight = 12;
        /// <summary>Any framework text rendering taller than this fails defect-1 acceptance.</summary>
        public const int MaxFrameworkInkHeight = 15;

        public const int StatusPanel2Width = 105;
        public const int StatusPanel3Width = 110;
        public const int StatusGripperWidth = 17;

        public const string ModScanWarning = "** Device NOT CONNECTED! **";
        public const string ModSimWarning = "* * * NOT CONNECTED! * * *";
    }
}
