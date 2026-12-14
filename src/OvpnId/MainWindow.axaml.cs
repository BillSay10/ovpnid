using System;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OvpnId.KeePassXc;
using OvpnId.Localization;
using OvpnId.OpenVpn;
using OvpnId.Settings;

namespace OvpnId;

public partial class MainWindow : Window
{
    public static readonly StyledProperty<bool> IsConnectingProperty =
        AvaloniaProperty.Register<MainWindow, bool>(nameof(IsConnecting));

    public static readonly StyledProperty<bool> IsConnectedProperty =
        AvaloniaProperty.Register<MainWindow, bool>(nameof(IsConnected));

    public static readonly StyledProperty<bool> IsIdleProperty =
        AvaloniaProperty.Register<MainWindow, bool>(nameof(IsIdle), true);

    public static readonly StyledProperty<bool> HasProfileProperty =
        AvaloniaProperty.Register<MainWindow, bool>(nameof(HasProfile));

    private readonly TrayIcon _tray;
    private readonly NativeMenuItem _toggleMenuItem = new(Strings.Connect);
    private ConnectionStatus _status = ConnectionStatus.Disconnected;
    private bool _trayDisposed;
    private OpenVpnSession? _session;
    private CancellationTokenSource? _connectCancellation;
    private bool _starting;
    private bool _closed;
    private bool _exitRequested;
    private bool _exitPromptOpen;

    public bool IsConnecting
    {
        get => GetValue(IsConnectingProperty);
        private set => SetValue(IsConnectingProperty, value);
    }

    public bool IsConnected
    {
        get => GetValue(IsConnectedProperty);
        private set => SetValue(IsConnectedProperty, value);
    }

    public bool IsIdle
    {
        get => GetValue(IsIdleProperty);
        private set => SetValue(IsIdleProperty, value);
    }

    public bool HasProfile
    {
        get => GetValue(HasProfileProperty);
        private set => SetValue(HasProfileProperty, value);
    }
    private const int ExpandedJournalLines = 10;
    private const double HorizontalScrollBarAllowance = 16;
    private double _expandedHeight = 420;

