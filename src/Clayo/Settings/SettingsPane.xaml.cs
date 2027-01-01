using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Rectangle = System.Windows.Shapes.Rectangle;
using CcxShell.Core;

namespace CcxShell;

/// <summary>
/// Clayo's settings, in the terminal side's place.
/// MainWindow shows and hides it; the sessions keep running behind it.
/// </summary>
public partial class SettingsPane : UserControl
{
    /// <summary>The × was pressed. MainWindow goes back to the session you were on.</summary>
    public event Action? CloseRequested;

    /// <summary>A status bar option changed. MainWindow saves it and redraws the header.</summary>
    public event Action<ClayoSettings>? SettingsChanged;

    /// <summary>Agents was picked. MainWindow opens the setup window.</summary>
    public event Action? SetupRequested;

    /// <summary>Update was pressed. MainWindow runs its sidebar Update button's path.</summary>
    public event Action? UpdateRequested;

    private ClayoSettings _settings = new();

    public SettingsPane()
    {
        InitializeComponent();
        foreach (var theme in Enum.GetValues<StatusTheme>())
            AddChoice(ThemeChoices, theme, theme.ToString());
        foreach (var step in ClayoSettings.ReserveSteps)
            AddChoice(ReserveSteps, step, step == 0 ? "Off" : $"{step}%");
        foreach (var theme in PageTheme.All)
            PageThemeCards.Children.Add(ThemeCard(theme));
        foreach (var kind in Enum.GetValues<VoiceModelKind>())
        {
            var button = new RadioButton { Style = (Style)FindResource("Segment"), GroupName = "VoiceModels", Tag = kind, Content = kind.ToString() };
            button.Click += Voice_Click;
            VoiceModels.Children.Add(button);
        }
        foreach (var language in CompactModel.Languages)
            VoiceLanguages.Items.Add(new ComboBoxItem { Content = language.Name, Tag = language.Code });
        BuildAskCards();
        Chevron(OwnChevron);
    }

    private void AddChoice(Panel group, object value, string label)
    {
        var button = new RadioButton { Style = (Style)FindResource("Segment"), GroupName = group.Name, Tag = value, Content = label };
        button.Click += Status_Click;
        group.Children.Add(button);
    }

    private static T Chosen<T>(Panel group) => (T)group.Children.OfType<RadioButton>().First(b => b.IsChecked == true).Tag;

    private static void Choose(Panel group, object value)
    {
        foreach (var b in group.Children.OfType<RadioButton>()) b.IsChecked = b.Tag.Equals(value);
    }

    /// <summary>
    /// Brings the pages up to date each time Settings opens: the login entry can be changed
    /// from the gear and island menus, or removed outside Clayo, while it was closed.
    /// </summary>
    public void Refresh(ClayoSettings settings, bool shotKeyTaken = false, Version? newer = null)
    {
        _settings = settings;
        HeaderSwitch.IsChecked = settings.StatusHeader;
        FooterSwitch.IsChecked = settings.StatusFooter;
        ModelTick.IsChecked = settings.StatusModel;
        BranchTick.IsChecked = settings.StatusBranch;
        ContextTick.IsChecked = settings.StatusContext;
        EffortTick.IsChecked = settings.StatusEffort;
        FiveHourTick.IsChecked = settings.StatusFiveHour;
        SevenDayTick.IsChecked = settings.StatusSevenDay;
        Choose(ThemeChoices, settings.Theme);
        Choose(ReserveSteps, settings.ReserveAt);
        ReserveFiveHourTick.IsChecked = settings.ReserveFiveHour;
        ReserveSevenDayTick.IsChecked = settings.ReserveSevenDay;
        ShowStatusPage();
        ShotKeySwitch.IsChecked = settings.ScreenshotHotkey;
        ShotOfferSwitch.IsChecked = settings.ScreenshotOffer;
        OfferSwitch.IsChecked = settings.OfferOtherAgent;
        ShowShots(shotKeyTaken);
        Choose(PageThemeCards, settings.PageThemeId);
        ShowGitHub();
        ShowVoice(_voiceKeyTaken);
        UpdateCheckSwitch.IsChecked = settings.UpdateCheck;
        UpdateCheckState.Text = settings.UpdateCheck ? "On" : "Off";
        ShowUpdate(newer);
        CodexConfirm.Visibility = Visibility.Collapsed;
        // A lone card starts open; with more, all start closed. Your own rules starts closed.
        _openCards.Clear();
        if (AskRules.Groups.Length == 1) _openCards.Add(AskRules.Groups[0].Id);
        _ownOpen = false;
        ShowSecurity();

        var startup = LoginStartup.ForThisUser();
        LoginSwitch.IsChecked = startup.IsOn;
        LoginSwitch.IsEnabled = startup.CanWrite;
        LoginRow.Cursor = startup.CanWrite ? Cursors.Hand : Cursors.Arrow;
        // A dev build shows what the installed Clayo set but never writes the Run key.
        LoginText.Text = startup.CanWrite
            ? "Clayo starts hidden; the island greets you."
            : "Clayo starts hidden; the island greets you. Only the installed Clayo can change this.";
        ShowLoginState();
    }

