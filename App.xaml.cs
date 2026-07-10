using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PhoenixMode;

public partial class App : Application
{
    private const string DiscordApplicationId = "1351966687477366836";
    private const string RedirectUri = "http://localhost:7788/";

    private static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PhoenixMode");
    private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");

    public static string SavedDeveloperName { get; private set; } = string.Empty;
    public static string? SavedAccessToken { get; private set; }
    public static string? SavedRefreshToken { get; private set; }
    public static string? SavedDiscordUserId { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        LoadConfig();

        if (string.IsNullOrEmpty(SavedDeveloperName))
        {
            var name = ShowLoginDialog();
            if (string.IsNullOrEmpty(name))
            {
                Shutdown();
                return;
            }
            SavedDeveloperName = name;
            SaveConfig();
        }

        var mainWindow = new MainWindow();
        mainWindow.SetDeveloperName(SavedDeveloperName);
        mainWindow.Show();
    }

    public static void ClearSavedLogin()
    {
        SavedDeveloperName = string.Empty;
        SavedAccessToken = null;
        SavedRefreshToken = null;
        SavedDiscordUserId = null;
        try { File.Delete(ConfigPath); } catch { }
    }

    private static void LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                var config = JsonSerializer.Deserialize<ConfigData>(json);
                SavedDeveloperName = config?.DeveloperName ?? string.Empty;
                SavedAccessToken = config?.AccessToken;
                SavedRefreshToken = config?.RefreshToken;
                SavedDiscordUserId = config?.DiscordUserId;
            }
        }
        catch
        {
            SavedDeveloperName = string.Empty;
        }
    }

    public static void SaveConfig()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var config = new ConfigData
            {
                DeveloperName = SavedDeveloperName,
                AccessToken = SavedAccessToken,
                RefreshToken = SavedRefreshToken,
                DiscordUserId = SavedDiscordUserId
            };
            var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(ConfigPath, json);
        }
        catch { }
    }

    private static string ShowLoginDialog()
    {
        var window = new Window
        {
            Title = "Phoenix Mode — Login",
            Width = 440,
            Height = 280,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(Color.FromRgb(0x0D, 0x0D, 0x14))
        };

        var grid = new Grid { Margin = new Thickness(36, 32, 36, 32) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var logoText = new TextBlock
        {
            Text = "Phoenix Mode",
            FontSize = 26,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0xE0, 0xE8)),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        Grid.SetRow(logoText, 0);
        grid.Children.Add(logoText);

        var subtitle = new TextBlock
        {
            Text = "Log in met Discord om te beginnen",
            FontSize = 14,
            Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x6B, 0x85)),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        Grid.SetRow(subtitle, 2);
        grid.Children.Add(subtitle);

        var loginBtn = new Button
        {
            Content = "LOGIN MET DISCORD",
            Height = 48,
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.FromRgb(0x58, 0x65, 0xF2)),
            Cursor = Cursors.Hand,
            BorderThickness = new Thickness(0)
        };
        Grid.SetRow(loginBtn, 4);
        grid.Children.Add(loginBtn);

        window.Content = grid;

        string result = string.Empty;
        bool completed = false;

        loginBtn.Click += async (s, args) =>
        {
            loginBtn.IsEnabled = false;
            loginBtn.Content = "Bezig met verbinden...";

            try
            {
                var name = await DoDiscordOAuthAsync();
                if (!string.IsNullOrEmpty(name))
                {
                    result = name;
                    completed = true;
                    window.Close();
                }
                else
                {
                    loginBtn.Content = "LOGIN MET DISCORD";
                    loginBtn.IsEnabled = true;
                    MessageBox.Show("Login mislukt. Probeer het opnieuw.", "Fout",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                loginBtn.Content = "LOGIN MET DISCORD";
                loginBtn.IsEnabled = true;
                MessageBox.Show($"Er is een fout opgetreden: {ex.Message}", "Fout",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };

        window.ShowDialog();

        return completed ? result : string.Empty;
    }

    private static async Task<string?> DoDiscordOAuthAsync()
    {
        var codeVerifier = GenerateRandomString(32);
        var codeChallenge = GenerateCodeChallenge(codeVerifier);
        var state = GenerateRandomString(16);

        var authUrl = "https://discord.com/oauth2/authorize" +
            $"?client_id={DiscordApplicationId}" +
            $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}" +
            "&response_type=code" +
            "&scope=identify" +
            $"&code_challenge={codeChallenge}" +
            "&code_challenge_method=S256" +
            $"&state={state}";

        var listener = new HttpListener();
        listener.Prefixes.Add(RedirectUri);
        listener.Start();

        Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });

        var context = await listener.GetContextAsync();

        var responseHtml = "<html><body style='font-family:sans-serif;text-align:center;padding:40px'>" +
            "<h1>Phoenix Mode</h1><p>Login succesvol! Je kunt dit venster sluiten.</p></body></html>";
        var buffer = Encoding.UTF8.GetBytes(responseHtml);
        context.Response.ContentLength64 = buffer.Length;
        context.Response.OutputStream.Write(buffer, 0, buffer.Length);
        context.Response.OutputStream.Close();
        listener.Stop();

        var error = context.Request.QueryString["error"];
        if (!string.IsNullOrEmpty(error))
            return null;

        var returnedState = context.Request.QueryString["state"];
        if (returnedState != state)
            return null;

        var code = context.Request.QueryString["code"];
        if (string.IsNullOrEmpty(code))
            return null;

        using var client = new HttpClient();

        var tokenContent = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = DiscordApplicationId,
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = RedirectUri,
            ["code_verifier"] = codeVerifier
        });

        var tokenResponse = await client.PostAsync("https://discord.com/api/oauth2/token", tokenContent);
        if (!tokenResponse.IsSuccessStatusCode)
            return null;

        var tokenJson = await tokenResponse.Content.ReadAsStringAsync();
        var tokenData = JsonSerializer.Deserialize<TokenResponse>(tokenJson);
        if (tokenData == null || string.IsNullOrEmpty(tokenData.AccessToken))
            return null;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenData.AccessToken);
        var userResponse = await client.GetAsync("https://discord.com/api/users/@me");
        if (!userResponse.IsSuccessStatusCode)
            return null;

        var userJson = await userResponse.Content.ReadAsStringAsync();
        var userData = JsonSerializer.Deserialize<UserResponse>(userJson);
        if (userData == null)
            return null;

        SavedAccessToken = tokenData.AccessToken;
        SavedRefreshToken = tokenData.RefreshToken;
        SavedDiscordUserId = userData.Id;

        return userData.GlobalName ?? userData.Username;
    }

    private static string GenerateRandomString(int length)
    {
        var bytes = RandomNumberGenerator.GetBytes(length);
        return Base64UrlEncode(bytes);
    }

    private static string GenerateCodeChallenge(string verifier)
    {
        using var sha256 = SHA256.Create();
        var challengeBytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(verifier));
        return Base64UrlEncode(challengeBytes);
    }

    private static string Base64UrlEncode(byte[] bytes)
    {
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private class ConfigData
    {
        public string DeveloperName { get; set; } = string.Empty;
        public string? AccessToken { get; set; }
        public string? RefreshToken { get; set; }
        public string? DiscordUserId { get; set; }
    }

    private class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; set; }
    }

    private class UserResponse
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("username")]
        public string Username { get; set; } = string.Empty;

        [JsonPropertyName("global_name")]
        public string? GlobalName { get; set; }
    }
}
