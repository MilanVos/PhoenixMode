using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Discord;
using Discord.WebSocket;
using DiscordRPC;
using Microsoft.Win32;
using Color = System.Windows.Media.Color;
using Button = System.Windows.Controls.Button;

namespace PhoenixMode;

public partial class MainWindow : Window
{
    private static readonly string DiscordBotToken = LoadBotConfig("botToken", "");
    private static readonly ulong DiscordChannelId = ulong.Parse(LoadBotConfig("channelId", "0"));
    private const string DiscordApplicationId = "1351966687477366836";
    private const decimal FixedHourlyRate = 10m;

    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _stopwatch;
    private readonly ObservableCollection<string> _logEntries;
    private readonly List<Session> _sessions;
    private bool _isDevModeActive;
    private decimal _totalEarned;
    private DiscordSocketClient? _discordClient;
    private bool _discordConnected;
    private ulong? _lastDiscordMessageId;
    private int _discordUpdateCounter;
    private DiscordRpcClient? _rpcClient;
    private string _currentProjectTitle = string.Empty;
    private string _currentDeveloperName = string.Empty;
    private DateTime _sessionStartTime;
    private bool _isEnglish;

    private static readonly SolidColorBrush ActiveGreen = new(Color.FromRgb(0x22, 0xC5, 0x5E));
    private static readonly SolidColorBrush StopRed = new(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly SolidColorBrush InactiveGray = new(Color.FromRgb(0x6B, 0x6B, 0x85));
    private static readonly SolidColorBrush DiscordBlurple = new(Color.FromRgb(0x58, 0x65, 0xF2));

    public MainWindow()
    {
        InitializeComponent();
        _stopwatch = new Stopwatch();
        _logEntries = new ObservableCollection<string>();
        _sessions = new List<Session>();
        LogList.ItemsSource = _logEntries;
        _isDevModeActive = false;
        _totalEarned = 0m;

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _timer.Tick += Timer_Tick;

        EnsureRpcClient();
        SetRpcIdlePresence();

        ApplyLanguage();
    }

    private string T(string nl, string en) => _isEnglish ? en : nl;

    private static string LoadBotConfig(string key, string defaultValue)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "botconfig.json");
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty(key, out var element))
                    return element.GetString() ?? defaultValue;
            }
        }
        catch { }
        return defaultValue;
    }

    public void SetDeveloperName(string name)
    {
        DeveloperNameInput.Text = name;
    }

    private void LogoutButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isDevModeActive)
        {
            var msg = T("Je bent nog in een actieve sessie. Toch uitloggen?",
                        "You are still in an active session. Log out anyway?");
            var result = MessageBox.Show(msg, T("Uitloggen", "Logout"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes)
                return;
        }

        App.ClearSavedLogin();
        var exePath = Environment.ProcessPath;
        if (exePath != null)
            System.Diagnostics.Process.Start(exePath);
        Application.Current.Shutdown();
    }

    private void LanguageToggle_Click(object sender, RoutedEventArgs e)
    {
        _isEnglish = !_isEnglish;
        ApplyLanguage();
    }

    private void ApplyLanguage()
    {
        LanguageToggle.Content = _isEnglish ? "NL" : "EN";

        DeveloperNameLabel.Text = T("ONTWIKKELAAR (DISCORD) *", "DEVELOPER (DISCORD) *");
        ProjectTitleLabel.Text = T("PROJECTTITEL *", "PROJECT TITLE *");
        HourlyRateLabel.Text = T("UURTARIEF", "HOURLY RATE");
        HourlyRateValue.Text = T("€ 10,00 / uur (vast)", "€ 10.00 / hour (fixed)");
        DescriptionLabel.Text = T("BESCHRIJVING (BIJ STOPPEN)", "DESCRIPTION (ON STOP)");
        DiscordBotLabel.Text = T("DISCORD BOT", "DISCORD BOT");
        DiscordInfoText.Text = T(
            "Berichten worden automatisch naar het ingestelde kanaal gestuurd.",
            "Messages are sent automatically to the configured channel.");
        TotalEarnedLabel.Text = T("TOTAAL VERDIEND", "TOTAL EARNED");
        SessionHistoryLabel.Text = T("SESSIE GESCHIEDENIS", "SESSION HISTORY");

        DevModeButton.Content = _isDevModeActive
            ? "STOP DEVELOPMENT MODE"
            : "START DEVELOPMENT MODE";
        ReceiptButton.Content = T("BON OPSLAAN", "SAVE RECEIPT");
        PrintButton.Content = T("BON PRINTEN", "PRINT RECEIPT");
        LogoutButton.Content = T("LOG UIT", "LOGOUT");
        DiscordConnectButton.Content = _discordConnected
            ? T("VERBREKEN", "DISCONNECT")
            : T("VERBINDEN", "CONNECT");

        StatusText.Text = _isDevModeActive ? T("Actief", "Active") : T("Inactief", "Inactive");
        UpdateDiscordStatus(_discordConnected, _discordConnected
            ? (_discordClient?.CurrentUser?.Username ?? T("onbekend", "unknown"))
            : T("Niet verbonden", "Not connected"));
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        UpdateTimerDisplay();
        UpdateCurrentAmount();

        _discordUpdateCounter++;
        if (_discordUpdateCounter >= 150)
        {
            _discordUpdateCounter = 0;
            _ = UpdateDiscordRunningEmbed();
        }
    }

    private async void DevModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isDevModeActive)
            await StartDevMode();
        else
            await StopDevMode();
    }

    private async Task StartDevMode()
    {
        var devName = DeveloperNameInput.Text.Trim();
        if (string.IsNullOrEmpty(devName))
        {
            ShowValidation(T("Vul een ontwikkelaar naam in om te starten.", "Enter a developer name to start."));
            DeveloperNameInput.Focus();
            return;
        }

        var title = ProjectTitleInput.Text.Trim();
        if (string.IsNullOrEmpty(title))
        {
            ShowValidation(T("Vul een projecttitel in om te starten.", "Enter a project title to start."));
            ProjectTitleInput.Focus();
            return;
        }

        HideValidation();

        _isDevModeActive = true;
        _currentProjectTitle = title;
        _currentDeveloperName = devName;
        _sessionStartTime = DateTime.Now;
        _stopwatch.Restart();
        _timer.Start();

        DevModeButton.Content = "STOP DEVELOPMENT MODE";
        DevModeButton.Background = StopRed;
        StatusDot.Fill = ActiveGreen;
        StatusText.Text = T("Actief", "Active");
        StatusText.Foreground = ActiveGreen;

        DeveloperNameInput.IsEnabled = false;
        ProjectTitleInput.IsEnabled = false;
        DescriptionInput.IsEnabled = true;
        DescriptionInput.Text = string.Empty;
        DescriptionInput.Focus();

        _logEntries.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {T("Sessie gestart", "Session started")}: {devName} - {title}");

        SetRpcPresence(_currentDeveloperName, _currentProjectTitle, _sessionStartTime);

        var embed = new EmbedBuilder()
            .WithTitle(T("Development Mode Gestart", "Development Mode Started"))
            .WithDescription($"**{title}**")
            .WithColor(new Discord.Color(0x22, 0xC5, 0x5E))
            .AddField(T("Ontwikkelaar", "Developer"), devName, true)
            .AddField(T("Project", "Project"), title, true)
            .AddField(T("Tarief", "Rate"), $"{FormatCurrency(FixedHourlyRate)}/{T("uur", "hr")}", true)
            .AddField(T("Begonnen om", "Started at"), $"{_sessionStartTime:HH:mm:ss}", true)
            .AddField(T("Verdiend tot nu", "Earned so far"), FormatCurrency(0m), true)
            .WithCurrentTimestamp()
            .Build();

        _lastDiscordMessageId = await SendDiscordEmbed(embed);
    }

    private async Task StopDevMode()
    {
        _isDevModeActive = false;
        _stopwatch.Stop();
        _timer.Stop();
        ClearRpcPresence();

        var elapsed = _stopwatch.Elapsed;
        var earned = CalculateAmount(elapsed, FixedHourlyRate);

        var description = DescriptionInput.Text.Trim();
        if (string.IsNullOrEmpty(description))
            description = T("Geen beschrijving opgegeven", "No description provided");

        _totalEarned += earned;

        var session = new Session
        {
            DeveloperName = _currentDeveloperName,
            ProjectTitle = _currentProjectTitle,
            StartTime = _sessionStartTime,
            EndTime = DateTime.Now,
            HourlyRate = FixedHourlyRate,
            Description = description
        };
        _sessions.Add(session);

        _logEntries.Insert(0,
            $"[{session.EndTime:dd-MM-yyyy HH:mm:ss}] {_currentDeveloperName} - {session.ProjectTitle}\n" +
            $"  {T("Duur", "Duration"),-8}: {FormatTimeSpan(elapsed)}\n" +
            $"  {T("Tarief", "Rate"),-8}: {FormatCurrency(FixedHourlyRate)}\n" +
            $"  {T("Bedrag", "Amount"),-8}: {FormatCurrency(earned)}\n" +
            $"  {T("Info", "Info"),-8}: {description}\n");

        UpdateTimerDisplay();
        UpdateCurrentAmount();
        UpdateTotalEarned();

        if (_lastDiscordMessageId.HasValue)
        {
            await DeleteDiscordMessage(_lastDiscordMessageId.Value);
            _lastDiscordMessageId = null;
        }

        var stopEmbed = new EmbedBuilder()
            .WithTitle(T("Sessie Beëindigd", "Session Ended"))
            .WithDescription($"**{_currentDeveloperName}** - **{session.ProjectTitle}**")
            .WithColor(new Discord.Color(0x7C, 0x5C, 0xFC))
            .AddField(T("Ontwikkelaar", "Developer"), _currentDeveloperName, true)
            .AddField(T("Project", "Project"), session.ProjectTitle, true)
            .AddField(T("Duur", "Duration"), FormatTimeSpan(elapsed), true)
            .AddField(T("Tarief", "Rate"), $"{FormatCurrency(FixedHourlyRate)}/{T("uur", "hr")}", true)
            .AddField(T("Verdiend", "Earned"), FormatCurrency(earned), true)
            .AddField(T("Info", "Info"), description, false)
            .AddField(T("Totaal verdiend", "Total earned"), FormatCurrency(_totalEarned), false)
            .WithCurrentTimestamp()
            .Build();

        _lastDiscordMessageId = await SendDiscordEmbed(stopEmbed);

        DevModeButton.Content = "START DEVELOPMENT MODE";
        DevModeButton.Background = ActiveGreen;
        StatusDot.Fill = InactiveGray;
        StatusText.Text = T("Inactief", "Inactive");
        StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x8B, 0xA0));

        DeveloperNameInput.IsEnabled = true;
        ProjectTitleInput.IsEnabled = true;
        DescriptionInput.IsEnabled = false;
        DescriptionInput.Text = string.Empty;

        TimerDisplay.Text = "00:00:00";
        CurrentAmountDisplay.Text = FormatCurrency(0m);
    }

    private async void DiscordConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_discordConnected && _discordClient != null)
        {
            await _discordClient.StopAsync();
            _discordClient.Dispose();
            _discordClient = null;
            UpdateDiscordStatus(false, T("Niet verbonden", "Not connected"));
            return;
        }

        DiscordConnectButton.IsEnabled = false;
        await ConnectDiscord();
    }

    private async Task ConnectDiscord()
    {
        try
        {
            UpdateDiscordStatus(false, T("Verbinden...", "Connecting..."));

            if (_discordClient != null)
            {
                await _discordClient.StopAsync();
                _discordClient.Dispose();
                _discordClient = null;
            }

            var config = new DiscordSocketConfig
            {
                GatewayIntents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent
            };

            _discordClient = new DiscordSocketClient(config);

            _discordClient.Log += (msg) =>
            {
                if (msg.Severity == LogSeverity.Error || msg.Severity == LogSeverity.Warning)
                {
                    Dispatcher.Invoke(() => UpdateDiscordStatus(false, $"{T("Fout", "Error")}: {msg.Message}"));
                }
                return Task.CompletedTask;
            };

            _discordClient.Ready += () =>
            {
                Dispatcher.Invoke(() =>
                {
                    var botName = _discordClient?.CurrentUser?.Username ?? T("onbekend", "unknown");
                    _discordConnected = true;
                    UpdateDiscordStatus(true, T($"Verbonden als {botName}", $"Connected as {botName}"));
                    DiscordConnectButton.IsEnabled = true;
                });
                return Task.CompletedTask;
            };

            _discordClient.MessageReceived += HandleMessageReceived;
            _discordClient.InteractionCreated += HandleInteractionCreated;

            await _discordClient.LoginAsync(TokenType.Bot, DiscordBotToken);
            await _discordClient.StartAsync();

            UpdateDiscordStatus(false, T("Wachten op Discord...", "Waiting for Discord..."));
        }
        catch (Exception ex)
        {
            Dispatcher.Invoke(() =>
            {
                UpdateDiscordStatus(false, $"{T("Fout", "Error")}: {ex.Message}");
                DiscordConnectButton.IsEnabled = true;
            });
        }
    }

    private async Task<ulong?> SendDiscordEmbed(Embed embed)
    {
        if (!_discordConnected || _discordClient == null)
            return null;

        try
        {
            var channel = _discordClient.GetChannel(DiscordChannelId) as IMessageChannel;
            if (channel != null)
            {
                var message = await channel.SendMessageAsync(embed: embed);
                return message.Id;
            }
        }
        catch
        {
        }
        return null;
    }

    private async Task DeleteDiscordMessage(ulong messageId)
    {
        if (!_discordConnected || _discordClient == null)
            return;

        try
        {
            var channel = _discordClient.GetChannel(DiscordChannelId) as IMessageChannel;
            if (channel != null)
            {
                var message = await channel.GetMessageAsync(messageId);
                if (message is IUserMessage userMessage)
                    await userMessage.DeleteAsync();
            }
        }
        catch
        {
        }
    }

    private async Task ModifyDiscordEmbed(ulong messageId, Embed embed)
    {
        if (!_discordConnected || _discordClient == null)
            return;

        try
        {
            var channel = _discordClient.GetChannel(DiscordChannelId) as IMessageChannel;
            if (channel != null)
            {
                var message = await channel.GetMessageAsync(messageId);
                if (message is IUserMessage userMessage)
                    await userMessage.ModifyAsync(m => m.Embed = embed);
            }
        }
        catch
        {
        }
    }

    private async Task UpdateDiscordRunningEmbed()
    {
        if (!_isDevModeActive || !_discordConnected || _discordClient == null || !_lastDiscordMessageId.HasValue)
            return;

        var elapsed = _stopwatch.Elapsed;
        var currentAmount = CalculateAmount(elapsed, FixedHourlyRate);

        var embed = new EmbedBuilder()
            .WithTitle(T("Development Mode Actief", "Development Mode Active"))
            .WithDescription($"**{_currentDeveloperName}** - **{_currentProjectTitle}**")
            .WithColor(new Discord.Color(0x22, 0xC5, 0x5E))
            .AddField(T("Ontwikkelaar", "Developer"), _currentDeveloperName, true)
            .AddField(T("Project", "Project"), _currentProjectTitle, true)
            .AddField(T("Tarief", "Rate"), $"{FormatCurrency(FixedHourlyRate)}/{T("uur", "hr")}", true)
            .AddField(T("Tijd bezig", "Time elapsed"), FormatTimeSpan(elapsed), true)
            .AddField(T("Verdiend tot nu", "Earned so far"), FormatCurrency(currentAmount), true)
            .WithCurrentTimestamp()
            .Build();

        await ModifyDiscordEmbed(_lastDiscordMessageId.Value, embed);
    }

    private void UpdateDiscordStatus(bool connected, string message)
    {
        _discordConnected = connected;
        DiscordStatusDot.Fill = connected ? ActiveGreen : new SolidColorBrush(Color.FromRgb(0xF0, 0x47, 0x47));
        DiscordStatusText.Text = $"{T("Discord Bot", "Discord Bot")}: {message}";
        DiscordConnectButton.Content = connected ? T("VERBREKEN", "DISCONNECT") : T("VERBINDEN", "CONNECT");
    }

    private void EnsureRpcClient()
    {
        if (_rpcClient != null && _rpcClient.IsInitialized)
            return;

        try
        {
            _rpcClient?.Dispose();
            _rpcClient = new DiscordRpcClient(DiscordApplicationId);
            _rpcClient.OnReady += (s, e) =>
            {
                Dispatcher.Invoke(() => _logEntries.Insert(0,
                    $"[{DateTime.Now:HH:mm:ss}] RPC {T("verbonden", "connected")}"));
            };
            _rpcClient.OnError += (s, e) =>
            {
                Dispatcher.Invoke(() => _logEntries.Insert(0,
                    $"[{DateTime.Now:HH:mm:ss}] RPC {T("fout", "error")}: {e.Message}"));
            };
            _rpcClient.Initialize();
        }
        catch (Exception ex)
        {
            _rpcClient = null;
            _logEntries.Insert(0,
                $"[{DateTime.Now:HH:mm:ss}] RPC {T("initialisatie mislukt", "init failed")}: {ex.Message}");
        }
    }

    private void SetRpcIdlePresence()
    {
        EnsureRpcClient();

        if (_rpcClient == null || !_rpcClient.IsInitialized)
            return;

        try
        {
            _rpcClient.SetPresence(new RichPresence
            {
                Details = T("Wachten op een opdracht", "Waiting for a task"),
                State = "Phoenix Mode",
                Assets = new Assets
                {
                    LargeImageKey = "phoenix_logo",
                    LargeImageText = "Phoenix Mode"
                },
                Buttons = new[]
                {
                    new DiscordRPC.Button
                    {
                        Label = "Discord Server",
                        Url = "https://discord.gg/F29sPYPabv"
                    }
                }
            });
        }
        catch
        {
        }
    }

    private void SetRpcPresence(string developer, string project, DateTime startTime)
    {
        EnsureRpcClient();

        if (_rpcClient == null)
        {
            _logEntries.Insert(0,
                $"[{DateTime.Now:HH:mm:ss}] RPC {T("niet beschikbaar — is Discord desktop actief?", "not available — is Discord desktop running?")}");
            return;
        }

        if (!_rpcClient.IsInitialized)
        {
            _logEntries.Insert(0,
                $"[{DateTime.Now:HH:mm:ss}] RPC {T("niet geïnitialiseerd", "not initialized")}");
            return;
        }

        try
        {
            _rpcClient.SetPresence(new RichPresence
            {
                Details = $"{T("Werken aan", "Working on")}: {project}",
                State = developer,
                Timestamps = new Timestamps { Start = startTime.ToUniversalTime() },
                Assets = new Assets
                {
                    LargeImageKey = "phoenix_logo",
                    LargeImageText = "Phoenix Mode"
                },
                Buttons = new[]
                {
                    new DiscordRPC.Button
                    {
                        Label = "Discord Server",
                        Url = "https://discord.gg/F29sPYPabv"
                    }
                }
            });
        }
        catch
        {
        }
    }

    private void ClearRpcPresence()
    {
        SetRpcIdlePresence();
    }

    private async Task HandleMessageReceived(SocketMessage message)
    {
        if (message.Author.IsBot)
            return;

        var content = message.Content.Trim().ToLowerInvariant();

        if (content == "!regels" || content == "!guide")
        {
            var lang = _isEnglish ? "en" : "nl";
            var channel = message.Channel;
            var embed = CreateGuideEmbed(lang);
            var components = CreateGuideButtons(lang);
            await channel.SendMessageAsync(embed: embed, components: components);
        }
        else if (content == "!download" || content == "!installeer" || content == "!install")
        {
            var channel = message.Channel;
            var embed = CreateDownloadEmbed();
            var components = CreateDownloadButtons();
            await channel.SendMessageAsync(embed: embed, components: components);
        }
    }

    private async Task HandleInteractionCreated(SocketInteraction interaction)
    {
        if (interaction is not SocketMessageComponent component)
            return;

        var customId = component.Data.CustomId;

        if (customId == "guide_nl" || customId == "guide_en")
        {
            var lang = customId == "guide_nl" ? "nl" : "en";
            var embed = CreateGuideEmbed(lang);
            var components = CreateGuideButtons(lang);

            await component.UpdateAsync(m =>
            {
                m.Embed = embed;
                m.Components = components;
            });
        }
        else if (customId == "download_nl" || customId == "download_en")
        {
            var lang = customId == "download_nl" ? "nl" : "en";
            var embed = CreateDownloadEmbed(lang);
            var components = CreateDownloadButtons(lang);

            await component.UpdateAsync(m =>
            {
                m.Embed = embed;
                m.Components = components;
            });
        }
    }

    private static MessageComponent CreateGuideButtons(string activeLang)
    {
        return new ComponentBuilder()
            .WithButton("🇳🇱 Nederlands", "guide_nl",
                activeLang == "nl" ? ButtonStyle.Success : ButtonStyle.Secondary,
                disabled: activeLang == "nl")
            .WithButton("🇬🇧 English", "guide_en",
                activeLang == "en" ? ButtonStyle.Success : ButtonStyle.Secondary,
                disabled: activeLang == "en")
            .Build();
    }

    private static Embed CreateGuideEmbed(string lang)
    {
        return lang == "en" ? CreateGuideEmbedEn() : CreateGuideEmbedNl();
    }

    private static MessageComponent CreateDownloadButtons(string activeLang = "nl")
    {
        var builder = new ComponentBuilder()
            .WithButton("🇳🇱 Nederlands", "download_nl",
                activeLang == "nl" ? ButtonStyle.Success : ButtonStyle.Secondary,
                disabled: activeLang == "nl")
            .WithButton("🇬🇧 English", "download_en",
                activeLang == "en" ? ButtonStyle.Success : ButtonStyle.Secondary,
                disabled: activeLang == "en")
            .WithButton("Download", style: ButtonStyle.Link, url: "https://github.com/MilanVos/PhoenixMode/releases");

        return builder.Build();
    }

    private static Embed CreateDownloadEmbed(string lang = "nl")
    {
        return lang == "en" ? CreateDownloadEmbedEn() : CreateDownloadEmbedNl();
    }

    private static Embed CreateDownloadEmbedNl()
    {
        var builder = new EmbedBuilder()
            .WithTitle("Phoenix Mode — Download & Installatie")
            .WithDescription("Phoenix Mode is een desktop applicatie voor ontwikkelaars om ontwikkelingssessies te tracken en verdiensten bij te houden. Hieronder vind je de installatie-instructies en uitleg over de eerste keer inloggen.")
            .WithColor(new Discord.Color(0x7C, 0x5C, 0xFC))
            .AddField("Systeemvereisten",
                "• **Windows 10** of hoger\n" +
                "• **.NET 8 Desktop Runtime** (wordt automatisch meegeleverd)\n" +
                "• **Discord desktop app** (voor Rich Presence en login)", false)
            .AddField("Installatie Stappen",
                "1. Klik op de **Download** knop hieronder (GitHub)\n" +
                "2. Ga naar **Releases** en download het **PhoenixMode.zip** bestand\n" +
                "3. Pak het zip bestand uit naar een map naar keuze\n" +
                "4. Start **PhoenixMode.exe**\n" +
                "5. Geen installatie nodig — de app draait direct!", false)
            .AddField("Eerste Keer Inloggen",
                "1. Bij de eerste start opent het **inlogscherm**\n" +
                "2. Klik op **LOGIN MET DISCORD**\n" +
                "3. Je browser opent de Discord autorisatiepagina\n" +
                "4. Klik op **Autoriseren** om Phoenix Mode toegang te geven\n" +
                "5. Je browser toont 'Login succesvol!'\n" +
                "6. De app opent automatisch met je **Discord naam** als ontwikkelaar\n" +
                "7. Bij de volgende start **word je automatisch ingelogd**", false)
            .AddField("Wat gebeurt er na inloggen?",
                "• Je **Discord naam** wordt ingevuld als ontwikkelaar (vergrendeld)\n" +
                "• **Discord Rich Presence** wordt actief (zichtbaar op je profiel)\n" +
                "• Je kunt direct een **ontwikkelingssessie** starten\n" +
                "• Typ **!regels** of **!guide** voor de volledige handleiding", false)
            .AddField("Belangrijk",
                "• Zorg dat **Discord desktop** actief is tijdens gebruik\n" +
                "• Je ontwikkelaar naam wordt bepaald door je **Discord account**\n" +
                "• Klik op **LOG UIT** in de app om uit te loggen (opnieuw inloggen vereist)", false)
            .WithFooter("Phoenix Mode — Download via Discord Bot")
            .WithCurrentTimestamp();

        return builder.Build();
    }

    private static Embed CreateDownloadEmbedEn()
    {
        var builder = new EmbedBuilder()
            .WithTitle("Phoenix Mode — Download & Installation")
            .WithDescription("Phoenix Mode is a desktop application for developers to track development sessions and earnings. Below you'll find installation instructions and an explanation of the first-time login process.")
            .WithColor(new Discord.Color(0x7C, 0x5C, 0xFC))
            .AddField("System Requirements",
                "• **Windows 10** or higher\n" +
                "• **.NET 8 Desktop Runtime** (included automatically)\n" +
                "• **Discord desktop app** (for Rich Presence and login)", false)
            .AddField("Installation Steps",
                "1. Click the **Download** button below (GitHub)\n" +
                "2. Go to **Releases** and download the **PhoenixMode.zip** file\n" +
                "3. Extract the zip file to a folder of your choice\n" +
                "4. Run **PhoenixMode.exe**\n" +
                "5. No installation required — the app runs directly!", false)
            .AddField("First Time Login",
                "1. On first launch, the **login screen** appears\n" +
                "2. Click **LOGIN WITH DISCORD**\n" +
                "3. Your browser opens the Discord authorization page\n" +
                "4. Click **Authorize** to grant Phoenix Mode access\n" +
                "5. Your browser shows 'Login successful!'\n" +
                "6. The app opens automatically with your **Discord name** as developer\n" +
                "7. On next launch, **you are automatically logged in**", false)
            .AddField("What happens after login?",
                "• Your **Discord name** is filled in as developer (locked)\n" +
                "• **Discord Rich Presence** becomes active (visible on your profile)\n" +
                "• You can immediately start a **development session**\n" +
                "• Type **!regels** or **!guide** for the full guide", false)
            .AddField("Important",
                "• Make sure **Discord desktop** is running while using the app\n" +
                "• Your developer name is determined by your **Discord account**\n" +
                "• Click **LOG OUT** in the app to log out (re-login required)", false)
            .WithFooter("Phoenix Mode — Download via Discord Bot")
            .WithCurrentTimestamp();

        return builder.Build();
    }

    private static Embed CreateGuideEmbedNl()
    {
        var builder = new EmbedBuilder()
            .WithTitle("Phoenix Mode — Handleiding voor Ontwikkelaars")
            .WithDescription("Phoenix Mode is een desktop applicatie waarmee ontwikkelaars hun ontwikkelingssessies kunnen tracken en verdiensten kunnen bijhouden. De app houdt precies bij hoe lang je aan een project werkt en berekent automatisch je verdiensten. Inloggen verloopt via Discord OAuth2.")
            .WithColor(new Discord.Color(0x7C, 0x5C, 0xFC))
            .AddField("Specificaties",
                "• Uurtarief: € 10,00 per uur (vast)\n" +
                "• Real-time timer en verdiensten weergave\n" +
                "• Discord bot integratie voor live updates\n" +
                "• Discord Rich Presence (toont je activiteit in Discord)\n" +
                "• Inloggen via Discord OAuth2 (veilig)\n" +
                "• Bonnen opslaan (.txt) of printen\n" +
                "• Sessie geschiedenis wordt bijgehouden", false)
            .AddField("Installatie",
                "1. Download de **PhoenixMode.zip** en pak deze uit\n" +
                "2. Start **PhoenixMode.exe**\n" +
                "3. Geen installatie nodig — de app draait direct\n" +
                "4. Zorg dat **Discord desktop** actief is voor Rich Presence", false)
            .AddField("Eerste Keer Inloggen",
                "1. Bij de eerste start opent het **inlogscherm**\n" +
                "2. Klik op **LOGIN MET DISCORD**\n" +
                "3. Je browser opent de Discord autorisatiepagina\n" +
                "4. Klik op **Autoriseren** om Phoenix Mode toegang te geven\n" +
                "5. Je browser toont 'Login succesvol!'\n" +
                "6. De app sluit het inlogscherm en opent automatisch\n" +
                "7. Je **Discord naam** wordt ingevuld als ontwikkelaar (vergrendeld)\n" +
                "8. Bij de volgende start **word je automatisch ingelogd**\n" +
                "9. Klik op **LOG UIT** om uit te loggen (opnieuw inloggen vereist)", false)
            .AddField("1. Sessie Starten",
                "• Je **ontwikkelaar naam** staat al ingevuld (via Discord)\n" +
                "• Vul de **projecttitel** in (verplicht)\n" +
                "• Klik op **START DEVELOPMENT MODE**\n" +
                "• De timer begint direct en verdiensten worden live getoond\n" +
                "• Discord Rich Presence toont je activiteit", false)
            .AddField("2. Tijdens de Sessie",
                "• Timer en bedrag worden continu bijgewerkt\n" +
                "• Discord bot plaatst een live embed (update elke ~15 sec)\n" +
                "• Het beschrijvingsveld wordt actief voor invoer\n" +
                "• Rich Presence toont projecttitel en timer in je Discord profiel", false)
            .AddField("3. Sessie Stoppen",
                "• Typ optioneel een **beschrijving** van je werk\n" +
                "• Klik op **STOP DEVELOPMENT MODE**\n" +
                "• Sessie wordt opgeslagen met alle details\n" +
                "• Discord embed wordt vervangen door eindoverzicht\n" +
                "• Rich Presence wordt gewist\n" +
                "• Bedrag wordt toegevoegd aan je totaal", false)
            .AddField("4. Discord Integratie",
                "• Klik op **VERBINDEN MET DISCORD** om de bot te koppelen\n" +
                "• Bot plaatst: start embed, live updates, eindoverzicht, bon bevestiging\n" +
                "• Typ **!regels** of **!guide** in Discord voor deze handleiding\n" +
                "• Klik op **VERBREKEN** om de verbinding te stoppen", false)
            .AddField("5. Bon Opslaan / Printen",
                "• **BON OPSLAAN**: Slaat alle sessies op in een .txt bestand\n" +
                "• **BON PRINTEN**: Opent een printvoorbeeld met directe print optie", false)
            .AddField("6. Taal Wisselen",
                "• Klik op **NL/EN** rechtsboven om te wisselen\n" +
                "• Nederlands en Engels worden volledig ondersteund\n" +
                "• Deze handleiding is ook in twee talen (klik op de knoppen)", false)
            .AddField("Regels voor Ontwikkelaars",
                "• Je naam wordt bepaald door je **Discord account**\n" +
                "• Gebruik een **specifieke projecttitel** (bijv. 'Website homepage herontwerp')\n" +
                "• Start pas als je **daadwerkelijk begint** met ontwikkelen\n" +
                "• Stop direct als je **stopt** met werken\n" +
                "• Vul een **korte beschrijving** in bij stoppen\n" +
                "• Maak aan einde van de dag/week een **bon** aan\n" +
                "• Houd de Discord bot **verbonden** voor live updates", false)
            .WithFooter("Phoenix Mode — Gegenereerd via Discord Bot")
            .WithCurrentTimestamp();

        return builder.Build();
    }

    private static Embed CreateGuideEmbedEn()
    {
        var builder = new EmbedBuilder()
            .WithTitle("Phoenix Mode — Developer Guide")
            .WithDescription("Phoenix Mode is a desktop application that allows developers to track their development sessions and earnings. The app precisely tracks how long you work on a project and automatically calculates your earnings. Login is handled via Discord OAuth2.")
            .WithColor(new Discord.Color(0x7C, 0x5C, 0xFC))
            .AddField("Specifications",
                "• Hourly rate: € 10.00 per hour (fixed)\n" +
                "• Real-time timer and earnings display\n" +
                "• Discord bot integration for live updates\n" +
                "• Discord Rich Presence (shows your activity in Discord)\n" +
                "• Login via Discord OAuth2 (secure)\n" +
                "• Save receipts (.txt) or print them\n" +
                "• Session history is tracked", false)
            .AddField("Installation",
                "1. Download the **PhoenixMode.zip** and extract it\n" +
                "2. Run **PhoenixMode.exe**\n" +
                "3. No installation required — the app runs directly\n" +
                "4. Make sure **Discord desktop** is running for Rich Presence", false)
            .AddField("First Time Login",
                "1. On first launch, the **login screen** appears\n" +
                "2. Click **LOGIN WITH DISCORD**\n" +
                "3. Your browser opens the Discord authorization page\n" +
                "4. Click **Authorize** to grant Phoenix Mode access\n" +
                "5. Your browser shows 'Login successful!'\n" +
                "6. The app closes the login screen and opens automatically\n" +
                "7. Your **Discord name** is filled in as developer (locked)\n" +
                "8. On next launch, **you are automatically logged in**\n" +
                "9. Click **LOG OUT** to log out (re-login required)", false)
            .AddField("1. Starting a Session",
                "• Your **developer name** is already filled in (via Discord)\n" +
                "• Enter the **project title** (required)\n" +
                "• Click **START DEVELOPMENT MODE**\n" +
                "• The timer starts immediately and earnings are shown live\n" +
                "• Discord Rich Presence shows your activity", false)
            .AddField("2. During the Session",
                "• Timer and amount are continuously updated\n" +
                "• Discord bot posts a live embed (updates every ~15 sec)\n" +
                "• The description field becomes active for input\n" +
                "• Rich Presence shows project title and timer in your Discord profile", false)
            .AddField("3. Stopping a Session",
                "• Optionally type a **description** of your work\n" +
                "• Click **STOP DEVELOPMENT MODE**\n" +
                "• Session is saved with all details\n" +
                "• Discord embed is replaced with a final summary\n" +
                "• Rich Presence is cleared\n" +
                "• Amount is added to your total", false)
            .AddField("4. Discord Integration",
                "• Click **CONNECT TO DISCORD** to link the bot\n" +
                "• Bot posts: start embed, live updates, end summary, receipt confirmation\n" +
                "• Type **!regels** or **!guide** in Discord for this guide\n" +
                "• Click **DISCONNECT** to stop the connection", false)
            .AddField("5. Save / Print Receipt",
                "• **SAVE RECEIPT**: Saves all sessions to a .txt file\n" +
                "• **PRINT RECEIPT**: Opens a print preview with direct print option", false)
            .AddField("6. Language Toggle",
                "• Click **NL/EN** in the top right to switch\n" +
                "• Dutch and English are fully supported\n" +
                "• This guide is also available in both languages (click the buttons)", false)
            .AddField("Rules for Developers",
                "• Your name is determined by your **Discord account**\n" +
                "• Use a **specific project title** (e.g. 'Website homepage redesign')\n" +
                "• Only start when you **actually begin** developing\n" +
                "• Stop immediately when you **stop** working\n" +
                "• Enter a **short description** when stopping\n" +
                "• Create a **receipt** at the end of the day/week\n" +
                "• Keep the Discord bot **connected** for live updates", false)
            .WithFooter("Phoenix Mode — Generated via Discord Bot")
            .WithCurrentTimestamp();

        return builder.Build();
    }

    private void ReceiptButton_Click(object sender, RoutedEventArgs e)
    {
        if (_sessions.Count == 0)
        {
            MessageBox.Show(T("Er zijn nog geen sessies om een bon van te maken.", "There are no sessions to create a receipt from."),
                T("Geen sessies", "No sessions"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Filter = T("Tekstbestand|*.txt", "Text file|*.txt"),
            FileName = $"PhoenixMode_{T("Bon", "Receipt")}_{DateTime.Now:yyyy-MM-dd_HH-mm}.txt",
            Title = T("Bon opslaan", "Save receipt")
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var receipt = GenerateReceipt();
            File.WriteAllText(dialog.FileName, receipt, Encoding.UTF8);

            MessageBox.Show(
                $"{T("Bon opgeslagen", "Receipt saved")}:\n{dialog.FileName}\n\n{T("Aantal sessies", "Sessions")}: {_sessions.Count}\n{T("Totaal", "Total")}: {FormatCurrency(_totalEarned)}",
                T("Bon opgeslagen", "Receipt saved"), MessageBoxButton.OK, MessageBoxImage.Information);

            var receiptEmbed = new EmbedBuilder()
                .WithTitle(T("Bon Opgeslagen", "Receipt Saved"))
                .WithColor(new Discord.Color(0x58, 0x65, 0xF2))
                .AddField(T("Aantal sessies", "Sessions"), _sessions.Count.ToString(), true)
                .AddField(T("Totaal", "Total"), FormatCurrency(_totalEarned), true)
                .AddField(T("Uurtarief", "Hourly rate"), $"{FormatCurrency(FixedHourlyRate)}/{T("uur", "hr")}", true)
                .WithCurrentTimestamp()
                .Build();

            _ = SendDiscordEmbed(receiptEmbed);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"{T("Fout bij opslaan", "Error saving")}: {ex.Message}",
                T("Fout", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void PrintButton_Click(object sender, RoutedEventArgs e)
    {
        if (_sessions.Count == 0)
        {
            MessageBox.Show(T("Er zijn nog geen sessies om een bon van te printen.", "There are no sessions to print a receipt from."),
                T("Geen sessies", "No sessions"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var document = CreateReceiptDocument();

            var previewWindow = new Window
            {
                Title = T("Bon Print Voorbeeld", "Receipt Print Preview"),
                Width = 620,
                Height = 820,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x28))
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var printBtn = new Button
            {
                Content = T("PRINTEN", "PRINT"),
                Height = 42,
                Margin = new Thickness(20, 16, 20, 12),
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                Background = new SolidColorBrush(Color.FromRgb(0x7C, 0x5C, 0xFC))
            };

            printBtn.Click += (s, args) =>
            {
                try
                {
                    var printDialog = new PrintDialog();
                    if (printDialog.ShowDialog() == true)
                    {
                        document.PageWidth = printDialog.PrintableAreaWidth;
                        document.PageHeight = printDialog.PrintableAreaHeight;
                        var paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
                        paginator.PageSize = new Size(printDialog.PrintableAreaWidth, printDialog.PrintableAreaHeight);
                        printDialog.PrintDocument(paginator, $"Phoenix Mode {T("Bon", "Receipt")}");
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"{T("Fout bij printen", "Error printing")}: {ex.Message}",
                        T("Fout", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                }
            };

            Grid.SetRow(printBtn, 0);
            grid.Children.Add(printBtn);

            var scrollViewer = new FlowDocumentScrollViewer
            {
                Document = document,
                Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x28)),
                Margin = new Thickness(20, 0, 20, 20),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                IsToolBarVisible = false
            };
            Grid.SetRow(scrollViewer, 1);
            grid.Children.Add(scrollViewer);

            previewWindow.Content = grid;
            previewWindow.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"{T("Fout bij printen", "Error printing")}: {ex.Message}",
                T("Fout", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private FlowDocument CreateReceiptDocument()
    {
        var doc = new FlowDocument
        {
            PageWidth = 800,
            PagePadding = new Thickness(40, 30, 40, 30),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            Foreground = Brushes.Black,
            Background = Brushes.White,
            ColumnWidth = double.MaxValue
        };

        var title = new Paragraph(new Run($"PHOENIX MODE - {T("BON", "RECEIPT")}"))
        {
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10)
        };
        doc.Blocks.Add(title);

        var divider = new Paragraph(new Run(new string('=', 40)))
        {
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10)
        };
        doc.Blocks.Add(divider);

        var datePara = new Paragraph(new Run($"{T("Datum", "Date")}:   {DateTime.Now:dd-MM-yyyy HH:mm:ss}"))
        {
            Margin = new Thickness(0, 0, 0, 4)
        };
        doc.Blocks.Add(datePara);

        var countPara = new Paragraph(new Run($"{T("Sessies", "Sessions")}: {_sessions.Count}"))
        {
            Margin = new Thickness(0, 0, 0, 12)
        };
        doc.Blocks.Add(countPara);

        for (int i = 0; i < _sessions.Count; i++)
        {
            var s = _sessions[i];

            var sessionHeader = new Paragraph(new Run($"--- {T("Sessie", "Session")} {i + 1} ---"))
            {
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 6, 0, 4)
            };
            doc.Blocks.Add(sessionHeader);

            doc.Blocks.Add(CreateReceiptLine(T("Project:", "Project:"), s.ProjectTitle));
            doc.Blocks.Add(CreateReceiptLine(T("Ontwikkelaar:", "Developer:"), s.DeveloperName));
            doc.Blocks.Add(CreateReceiptLine(T("Start:", "Start:"), $"{s.StartTime:dd-MM-yyyy HH:mm:ss}"));
            doc.Blocks.Add(CreateReceiptLine(T("Einde:", "End:"), $"{s.EndTime:dd-MM-yyyy HH:mm:ss}"));
            doc.Blocks.Add(CreateReceiptLine(T("Duur:", "Duration:"), FormatTimeSpan(s.Duration)));
            doc.Blocks.Add(CreateReceiptLine(T("Uurtarief:", "Hourly rate:"), FormatCurrency(s.HourlyRate)));
            doc.Blocks.Add(CreateReceiptLine(T("Bedrag:", "Amount:"), FormatCurrency(s.Earned)));
            doc.Blocks.Add(CreateReceiptLine(T("Info:", "Info:"), s.Description));
            doc.Blocks.Add(new Paragraph(new Run("")) { Margin = new Thickness(0, 0, 0, 6) });
        }

        doc.Blocks.Add(new Paragraph(new Run(new string('=', 40)))
        {
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 8, 0, 4)
        });

        var totalPara = new Paragraph(new Run($"{T("TOTAAL VERDIEND", "TOTAL EARNED")}: {FormatCurrency(_totalEarned)}"))
        {
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4)
        };
        doc.Blocks.Add(totalPara);

        doc.Blocks.Add(new Paragraph(new Run(new string('=', 40)))
        {
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 4, 0, 10)
        });

        doc.Blocks.Add(new Paragraph(new Run(T("Gegenereerd door Phoenix Mode", "Generated by Phoenix Mode")))
        {
            FontSize = 11,
            TextAlignment = TextAlignment.Center,
            Foreground = Brushes.Gray
        });

        return doc;
    }

    private static Paragraph CreateReceiptLine(string label, string value)
    {
        var para = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
        para.Inlines.Add(new Run($"{label,-12}{value}"));
        return para;
    }

    private string GenerateReceipt()
    {
        var sb = new StringBuilder();

        sb.AppendLine("========================================");
        sb.AppendLine($"          PHOENIX MODE - {T("BON", "RECEIPT")}           ");
        sb.AppendLine("========================================");
        sb.AppendLine($"{T("Datum", "Date")}:   {DateTime.Now:dd-MM-yyyy HH:mm:ss}");
        sb.AppendLine($"{T("Sessies", "Sessions")}: {_sessions.Count}");
        sb.AppendLine();

        for (int i = 0; i < _sessions.Count; i++)
        {
            var s = _sessions[i];
            sb.AppendLine($"--- {T("Sessie", "Session")} {i + 1} ---");
            sb.AppendLine($"{T("Project", "Project")}:   {s.ProjectTitle}");
            sb.AppendLine($"{T("Ontwikkelaar", "Developer")}: {s.DeveloperName}");
            sb.AppendLine($"{T("Start", "Start")}:     {s.StartTime:dd-MM-yyyy HH:mm:ss}");
            sb.AppendLine($"{T("Einde", "End")}:     {s.EndTime:dd-MM-yyyy HH:mm:ss}");
            sb.AppendLine($"{T("Duur", "Duration")}:      {FormatTimeSpan(s.Duration)}");
            sb.AppendLine($"{T("Uurtarief", "Hourly rate")}: {FormatCurrency(s.HourlyRate)}");
            sb.AppendLine($"{T("Bedrag", "Amount")}:    {FormatCurrency(s.Earned)}");
            sb.AppendLine($"{T("Info", "Info")}:      {s.Description}");
            sb.AppendLine();
        }

        sb.AppendLine("========================================");
        sb.AppendLine($"{T("TOTAAL VERDIEND", "TOTAL EARNED")}: {FormatCurrency(_totalEarned)}");
        sb.AppendLine("========================================");
        sb.AppendLine();
        sb.AppendLine(T("Gegenereerd door Phoenix Mode", "Generated by Phoenix Mode"));

        return sb.ToString();
    }

    private void ShowValidation(string message)
    {
        ValidationHint.Text = message;
        ValidationHint.Visibility = Visibility.Visible;
    }

    private void HideValidation()
    {
        ValidationHint.Visibility = Visibility.Collapsed;
    }

    private static decimal CalculateAmount(TimeSpan elapsed, decimal hourlyRate)
    {
        var hours = (decimal)elapsed.TotalHours;
        return hours * hourlyRate;
    }

    private void UpdateTimerDisplay()
    {
        TimerDisplay.Text = FormatTimeSpan(_stopwatch.Elapsed);
    }

    private void UpdateCurrentAmount()
    {
        var amount = CalculateAmount(_stopwatch.Elapsed, FixedHourlyRate);
        CurrentAmountDisplay.Text = FormatCurrency(amount);
    }

    private void UpdateTotalEarned()
    {
        TotalEarnedDisplay.Text = FormatCurrency(_totalEarned);
    }

    private static string FormatTimeSpan(TimeSpan ts)
    {
        return $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    private string FormatCurrency(decimal amount)
    {
        var culture = _isEnglish
            ? CultureInfo.GetCultureInfo("en-IE")
            : CultureInfo.GetCultureInfo("nl-NL");
        return string.Format(culture, "{0:C}", amount);
    }

    protected override async void OnClosed(EventArgs e)
    {
        if (_rpcClient != null)
        {
            try { _rpcClient.ClearPresence(); } catch { }
            _rpcClient.Dispose();
        }

        if (_discordClient != null)
        {
            try
            {
                await _discordClient.StopAsync();
            }
            catch { }
            _discordClient.Dispose();
        }
        base.OnClosed(e);
    }
}