    public MainWindow()
    {
        InitializeComponent();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowDecorationMarginProperty)
                ApplyTitleBarMargin();
        };
        ApplyTitleBarMargin();
        _tray = CreateTrayIcon();
        LoadConnections();
        SetStatus(ConnectionStatus.Disconnected);
        if (!ReadJournalExpanded())
        {
            LogBox.IsVisible = false;
            JournalChevron.Text = "▸";
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);

        if (!e.Cancel && !_exitRequested && e.CloseReason is not (WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown))
        {
            e.Cancel = true;
            Hide();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        var session = _session;
        _session = null;
        if (session is not null)
            _ = StopSessionAsync(session);

        base.OnClosed(e);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        UpdateLayout();
        if (!LogBox.IsVisible)
            CollapseJournal();
        else
        {
            FitExpandedJournal();
            ScheduleScrollLogToBottom();
        }
    }

    private void LoadConnections()
    {
        try
        {
            var connections = SettingsStore.LoadProfiles();
            ConnectionBox.ItemsSource = connections;
            if (connections.Count == 0)
            {
                EntryPathText.Text = "—";
                HasProfile = false;
                return;
            }

            ConnectionBox.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            EntryPathText.Text = "—";
            HasProfile = false;
            SetStatus(ConnectionStatus.Error);
            AppendLog(ex.Message);
        }
    }

    private void OnConnectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ConnectionBox.SelectedItem is VpnConnection connection)
            EntryPathText.Text = string.IsNullOrEmpty(connection.KeePassEntryPath) ? "—" : connection.KeePassEntryPath;
        else
            EntryPathText.Text = "—";

        HasProfile = ConnectionBox.SelectedItem is VpnConnection;
    }

    private async void OnConnectClick(object? sender, RoutedEventArgs e)
    {
        if (IsConnected)
        {
            await DisconnectActiveSessionAsync();
            return;
        }

        if (IsConnecting)
        {
            if (_status == ConnectionStatus.Disconnecting)
                return;

            _connectCancellation?.Cancel();
            if (!_starting && _session is not null)
                await DisconnectActiveSessionAsync();
            return;
        }

        if (ConnectionBox.SelectedItem is not VpnConnection connection)
            return;

        if (string.IsNullOrEmpty(connection.KeePassEntryPath))
        {
            EntryPathText.Text = "—";
            SetStatus(ConnectionStatus.Error);
            AppendLog(string.Format(Strings.MissingKeePassPath, connection.Profile));
            return;
        }

        if (string.IsNullOrEmpty(connection.ConfigPath))
        {
            SetStatus(ConnectionStatus.Error);
            AppendLog(Strings.MissingProfilePath);
            return;
        }

        _connectCancellation?.Dispose();
        _connectCancellation = new CancellationTokenSource();
        var cancellation = _connectCancellation.Token;
        SetStatus(ConnectionStatus.WaitingForKeePass);
        LogBox.Text = "";
        _starting = true;
        try
        {
            var credentials = await KeePassXcClient.GetCredentialsAsync(connection.KeePassEntryPath, cancellation);
            if (_closed || cancellation.IsCancellationRequested)
                return;

            SetStatus(ConnectionStatus.Connecting);
            var session = new OpenVpnSession();
            session.LogLine += OnSessionLog;
            session.StateChanged += OnSessionState;
            _session = session;
            await session.StartAsync(connection.ConfigPath, credentials.Login, credentials.Password, credentials.Totp, cancellation);
            if (_closed)
                return;
        }
        catch (OperationCanceledException)
        {
            if (_closed)
                return;

            SetStatus(ConnectionStatus.Disconnected);
            EndSession();
        }
        catch (Exception ex)
        {
            if (_closed)
                return;

            SetStatus(ConnectionStatus.Error);
            AppendLog(ex.Message);
            EndSession();
        }
        finally
        {
            _starting = false;
        }
    }

    private async Task DisconnectActiveSessionAsync()
    {
        var active = _session;
        if (active is null)
            return;

        SetStatus(ConnectionStatus.Disconnecting);
        try
        {
            await active.DisconnectAsync();
        }
        catch (Exception ex)
        {
            if (_closed)
                return;

            SetStatus(ConnectionStatus.Error);
            AppendLog(ex.Message);
            EndSession();
        }
    }

    private void OnSessionLog(string line)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_closed)
                AppendLog(line);
        });
    }

    private void OnSessionState(ConnectionStatus state)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed || _session is null)
                return;

            SetStatus(state);
            if (state is ConnectionStatus.Disconnected or ConnectionStatus.Error)
                EndSession();
        });
    }

    private void EndSession()
    {
        var session = _session;
        _session = null;
        session?.Dispose();
        _connectCancellation?.Dispose();
        _connectCancellation = null;
    }

    private void AppendLog(string line)
    {
        if (line.Length == 0)
            return;

        var text = LogBox.Text ?? "";
        var start = LogBox.SelectionStart;
        var end = LogBox.SelectionEnd;
        var selected = start != end;
        var follow = !selected && IsLogAtBottom();

        LogBox.Text = text.Length == 0 ? line : text + "\n" + line;
        if (selected)
        {
            LogBox.SelectionStart = start;
            LogBox.SelectionEnd = end;
            return;
        }

        if (follow)
            ScheduleScrollLogToBottom();
    }

    private TrayIcon CreateTrayIcon()
    {
        var open = new NativeMenuItem(Strings.Open);
        open.Click += (_, _) => ShowFromTray();
        _toggleMenuItem.Click += (_, _) => OnConnectClick(null, new RoutedEventArgs());
        var exit = new NativeMenuItem(Strings.Exit);
        exit.Click += (_, _) => _ = ExitApplicationAsync();

        var tray = new TrayIcon
        {
            ToolTipText = string.Format(Strings.TrayTooltip, Strings.Disconnected),
            Menu = new NativeMenu
            {
                _toggleMenuItem,
                open,
                new NativeMenuItemSeparator(),
                exit,
            },
        };
        tray.Clicked += (_, _) => ShowFromTray();
        TrayIcon.SetIcons(Application.Current!, new TrayIcons { tray });
        return tray;
    }

    private void OnHideClick(object? sender, RoutedEventArgs e) => Hide();

    private void OnExitClick(object? sender, RoutedEventArgs e) => _ = ExitApplicationAsync();

    private void ApplyTitleBarMargin()
    {
        if (TitleBar is null)
            return;

        var decoration = WindowDecorationMargin;
        var right = decoration.Right > 0 ? decoration.Right : 46;
        TitleBar.Margin = new Thickness(decoration.Left, 0, right, 0);
    }

    private double TitleBarSlotHeight() => TitleBar.Bounds.Height + TitleBar.Margin.Top + TitleBar.Margin.Bottom;

    private async Task ExitApplicationAsync()
    {
        if (_exitPromptOpen)
            return;

        if (_status == ConnectionStatus.Connected)
        {
            if (!IsVisible || WindowState == WindowState.Minimized)
                ShowFromTray();

            _exitPromptOpen = true;
            bool confirmed;
            try
            {
                confirmed = await new ExitConfirmWindow().ShowDialog<bool>(this);
            }
            finally
            {
                _exitPromptOpen = false;
            }

            if (!confirmed)
                return;
        }

        _exitRequested = true;
        if (!_trayDisposed)
        {
            _trayDisposed = true;
            _tray.IsVisible = false;
            _tray.Dispose();
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
        else
            Close();
    }

    internal void ShowFromTray()
    {
        if (!IsVisible)
            Show();

        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Topmost = true;
        Activate();
        Topmost = false;
        Focus();
    }

    private void SetStatus(ConnectionStatus status)
    {
        _status = status;
        StatusText.Text = UiText.Status(status);
        IsConnected = status == ConnectionStatus.Connected;
        IsConnecting = status is not (ConnectionStatus.Connected or ConnectionStatus.Error or ConnectionStatus.Disconnected);
        IsIdle = !IsConnected && !IsConnecting;
        StatusDot.Classes.Set("connected", IsConnected);
        StatusDot.Classes.Set("error", status == ConnectionStatus.Error);
        StatusDot.Classes.Set("connecting", IsConnecting);
        if (_trayDisposed)
            return;

        _toggleMenuItem.Header = IsConnected ? Strings.Disconnect : IsConnecting ? Strings.Cancel : Strings.Connect;
        _tray.ToolTipText = string.Format(Strings.TrayTooltip, StatusText.Text);
        _tray.Icon = TrayStatusIcon.For(status);
    }

    private void OnJournalClick(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (LogBox.IsVisible)
            CollapseJournal();
        else
            ExpandJournal();
    }

    private void CollapseJournal()
    {
        _expandedHeight = Height;
        LogBox.IsVisible = false;
        JournalChevron.Text = "▸";
        var client = TitleBarSlotHeight()
            + HeaderPanel.Bounds.Height
            + HeaderPanel.Margin.Bottom
            + HideButton.Margin.Top
            + HideButton.Bounds.Height
            + RootPanel.Margin.Top
            + RootPanel.Margin.Bottom;
        var chrome = Math.Max(0, Height - ClientSize.Height);
        var collapsed = client + chrome;
        MinHeight = 0;
        Height = collapsed;
        MinHeight = collapsed;
    }

    private void ExpandJournal()
    {
        LogBox.IsVisible = true;
        JournalChevron.Text = "▾";
        FitExpandedJournal();
        ScheduleScrollLogToBottom();
    }

    private void FitExpandedJournal()
    {
        var target = Math.Max(_expandedHeight, HeightForJournalLines(ExpandedJournalLines));
        MinHeight = 420;
        Height = Math.Max(target, MinHeight);
        UpdateLayout();
    }

    private double HeightForJournalLines(int lines)
    {
        var typeface = new Typeface(LogBox.FontFamily, LogBox.FontStyle, LogBox.FontWeight);
        var formatted = new FormattedText(
            "Ag",
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            typeface,
            LogBox.FontSize,
            Brushes.White);
        var logHeight = formatted.Height * lines
            + LogBox.Padding.Top + LogBox.Padding.Bottom
            + LogBox.BorderThickness.Top + LogBox.BorderThickness.Bottom
            + LogBox.Margin.Top + LogBox.Margin.Bottom
            + HorizontalScrollBarAllowance;
        var client = TitleBarSlotHeight()
            + HeaderPanel.Bounds.Height
            + HeaderPanel.Margin.Bottom
            + HideButton.Margin.Top
            + HideButton.Bounds.Height
            + RootPanel.Margin.Top
            + RootPanel.Margin.Bottom
            + logHeight;
        var chrome = Math.Max(0, Height - ClientSize.Height);
        return client + chrome;
    }

    private bool IsLogAtBottom()
    {
        if (LogBox.FindDescendantOfType<ScrollViewer>() is not { } scroll)
            return true;

        return scroll.Offset.Y + scroll.Viewport.Height >= scroll.Extent.Height - 4;
    }

    private void ScheduleScrollLogToBottom()
    {
        Dispatcher.UIThread.Post(ScrollLogToBottom, DispatcherPriority.Background);
    }

    private void ScrollLogToBottom()
    {
        if (!LogBox.IsVisible)
            return;

        if (LogBox.FindDescendantOfType<ScrollViewer>() is { } scroll)
            scroll.Offset = new Vector(0, scroll.Extent.Height);
    }

    private static bool ReadJournalExpanded()
    {
        try
        {
            return SettingsStore.Load().JournalExpanded;
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            return false;
        }
    }

    private void OnCopyLogClick(object? sender, RoutedEventArgs e) => LogBox.Copy();

    private void OnSelectAllLogClick(object? sender, RoutedEventArgs e) => LogBox.SelectAll();

    private static async Task StopSessionAsync(OpenVpnSession session)
    {
        try
        {
            await session.DisconnectAsync();
        }
        finally
        {
            session.Dispose();
        }
    }
}