    private void ShowLoginState() => LoginState.Text = LoginSwitch.IsChecked == true ? "On" : "Off";

    private void LoginSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (Environment.ProcessPath is { } exe) LoginStartup.ForThisUser().Set(LoginSwitch.IsChecked == true, exe);
        ShowLoginState();
    }

    private void Status_Click(object sender, RoutedEventArgs e)
    {
        // With, so what the setup window chose is kept.
        _settings = _settings with
        {
            StatusHeader = HeaderSwitch.IsChecked == true,
            StatusFooter = FooterSwitch.IsChecked == true,
            StatusModel = ModelTick.IsChecked == true,
            StatusBranch = BranchTick.IsChecked == true,
            StatusContext = ContextTick.IsChecked == true,
            StatusEffort = EffortTick.IsChecked == true,
            StatusFiveHour = FiveHourTick.IsChecked == true,
            StatusSevenDay = SevenDayTick.IsChecked == true,
            ReserveAt = Chosen<int>(ReserveSteps),
            ReserveFiveHour = ReserveFiveHourTick.IsChecked == true,
            ReserveSevenDay = ReserveSevenDayTick.IsChecked == true,
            Theme = Chosen<StatusTheme>(ThemeChoices)
        };
        ShowStatusPage();
        SettingsChanged?.Invoke(_settings);
    }

    private void Shots_Click(object sender, RoutedEventArgs e)
    {
        _settings = _settings with
        {
            ScreenshotHotkey = ShotKeySwitch.IsChecked == true,
            ScreenshotOffer = ShotOfferSwitch.IsChecked == true,
            OfferOtherAgent = OfferSwitch.IsChecked == true,
        };
        SettingsChanged?.Invoke(_settings);
    }

    /// <summary>The switches' states, and whether Ctrl+Alt+S could be had. MainWindow calls it again after a change.</summary>
    public void ShowShots(bool shotKeyTaken)
    {
        ShotKeyState.Text = _settings.ScreenshotHotkey ? "On" : "Off";
        ShotOfferState.Text = _settings.ScreenshotOffer ? "On" : "Off";
        OfferState.Text = _settings.OfferOtherAgent ? "On" : "Off";
        ShotKeyText.Text = _settings.ScreenshotHotkey && shotKeyTaken
            ? "Another app has Ctrl+Alt+S, so the shortcut is off. Close that app's shortcut, then switch this off and on."
            : "Take a screenshot (Win+Shift+S), then press Ctrl+Alt+S: the island asks which session it is for.";
    }

    // ---- Voice: dictation, and the model it needs ----

    private VoiceSetup? _voice;
    private Action? _voiceUnload;
    private bool _voiceKeyTaken;

    /// <summary>MainWindow's model download, and how to let the model out of memory before Remove.</summary>
    public void Attach(VoiceSetup voice, Action unload)
    {
        _voice = voice;
        _voiceUnload = unload;
        voice.Changed += () => ShowVoice(_voiceKeyTaken);
    }

    /// <summary>Opens on the Voice page: the mic was pressed with no model here yet.</summary>
    public void GoToVoice() => NavVoice.IsChecked = true;

    private void Voice_Click(object sender, RoutedEventArgs e)
    {
        _settings = _settings with
        {
            Voice = VoiceSwitch.IsChecked == true,
            VoiceHotkey = VoiceKeySwitch.IsChecked == true,
            VoiceModel = Chosen<VoiceModelKind>(VoiceModels),
        };
        SettingsChanged?.Invoke(_settings);
    }

    private void VoiceLanguage_Changed(object sender, SelectionChangedEventArgs e)
    {
        // Also raised when ShowVoice selects it.
        if (VoiceLanguages.SelectedItem is not ComboBoxItem { Tag: string code }
            || code == CompactModel.Language(_settings.VoiceLanguage).Code) return;
        _settings = _settings with { VoiceLanguage = code };
        SettingsChanged?.Invoke(_settings);
    }

    private void VoiceModel_Click(object sender, RoutedEventArgs e)
    {
        if (_voice is not { } voice) return;
        if (voice.Downloading) voice.Cancel();
        else if (voice.Ready)
        {
            _voiceUnload?.Invoke();
            voice.Remove();
        }
        else voice.Start();
    }

    /// <summary>
    /// The Voice page as things stand: the switches, the model's download, and whether
    /// Ctrl+Alt+V could be had. MainWindow calls it again after a change, as for ShowShots.
    /// </summary>
    public void ShowVoice(bool keyTaken)
    {
        _voiceKeyTaken = keyTaken;
        VoiceSwitch.IsChecked = _settings.Voice;
        VoiceOnState.Text = _settings.Voice ? "On" : "Off";
        VoiceKeySwitch.IsChecked = _settings.VoiceHotkey;
        VoiceKeyState.Text = _settings.VoiceHotkey ? "On" : "Off";
        VoiceKeyText.Text = !_settings.Voice
            ? "From any app, once Voice input is on."
            : _settings.VoiceHotkey && keyTaken
                ? "Another app has Ctrl+Alt+V, so the shortcut is off. Close that app's shortcut, then switch this off and on."
                : "From any app: the island listens, and the text goes to the session you used last. Press again to stop, Esc to cancel.";

        Choose(VoiceModels, _settings.VoiceModel);
        var language = CompactModel.Language(_settings.VoiceLanguage);
        VoiceLanguages.SelectedItem = VoiceLanguages.Items.OfType<ComboBoxItem>().First(i => language.Code.Equals(i.Tag));
        bool compact = _settings.VoiceModel == VoiceModelKind.Compact && CompactEngine.Available;
        VoiceModels.Visibility = CompactEngine.Available ? Visibility.Visible : Visibility.Collapsed;
        VoiceLanguageRow.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        VoiceKindText.Text = compact
            ? "Light and quick. Over 70 languages, one at a time."
            : "Best accuracy. Detects your language.";

        if (_voice is not { } voice) return;
        static long Mb(long bytes) => bytes / (1024 * 1024);
        (VoiceModelButton.Content, VoiceModelText.Text) = voice switch
        {
            { Downloading: true } => ("Cancel", $"Downloading… {voice.Done * 100 / voice.Total}% ({Mb(voice.Done)} of {Mb(voice.Total)} MB). You can close Settings meanwhile."),
            { Ready: true } => ("Remove", $"Ready. {Mb(voice.Total)} MB on this PC; in memory only while you use voice."),
            { Error: { } error } => ("Try again", error),
            _ => ("Download", $"Needed once: {Mb(voice.Total)} MB. A download you cancel carries on from where it stopped."),
        };
    }

    // ---- Pages: a card per theme, with a small picture of it drawn from its own tokens ----

    private RadioButton ThemeCard(PageTheme theme)
    {
        var tokens = PageTheme.Tokens(theme.Id);
        var pictures = new StackPanel { Orientation = Orientation.Horizontal };
        pictures.Children.Add(ThemePicture(tokens, dark: false));
        pictures.Children.Add(ThemePicture(tokens, dark: true));

        var body = new StackPanel { Width = 210 };
        body.Children.Add(pictures);
        body.Children.Add(new TextBlock
        {
            Text = theme.Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimary"), Margin = new Thickness(0, 9, 0, 2)
        });
        body.Children.Add(new TextBlock { Text = theme.About, Style = (Style)FindResource("RowText"), TextWrapping = TextWrapping.Wrap });

        var card = new RadioButton { Style = (Style)FindResource("ThemeCard"), GroupName = PageThemeCards.Name, Tag = theme.Id, Content = body };
        AutomationProperties.SetName(card, $"{theme.Name}. {theme.About}");
        card.Click += PageTheme_Click;
        return card;
    }

    /// <summary>A title slide over a corner of a report, in one scheme: enough to tell the themes apart.</summary>
    private FrameworkElement ThemePicture(IReadOnlyDictionary<string, string> tokens, bool dark)
    {
        Brush B(string token) => PageTheme.Colour(tokens, token, dark) is { } hex
            ? (Brush)new BrushConverter().ConvertFromString(hex)!
            : Brushes.Transparent;
        var heading = new FontFamily(PageTheme.Value(tokens, "--font-heading").Replace("\"", ""));
        double radius = double.TryParse(PageTheme.Value(tokens, "--radius").Replace("px", ""), CultureInfo.InvariantCulture, out var px)
            ? Math.Min(px, 14) / 2.5 : 3;

        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        title.Children.Add(new TextBlock
        {
            Text = "Title", FontFamily = heading, FontSize = 13, FontWeight = FontWeights.Bold,
            Foreground = B("--title-text"), HorizontalAlignment = HorizontalAlignment.Center
        });
        title.Children.Add(new Rectangle { Width = 44, Height = 2, Fill = B("--title-muted"), Margin = new Thickness(0, 4, 0, 0) });
        var slide = new Grid { Height = 56, Background = B("--title-bg") };
        slide.Children.Add(title);
        slide.Children.Add(new Rectangle { Height = 4, VerticalAlignment = VerticalAlignment.Bottom, Fill = B("--slide-accent") });

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = "Report", FontFamily = heading, FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = B("--heading") });
        text.Children.Add(new Rectangle { Width = 34, Height = 2, Fill = B("--muted"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) });
        text.Children.Add(new Rectangle { Width = 22, Height = 2, Fill = B("--accent"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 3, 0, 0) });
        var bars = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var (token, height) in new[] { ("--c1", 24.0), ("--c2", 14.0), ("--c3", 19.0) })
            bars.Children.Add(new Rectangle { Width = 7, Height = height, Fill = B(token), Margin = new Thickness(2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom });
        var inside = new Grid();
        inside.Children.Add(text);
        inside.Children.Add(bars);
        var report = new Border
        {
            Background = B("--bg"), Padding = new Thickness(6),
            Child = new Border
            {
                Background = B("--surface"), BorderBrush = B("--border"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(radius), Padding = new Thickness(6, 5, 6, 5), Child = inside
            }
        };

        var both = new StackPanel { Width = 100 };
        both.Children.Add(slide);
        both.Children.Add(report);
        return new Border
        {
            BorderBrush = (Brush)FindResource("Hairline"), BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, dark ? 0 : 6, 0), Child = both
        };
    }

    private void PageTheme_Click(object sender, RoutedEventArgs e)
    {
        _settings = _settings with { PageThemeId = (string)((RadioButton)sender).Tag };
        SettingsChanged?.Invoke(_settings);
    }

    private void UpdateCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings = _settings with { UpdateCheck = UpdateCheckSwitch.IsChecked == true };
        UpdateCheckState.Text = _settings.UpdateCheck ? "On" : "Off";
        SettingsChanged?.Invoke(_settings);
    }

    /// <summary>
    /// This Clayo's version, and the newer one the last check found (null: none). MainWindow calls
    /// it after a check, and with waiting while Update waits for busy sessions: pressing again calls it off.
    /// </summary>
    public void ShowUpdate(Version? newer, bool waiting = false)
    {
        VersionTitle.Text = $"Clayo {Updater.Current.ToString(3)}";
        WhatsNew.Visibility = newer is null ? Visibility.Visible : Visibility.Collapsed;
        NewerText.Visibility = UpdateButton.Visibility = newer is null ? Visibility.Collapsed : Visibility.Visible;
        NewerText.Text = newer is null ? ""
            : waiting ? $"Clayo {newer.ToString(3)} installs as soon as no session is working."
            : $"Clayo {newer.ToString(3)} is out.";
        UpdateButton.Content = waiting ? "Call off" : "Update";
    }

    private void WhatsNew_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(Updater.ReleaseUrl(Updater.Current)) { UseShellExecute = true })?.Dispose();

    private void Update_Click(object sender, RoutedEventArgs e) => UpdateRequested?.Invoke();

    // The sign-in public links use. Disconnect deletes it here and
    // opens GitHub to revoke it. Links already made keep working.
    private void ShowGitHub()
    {
        var signedIn = GitHubSignIn.SignedIn();
        GitHubState.Text = signedIn
            ? "Signed in to the Clayo Pages app, which can reach your gists and nothing else. Disconnect signs out here and opens GitHub, where you can revoke it."
            : "Not signed in. Your first public link asks you to sign in to the Clayo Pages app, which can reach your gists and nothing else.";
        ForgetGitHub.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ForgetGitHub_Click(object sender, RoutedEventArgs e)
    {
        GitHubSignIn.Forget();
        Process.Start(new ProcessStartInfo(GitHubSignIn.AppsPage) { UseShellExecute = true })?.Dispose();
        ShowGitHub();
    }

    // A click anywhere on a row whose Tag is its switch flips the switch, as a click on a
    // label does, and runs the switch's own Click. A click on the switch itself is the
    // switch's own and must not count twice.
    private void SwitchRow_Click(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not CheckBox sw || !sw.IsEnabled || sw.IsMouseOver) return;
        sw.IsChecked = sw.IsChecked != true;
        sw.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, sw));
    }

    /// <summary>
    /// The switches' states and which ticks still mean something. A field whose every
    /// placement is off keeps its tick but greys out, and says why.
    /// </summary>
    private void ShowStatusPage()
    {
        bool head = _settings.StatusHeader, foot = _settings.StatusFooter;
        HeaderState.Text = head ? "On" : "Off";
        FooterState.Text = foot ? "On" : "Off";
        foreach (var tick in new[] { ModelTick, BranchTick, ContextTick, EffortTick }) tick.IsEnabled = head;
        foreach (var tick in new[] { FiveHourTick, SevenDayTick }) tick.IsEnabled = head || foot;
        WhyHead.Text = head ? "" : "Pane header is off";
        WhyFoot.Text = !foot && !head ? "Both placements are off"
                     : !foot ? "Shown in the pane header while the footer is off"
                     : "";
        // With no reserve there is nothing for the ticks to watch.
        ReserveFiveHourTick.IsEnabled = ReserveSevenDayTick.IsEnabled = _settings.ReserveAt > 0;
    }

    // ---------------------------------------------------------------- Security
    // A card per kind of action. Ticks and switches save at once, like the others.

    private readonly List<(AskGroup Group, Border Head, CheckBox Switch, TextBlock State, Button Chevron, Border Body)> _askCards = [];
    private readonly List<(AskGroup Group, AskRule Rule, CheckBox Tick, TextBlock Line, Border Claude, Border Codex)> _askRows = [];

    // Which cards are open, and Your own rules. Not saved: each time Settings opens, they start the same way.
    private readonly HashSet<string> _openCards = [];
    private bool _ownOpen;

    private void BuildAskCards()
    {
        foreach (var group in AskRules.Groups)
        {
            var sw = new CheckBox { Style = (Style)FindResource("Switch"), Tag = group.Id };
            AutomationProperties.SetName(sw, group.Title);
            sw.Click += GroupSwitch_Click;
            var state = new TextBlock { Style = (Style)FindResource("SwitchState"), Width = double.NaN };
            var chevron = Chevron(new Button { Margin = new(10, 0, 0, 0) });
            chevron.Click += (_, _) => ToggleCard(group.Id);
            var controls = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(controls, Dock.Right);
            controls.Children.Add(state);
            controls.Children.Add(sw);
            controls.Children.Add(chevron);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Style = (Style)FindResource("RowTitle"), Text = group.Title });
            text.Children.Add(new TextBlock { Style = (Style)FindResource("RowText"), Text = group.Line });
            var row = new DockPanel { Style = (Style)FindResource("Row"), Margin = new(16, 13, 10, 13) };
            row.Children.Add(new TextBlock { Style = (Style)FindResource("RowIcon"), Text = group.Icon });
            row.Children.Add(controls);
            row.Children.Add(text);
            // A click on the header opens or closes the card; one on its switch or chevron is theirs.
            var head = new Border
            {
                Style = (Style)FindResource("SwitchRow"), Child = row, BorderBrush = (Brush)FindResource("Hairline"),
                BorderThickness = new(0, _askCards.Count == 0 ? 0 : 1, 0, 0)
            };
            head.MouseLeftButtonUp += (_, _) => { if (!sw.IsMouseOver && !chevron.IsMouseOver) ToggleCard(group.Id); };

            var list = new StackPanel();
            AutomationProperties.SetName(list, $"{group.Title}: what it covers");
            foreach (var rule in group.Rules) list.Children.Add(AskRow(group, rule));
            var body = new Border
            {
                Child = list, Padding = new(8, 6, 8, 6),
                BorderBrush = (Brush)FindResource("Hairline"), BorderThickness = new(0, 1, 0, 0)
            };

            var card = new StackPanel();
            card.Children.Add(head);
            card.Children.Add(body);
            AskCards.Children.Add(card);
            _askCards.Add((group, head, sw, state, chevron, body));
        }
    }

    private UIElement AskRow(AskGroup group, AskRule rule)
    {
        var tick = new CheckBox { Style = (Style)FindResource("Tick"), Content = rule.Label, Tag = rule.Id };
        AutomationProperties.SetHelpText(tick, rule.Line);
        tick.Click += AskTick_Click;
        var line = new TextBlock
        {
            FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 11, Foreground = (Brush)FindResource("TextMuted"),
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new(2, 0, 12, 0)
        };
        Border cc = Chip("CC"), cx = Chip("CX");
        cx.Margin = new(4, 0, 0, 0);
        var chips = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0) };
        chips.Children.Add(cc);
        chips.Children.Add(cx);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(tick);
        Grid.SetColumn(line, 1);
        row.Children.Add(line);
        Grid.SetColumn(chips, 2);
        row.Children.Add(chips);
        _askRows.Add((group, rule, tick, line, cc, cx));
        return row;
    }

    private Border Chip(string agent) =>
        new() { Style = (Style)FindResource("AgentChip"), Child = new TextBlock { Text = agent, Padding = new(0, 2, 0, 2) } };

    // The button that opens and closes a card or Your own rules: a chevron, reached with Tab, pressed with Enter or Space.
    private Button Chevron(Button b)
    {
        b.Style = (Style)FindResource("QuietButton");
        b.BorderThickness = new(0);
        b.Padding = new(0);
        b.Width = b.Height = 28;
        b.FontFamily = (FontFamily)FindResource("Icons");
        b.FontSize = 10;
        b.Foreground = (Brush)FindResource("MutedAA");
        b.VerticalAlignment = VerticalAlignment.Center;
        b.FocusVisualStyle = (Style)FindResource("FocusRing");
        return b;
    }

    private static void ShowChevron(Button b, bool open, string what)
    {
        b.Content = open ? "" : "";
        AutomationProperties.SetName(b, $"{(open ? "Hide" : "Show")} {what}");
    }

    private void ShowSecurity()
    {
        var s = _settings;
        AgentsBox.Visibility = s.UseCodex ? Visibility.Visible : Visibility.Collapsed;
        ClaudeRow.Visibility = s.UseClaude ? Visibility.Visible : Visibility.Collapsed;
        CodexRow.BorderThickness = new(0, s.UseClaude ? 1 : 0, 0, 0);
        CodexRow.CornerRadius = s.UseClaude ? new(0, 0, 7, 7) : new(7);
        CodexSwitch.IsChecked = s.AlsoForCodex;
        CodexState.Text = s.AlsoForCodex ? "On" : "Off";
        CodexText.Text = s.AlsoForCodex
            ? "Applies to Codex outside Clayo too."
            : "Applies to Codex outside Clayo too. Turning it on asks you once.";
        AskLabel.Margin = new(0, s.UseCodex ? 22 : 0, 0, 8);

        for (int i = 0; i < _askCards.Count; i++)
        {
            var (group, head, sw, state, chevron, body) = _askCards[i];
            bool on = !s.IsGroupOff(group.Id), open = _openCards.Contains(group.Id), last = i == _askCards.Count - 1;
            int ticked = group.Rules.Count(r => !s.IsAskOff(r.Id));
            sw.IsChecked = on;
            state.Text = !on ? "Off" : ticked < group.Rules.Length ? $"On · {ticked} of {group.Rules.Length}" : "On";
            AutomationProperties.SetHelpText(sw, state.Text);
            ShowChevron(chevron, open, $"{group.Title} rules");
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            // Off: the list stays readable but can't be clicked, so you see what you'd get back.
            body.IsEnabled = on;
            head.CornerRadius = new(i == 0 ? 7 : 0, i == 0 ? 7 : 0, last && !open ? 7 : 0, last && !open ? 7 : 0);
        }

        bool codexOnly = s.UseCodex && !s.UseClaude;
        foreach (var (group, rule, tick, line, cc, cx) in _askRows)
        {
            bool on = !s.IsGroupOff(group.Id);
            bool yes = !s.IsAskOff(rule.Id);
            tick.IsChecked = yes;
            bool codexGets = yes && s.AlsoForCodex;
            line.Text = rule.Id != "api" ? rule.Line
                : codexOnly ? "every gh api call"
                : codexGets && s.UseCodex ? $"{rule.Line} · Codex: every gh api call"
                : rule.Line;
            cc.Visibility = s.UseClaude ? Visibility.Visible : Visibility.Collapsed;
            cx.Visibility = s.UseCodex ? Visibility.Visible : Visibility.Collapsed;
            cc.Opacity = on && yes ? 1 : 0.4;
            cx.Opacity = on && codexGets ? 1 : 0.4;
            line.Opacity = on ? 1 : 0.6;
            cc.ToolTip = yes ? "Claude: asks first" : "Claude: runs without asking";
            cx.ToolTip = !yes ? "Codex: runs without asking"
                : !codexGets ? "Codex: Also apply to Codex is off"
                : rule.Id == "api" ? "Codex: asks before every gh api call"
                : "Codex: asks first";
        }

        AskFoot.Text = AskRules.Groups.All(g => s.IsGroupOff(g.Id)) ? "Off. Only your own rules apply."
            : codexOnly && !s.AlsoForCodex ? "Codex asks once Also apply to Codex is on. Your own rules still apply."
            : "Applies to sessions you start from now on. Your own rules still apply.";
        ShowOwnRules();
    }

    private void ToggleCard(string id)
    {
        if (!_openCards.Remove(id)) _openCards.Add(id);
        ShowSecurity();
    }

    private void GroupSwitch_Click(object sender, RoutedEventArgs e)
    {
        var sw = (CheckBox)sender;
        _settings = _settings with { AskGroupsOn = Toggled(_settings.AskGroupsOn, (string)sw.Tag, sw.IsChecked == true) };
        ApplySecurity();
    }

    private void Codex_Click(object sender, RoutedEventArgs e)
    {
        if (CodexSwitch.IsChecked == true) { CodexSwitch.IsChecked = false; ShowConfirm(); return; }
        _settings = _settings with { AlsoForCodex = false };
        ApplySecurity();
    }

    private void AskTick_Click(object sender, RoutedEventArgs e)
    {
        var tick = (CheckBox)sender;
        _settings = _settings with { AskOff = Toggled(_settings.AskOff, (string)tick.Tag, tick.IsChecked != true) };
        ApplySecurity();
    }

    /// <summary>A comma list of ids, as AskOff and AskGroupsOn keep them, with id in it or not.</summary>
    private static string Toggled(string list, string id, bool listed)
    {
        var ids = list.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(x => x != id);
        if (listed) ids = ids.Append(id);
        return string.Join(",", ids.Order());
    }

    private void ApplySecurity()
    {
        ShowSecurity();
        SettingsChanged?.Invoke(_settings);
    }

    private void ShowConfirm()
    {
        CodexConfirm.Visibility = Visibility.Visible;
        ConfirmCancel.Focus();
    }

    private void ConfirmOk_Click(object sender, RoutedEventArgs e)
    {
        CodexConfirm.Visibility = Visibility.Collapsed;
        _settings = _settings with { AlsoForCodex = true };
        ApplySecurity();
        CodexSwitch.Focus();
    }

    private void ConfirmCancel_Click(object sender, RoutedEventArgs e) => CancelConfirm();

    /// <summary>Closes the Codex confirm if it is open, for Esc. False when there was none to close.</summary>
    public bool CancelConfirm()
    {
        if (CodexConfirm.Visibility != Visibility.Visible) return false;
        CodexConfirm.Visibility = Visibility.Collapsed;
        CodexSwitch.Focus();
        return true;
    }

    private void OwnHead_Click(object sender, MouseButtonEventArgs e)
    {
        if (!OwnChevron.IsMouseOver) OwnChevron_Click(sender, e);
    }

    private void OwnChevron_Click(object sender, RoutedEventArgs e)
    {
        _ownOpen = !_ownOpen;
        ShowOwnRules();
    }

    /// <summary>
    /// Your own rules, read each time the page shows and after a tick, for the notes.
    /// Never written: Open file is the one way to them.
    /// </summary>
    private void ShowOwnRules()
    {
        OwnList.Children.Clear();
        var agents = new List<(string Chip, string Name, OwnRules Rules)>();
        if (_settings.UseClaude)
            agents.Add(("CC", "Claude Code", OwnRulesReader.Claude(Path.Combine(StatusRelay.ClaudeConfigDir, "settings.json"), _settings)));
        if (_settings.UseCodex)
            agents.Add(("CX", "Codex", OwnRulesReader.Codex(AskRules.CodexHome, _settings)));

        // Closed, the header says how many: "Claude 12 · Codex 3", or None.
        OwnCounts.Text = agents.All(a => a.Rules.Rules.Count == 0) ? "None"
            : string.Join(" · ", agents.Select(a => $"{a.Name.Split(' ')[0]} {a.Rules.Rules.Count}"));
        OwnBody.Visibility = _ownOpen ? Visibility.Visible : Visibility.Collapsed;
        OwnHead.CornerRadius = _ownOpen ? new(7, 7, 0, 0) : new(7);
        ShowChevron(OwnChevron, _ownOpen, "your own rules");

        foreach (var (chip, name, own) in agents)
        {
            var head = new DockPanel { Margin = new(16, 10, 16, 10) };
            if (own.File is { } file)
            {
                var link = new Hyperlink(new Run("Open file")) { Foreground = new SolidColorBrush(Color.FromRgb(0xE3, 0x9A, 0x7E)) };
                link.Click += (_, _) => OpenFile(file);
                var open = new TextBlock(link) { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(open, Dock.Right);
                head.Children.Add(open);
            }
            var label = Chip(chip);
            label.Margin = new(0, 0, 10, 0);
            head.Children.Add(label);
            head.Children.Add(new TextBlock { Text = name, Style = (Style)FindResource("RowTitle"), VerticalAlignment = VerticalAlignment.Center });

            var body = new StackPanel { Margin = new(0, 4, 0, 4) };
            if (own.Problem is { } problem)
                body.Children.Add(new TextBlock { Text = problem, Style = (Style)FindResource("RowText"), Margin = new(16, 2, 16, 6) });
            foreach (var rule in own.Rules) body.Children.Add(OwnRow(rule));

            var section = new StackPanel();
            section.Children.Add(new Border
            {
                Child = head, BorderBrush = (Brush)FindResource("Hairline"),
                BorderThickness = new(0, OwnList.Children.Count == 0 ? 0 : 1, 0, 1)
            });
            section.Children.Add(body);
            OwnList.Children.Add(section);
        }
    }

    private UIElement OwnRow(OwnRule rule)
    {
        // In the status colours: allow green, ask and prompt blue, deny and forbidden red.
        var (fg, bg) = rule.Decision switch
        {
            "allow" => ("#9FD3B1", "#246BBF8A"),
            "deny" or "forbidden" => ("#EC9C99", "#29D2605F"),
            _ => ("#9CCBEF", "#295AA9E6"),
        };
        var row = new Grid { Margin = new(16, 3, 16, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new Border
        {
            CornerRadius = new(4), Background = (Brush)new BrushConverter().ConvertFromString(bg)!,
            VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0),
            Child = new TextBlock
            {
                Text = rule.Decision, FontSize = 10.5, FontWeight = FontWeights.SemiBold, LineHeight = 18,
                TextAlignment = TextAlignment.Center, Foreground = (Brush)new BrushConverter().ConvertFromString(fg)!
            }
        });
        var text = new TextBlock
        {
            Text = rule.Rule, FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 11.5,
            Foreground = (Brush)FindResource("TextPrimary"), TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, ToolTip = rule.Rule
        };
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        var note = new TextBlock
        {
            Text = rule.Note, FontSize = 11, Foreground = (Brush)FindResource("NeedsInput"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0)
        };
        Grid.SetColumn(note, 2);
        row.Children.Add(note);
        return row;
    }

    // An agent's own file, in whatever opens it. A .rules file often has no app, so then Explorer shows it.
    private static void OpenFile(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose(); }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        // Checked fires while InitializeComponent is still building the pages.
        if (PageGeneral is null || PageStatus is null || PageSecurity is null || PageIsland is null || PagePages is null || PageVoice is null) return;
        PageGeneral.Visibility = NavGeneral.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageStatus.Visibility = NavStatus.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSecurity.Visibility = NavSecurity.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageIsland.Visibility = NavIsland.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PagePages.Visibility = NavPages.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageVoice.Visibility = NavVoice.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Opens setup, then puts the check back on the page still showing.</summary>
    private void Agents_Checked(object sender, RoutedEventArgs e)
    {
        (PageStatus.IsVisible ? NavStatus : PageSecurity.IsVisible ? NavSecurity : PageIsland.IsVisible ? NavIsland : PagePages.IsVisible ? NavPages : PageVoice.IsVisible ? NavVoice : NavGeneral).IsChecked = true;
        SetupRequested?.Invoke();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
