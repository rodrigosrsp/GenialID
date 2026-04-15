using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using WinRT.Interop;

using System.Management;
using System.Collections.Generic;

namespace GenialID
{
    public sealed partial class MainWindow : Window
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver()
        };

        private readonly HttpClient _httpClient = new();
        private readonly string _configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GenialAgent");
        private readonly string _configPath;
        private readonly string _genialIdPath;
        private readonly string _agentIdPath;
        private readonly string _oauthTokenPath;
        private readonly string _desktopAuthDeviceIdPath;
       private readonly string _userIdPath;
        private readonly DispatcherTimer _checkinTimer;

        private AgentSettings _settings = AgentSettings.Default();
        private string _agentId = string.Empty;
        private string _desktopAuthDeviceId = string.Empty;
        private string? _genialId;
        private string? _oauthToken;
        private string? _userId;
        private string? _userName;
        private bool _isSending;
        private DateTimeOffset? _lastCheckin;
        private DateTimeOffset? _nextAttempt;
        private bool _initialized;
        private bool _allowClose;

        private AppWindow? _appWindow;
        private TrayIconHost? _tray;

        public ObservableCollection<EventLogItem> EventLog { get; } = new();

        public MainWindow()
        {
            InitializeComponent();

            _configPath = Path.Combine(_configDir, "config.toml");
            _genialIdPath = Path.Combine(_configDir, "genial-id.txt");
            _agentIdPath = Path.Combine(_configDir, "agent-id.txt");
            _oauthTokenPath = Path.Combine(_configDir, "oauth-token.txt");
            _desktopAuthDeviceIdPath = Path.Combine(_configDir, "oauth-device-id.txt");
            _userIdPath = Path.Combine(_configDir, "user-id.txt");

            _checkinTimer = new DispatcherTimer();
            _checkinTimer.Tick += CheckinTimer_Tick;

            Activated += MainWindow_Activated;
        }

        private async void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;
            Activated -= MainWindow_Activated;

            try
            {
                Directory.CreateDirectory(_configDir);

                _settings = LoadSettings(_configPath);
                _agentId = LoadOrCreateAgentId(_agentIdPath);
                _desktopAuthDeviceId = LoadOrCreateGuid(_desktopAuthDeviceIdPath);
                _genialId = LoadCachedGenialId(_genialIdPath);
                _oauthToken = LoadOptionalText(_oauthTokenPath);
                _userId = LoadOptionalText(_userIdPath);

                _httpClient.Timeout = TimeSpan.FromSeconds(15);
                _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _settings.AgentSecret);

                InitializeWindowClosingBehavior();
                InitializeTray();

                AgentIdText.Text = _agentId;
                GenialIdText.Text = _genialId ?? "—";
                UserIdText.Text = _userId ?? "—";
                OAuthStatusText.Text = string.IsNullOrWhiteSpace(_oauthToken) ? "Não autenticado" : $"Autenticado{(!string.IsNullOrWhiteSpace(_userId) ? $" (User: {_userId})" : "")}";
                ConnectionStatusText.Text = "Inicializando";
                LocalServiceStateText.Text = "Processo interativo ativo";

                AddEventLog("Aplicação iniciada", "info");

                await RefreshRustDeskStatusAsync();
                await RegisterAndCheckinAsync();

                _checkinTimer.Interval = TimeSpan.FromSeconds(Math.Max(15, _settings.CheckinIntervalSeconds));
                _checkinTimer.Start();
            }
            catch (Exception ex)
            {
                ConnectionStatusText.Text = "Falha ao iniciar";
                SetInfo($"Erro de inicialização: {ex.Message}", InfoBarSeverity.Error);
            }
        }

        private void InitializeWindowClosingBehavior()
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
            _appWindow = AppWindow.GetFromWindowId(windowId);
            _appWindow.Closing += AppWindow_Closing;
        }

        private void InitializeTray()
        {
            try
            {
                var hwnd = WindowNative.GetWindowHandle(this);
                _tray = new TrayIconHost(
                    hwnd,
                    () => DispatcherQueue.TryEnqueue(ShowWindowFromTray),
                    () => DispatcherQueue.TryEnqueue(() => _ = RegisterAndCheckinAsync()),
                    () => DispatcherQueue.TryEnqueue(CopyCurrentGenialId),
                    () => DispatcherQueue.TryEnqueue(RestartService),
                    () => DispatcherQueue.TryEnqueue(ExitApplication));
            }
            catch (Exception ex)
            {
                _tray = null;
                SetInfo($"Tray indisponível neste ambiente: {ex.Message}", InfoBarSeverity.Warning);
            }
        }

        private void ShowWindowFromTray()
        {
            _appWindow?.Show();
            Activate();
        }

        private void ExitApplication()
        {
            _allowClose = true;
            _checkinTimer.Stop();
            _tray?.Dispose();
            _httpClient.Dispose();
            App.Current.Exit();
        }

        private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
        {
            if (_allowClose)
            {
                _tray?.Dispose();
                return;
            }

            args.Cancel = true;
            sender.Hide();
        }

        private async void CheckinTimer_Tick(object? sender, object e)
        {
            await RegisterAndCheckinAsync();
        }

        private async Task RegisterAndCheckinAsync()
        {
            if (_isSending)
            {
                return;
            }

            _isSending = true;
            CheckinProgress.IsActive = true;
            ForceCheckinButton.IsEnabled = false;

            try
            {
                await RegisterDeviceAsync();
                await SendCheckinAsync();
                ConnectionStatusText.Text = "Conectado";
                _lastCheckin = DateTimeOffset.Now;
                LastCheckinText.Text = _lastCheckin.Value.ToString("dd/MM/yyyy HH:mm:ss");
                _nextAttempt = DateTimeOffset.Now.AddSeconds(Math.Max(15, _settings.CheckinIntervalSeconds));
                NextAttemptText.Text = $"Próxima tentativa: {_nextAttempt:HH:mm:ss}";
                SetInfo("Check-in enviado com sucesso.", InfoBarSeverity.Success);
                AddEventLog("Check-in enviado com sucesso", "success");
            }
            catch (Exception ex)
            {
                ConnectionStatusText.Text = "Falha de conexão";
                _nextAttempt = DateTimeOffset.Now.AddSeconds(Math.Max(15, _settings.CheckinIntervalSeconds));
                NextAttemptText.Text = $"Próxima tentativa: {_nextAttempt:HH:mm:ss}";
                SetInfo($"Erro no check-in: {ex.Message}", InfoBarSeverity.Warning);
                AddEventLog($"Erro no check-in: {ex.Message}", "error");
            }
            finally
            {
                CheckinProgress.IsActive = false;
                ForceCheckinButton.IsEnabled = true;
                _isSending = false;
            }
        }

        private async Task RegisterDeviceAsync()
        {
            var registerPayload = new
            {
                agent_id = _agentId,
                hostname = Environment.MachineName,
                user = Environment.UserName,
                platform = "windows",
                serial_number = (string?)null
            };

            using var response = await _httpClient.PostAsync(
                BuildApiUrl("/api/register"),
                Serialize(registerPayload));

            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"Register {(int)response.StatusCode}: {body}");
            }

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("device", out var device)
                && device.TryGetProperty("genial_id", out var genialIdProp)
                && genialIdProp.ValueKind == JsonValueKind.String)
            {
                UpdateGenialId(genialIdProp.GetString());
            }
        }

        private async Task SendCheckinAsync()
        {
            var rustdesk = await GetRustDeskInfoAsync();
            RustDeskStatusText.Text = rustdesk.IsReady ? "Pronto" : "Não pronto";
            RustDeskIdText.Text = $"ID: {rustdesk.Id ?? "—"}";

            var payload = BuildCheckinPayload(rustdesk);

            using var response = await _httpClient.PostAsync(
                BuildApiUrl("/api/agent/checkin"),
                Serialize(payload));

            response.EnsureSuccessStatusCode();

            var body = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("device", out var device)
                && device.TryGetProperty("genial_id", out var genialIdProp)
                && genialIdProp.ValueKind == JsonValueKind.String)
            {
                UpdateGenialId(genialIdProp.GetString());
            }
        }

        // Helpers WMI
        private static string? GetWmi(string wmiClass, string property)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher($"SELECT {property} FROM {wmiClass}");
                foreach (var obj in searcher.Get())
                    return obj[property]?.ToString();
            }
            catch { }
            return null;
        }
        private static ulong? GetWmiULong(string wmiClass, string property)
        {
            var value = GetWmi(wmiClass, property);
            return ulong.TryParse(value, out var result) ? result : null;
        }
        private static ulong? GetDiskInfo(string property, string deviceId = "C:")
        {
            try
            {
                using var searcher = new ManagementObjectSearcher($"SELECT {property} FROM Win32_LogicalDisk WHERE DeviceID='{deviceId}'");
                foreach (var obj in searcher.Get())
                    if (ulong.TryParse(obj[property]?.ToString(), out var val))
                        return val;
            }
            catch { }
            return null;
        }
        private static double? GetCpuUsagePercent()
        {
            try
            {
                using var cpuCounter = new System.Diagnostics.PerformanceCounter("Processor", "% Processor Time", "_Total");
                cpuCounter.NextValue();
                System.Threading.Thread.Sleep(500);
                return Math.Round(cpuCounter.NextValue(), 1);
            }
            catch { }
            return null;
        }
        private static double? GetRamUsagePercent()
        {
            var total = GetWmiULong("Win32_ComputerSystem", "TotalPhysicalMemory");
            var used = (ulong)GC.GetTotalMemory(false);
            return total.HasValue && total > 0 ? 100.0 * used / total : null;
        }
        private static string? GetLocalIp()
        {
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up || nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                    continue;
                var ip = nic.GetIPProperties().UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.Address;
                if (ip != null) return ip.ToString();
            }
            return null;
        }
        private static string? GetPublicIp()
        {
            try
            {
                using var client = new System.Net.WebClient();
                return client.DownloadString("https://api.ipify.org");
            }
            catch { return null; }
        }
        private static string? GetMac()
        {
            var nic = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback);
            if (nic == null) return null;
            var bytes = nic.GetPhysicalAddress().GetAddressBytes();
            return bytes.Length == 0 ? null : string.Join(":", bytes.Select(b => b.ToString("X2")));
        }
        private static List<string> GetInstalledApps()
        {
            var result = new List<string>();
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Product");
                foreach (var obj in searcher.Get())
                    if (obj["Name"] is string name)
                        result.Add(name);
            }
            catch { }
            return result;
        }

        private object BuildCheckinPayload(RustDeskInfo rustdesk)
        {
            var totalRam = GetWmiULong("Win32_ComputerSystem", "TotalPhysicalMemory");
            var totalRamMb = (int)((totalRam ?? 0) / 1024 / 1024);
            var ramUsagePercent = GetRamUsagePercent();
            var diskTotal = GetDiskInfo("Size");
            var diskFree = GetDiskInfo("FreeSpace");
            var diskUsed = diskTotal.HasValue && diskFree.HasValue ? diskTotal - diskFree : null;
            var diskTotalGb = (int)((diskTotal ?? 0) / 1024 / 1024 / 1024);
            var diskFreeGb = (int)((diskFree ?? 0) / 1024 / 1024 / 1024);
            var diskUsedGb = (int)((diskUsed ?? 0) / 1024 / 1024 / 1024);
            var diskUsagePercent = diskTotal > 0 && diskUsed.HasValue ? 100.0 * diskUsed / diskTotal : null;
            var cpuUsagePercent = GetCpuUsagePercent();
            var cpuModel = GetWmi("Win32_Processor", "Name");
            var serialNumber = GetWmi("Win32_BIOS", "SerialNumber");
            var manufacturer = GetWmi("Win32_ComputerSystem", "Manufacturer");
            var model = GetWmi("Win32_ComputerSystem", "Model");
            var installedApps = GetInstalledApps();
            return new
            {
                agent_id = _agentId,
                genial_id = _genialId,
                hostname = Environment.MachineName,
                device_name = Environment.MachineName,
                platform = "windows",
                os_name = "Windows",
                os_version = Environment.OSVersion.VersionString,
                architecture = Environment.Is64BitOperatingSystem ? "x64" : "x86",
                manufacturer = manufacturer,
                model = model,
                serial_number = serialNumber,
                cpu_model = cpuModel,
                cpu_cores = Environment.ProcessorCount,
                cpu_usage_percent = cpuUsagePercent,
                ram_total = totalRamMb,
                ram_usage_percent = ramUsagePercent,
                disk_total = diskTotalGb,
                disk_used = diskUsedGb,
                disk_free = diskFreeGb,
                disk_usage_percent = diskUsagePercent,
                uptime = Environment.TickCount64 / 1000,
                installed_apps = installedApps,
                ip_local = GetLocalIp(),
                ip_public = GetPublicIp(),
                mac_address = GetMac(),
                domain = Environment.UserDomainName,
                logged_user = Environment.UserName,
                user_email = _userName, // Preencher após login OAuth
                organization_unit = (string?)null, // Preencher se disponível
                agent_version = "winui-demo-1.0.0",
                last_checkin = DateTimeOffset.Now,
                created_at = (DateTimeOffset?)null // Preencher se disponível
            };
        }

        private async Task RefreshRustDeskStatusAsync()
        {
            var info = await GetRustDeskInfoAsync();
            RustDeskStatusText.Text = info.IsReady ? "Pronto" : "Não pronto";
            RustDeskIdText.Text = $"ID: {info.Id ?? "—"}";
        }

        private static StringContent Serialize(object payload)
            => new(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json");

        private string BuildApiUrl(string route)
            => _settings.ServerUrl.TrimEnd('/') + route;

        private void UpdateGenialId(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            var normalized = value.Trim().ToUpperInvariant();
            if (normalized.Length != 8 || normalized.Any(ch => !char.IsLetterOrDigit(ch)))
            {
                return;
            }

            _genialId = normalized;
            GenialIdText.Text = normalized;
            File.WriteAllText(_genialIdPath, normalized);
        }

        private void CopyCurrentGenialId()
        {
            if (string.IsNullOrWhiteSpace(_genialId))
            {
                SetInfo("GenialID ainda não disponível.", InfoBarSeverity.Informational);
                return;
            }

            var package = new DataPackage();
            package.SetText(_genialId);
            Clipboard.SetContent(package);
            SetInfo("GenialID copiado para área de transferência.", InfoBarSeverity.Success);
            AddEventLog("GenialID copiado", "info");
        }

        private void CopyAgentId()
        {
            if (string.IsNullOrWhiteSpace(_agentId))
            {
                SetInfo("AgentID ainda não disponível.", InfoBarSeverity.Informational);
                return;
            }

            var package = new DataPackage();
            package.SetText(_agentId);
            Clipboard.SetContent(package);
            SetInfo("AgentID copiado para área de transferência.", InfoBarSeverity.Success);
            AddEventLog("AgentID copiado", "info");
        }

        private void CopyUserId()
        {
            if (string.IsNullOrWhiteSpace(_userId))
            {
                SetInfo("UserID ainda não disponível. Faça login primeiro.", InfoBarSeverity.Informational);
                return;
            }

            var package = new DataPackage();
            package.SetText(_userId);
            Clipboard.SetContent(package);
            SetInfo("UserID copiado para área de transferência.", InfoBarSeverity.Success);
            AddEventLog("UserID copiado", "info");
        }

        private void AddEventLog(string message, string type)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                EventLog.Insert(0, new EventLogItem
                {
                    Timestamp = DateTimeOffset.Now,
                    Message = message,
                    Type = type
                });

                // Manter apenas os últimos 50 eventos
                while (EventLog.Count > 50)
                {
                    EventLog.RemoveAt(EventLog.Count - 1);
                }
            });
        }

        private static string LoadOrCreateAgentId(string path)
        {
            if (File.Exists(path))
            {
                var existing = File.ReadAllText(path).Trim();
                if (!string.IsNullOrWhiteSpace(existing))
                {
                    return existing;
                }
            }

            var created = Guid.NewGuid().ToString("N");
            File.WriteAllText(path, created);
            return created;
        }

        private static string LoadOrCreateGuid(string path)
        {
            if (File.Exists(path))
            {
                var existing = File.ReadAllText(path).Trim();
                if (Guid.TryParse(existing, out var parsed))
                {
                    return parsed.ToString("D");
                }
            }

            var created = Guid.NewGuid().ToString("D");
            File.WriteAllText(path, created);
            return created;
        }

        private static string? LoadCachedGenialId(string path)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var value = File.ReadAllText(path).Trim().ToUpperInvariant();
            return value.Length == 8 && value.All(char.IsLetterOrDigit) ? value : null;
        }

        private static string? LoadOptionalText(string path)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var value = File.ReadAllText(path).Trim();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        private static AgentSettings LoadSettings(string configPath)
        {
            var settings = AgentSettings.Default();
            if (!File.Exists(configPath))
            {
                return settings;
            }

            var lines = File.ReadAllLines(configPath);
            var section = string.Empty;

            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
                {
                    continue;
                }

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    section = line.Trim('[', ']');
                    continue;
                }

                var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
                if (parts.Length != 2)
                {
                    continue;
                }

                var key = parts[0];
                var value = parts[1].Trim().Trim('"');

                if (section == "server" && key == "url")
                {
                    settings.ServerUrl = value;
                }
                else if (section == "server" && key == "agent_secret")
                {
                    settings.AgentSecret = value;
                }
                else if (section == "agent" && key == "checkin_interval" && int.TryParse(value, out var seconds))
                {
                    settings.CheckinIntervalSeconds = seconds;
                }
                else if (section == "auth" && key == "google_auth_url")
                {
                    settings.GoogleAuthUrl = value;
                }
                else if (section == "auth" && key == "local_oauth_prefix")
                {
                    settings.LocalOAuthPrefix = value;
                }
                else if (section == "auth" && key == "desktop_callback_url")
                {
                    settings.DesktopCallbackUrl = value;
                }
                else if (section == "auth" && key == "tenant_id")
                {
                    settings.TenantId = value;
                }
            }

            return settings;
        }

        private static string? GetLocalIpAddress()
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                var ip = nic.GetIPProperties()
                    .UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address;

                if (ip != null)
                {
                    return ip.ToString();
                }
            }

            return null;
        }

        private static string? GetMacAddress()
        {
            var nic = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback);

            if (nic == null)
            {
                return null;
            }

            var bytes = nic.GetPhysicalAddress().GetAddressBytes();
            return bytes.Length == 0 ? null : string.Join(":", bytes.Select(b => b.ToString("X2")));
        }

        private async Task<RustDeskInfo> GetRustDeskInfoAsync()
        {
            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RustDesk", "rustdesk.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "RustDesk", "rustdesk.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RustDesk", "rustdesk.exe")
            };

            var exe = candidates.FirstOrDefault(File.Exists);
            if (exe == null)
            {
                return new RustDeskInfo(null, false, null);
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "--get-id",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var process = Process.Start(psi);
                if (process == null)
                {
                    return new RustDeskInfo(null, false, exe);
                }

                var completed = await Task.Run(() => process.WaitForExit(3000));
                var output = completed ? process.StandardOutput.ReadToEnd().Trim() : string.Empty;
                return new RustDeskInfo(string.IsNullOrWhiteSpace(output) ? null : output, !string.IsNullOrWhiteSpace(output), exe);
            }
            catch
            {
                return new RustDeskInfo(null, false, exe);
            }
        }

        private void SetInfo(string message, InfoBarSeverity severity)
        {
            StatusInfoBar.Severity = severity;
            StatusInfoBar.Message = message;
            StatusInfoBar.IsOpen = true;
        }

        private async void GoogleLoginButton_Click(object sender, RoutedEventArgs e)
        {
            GoogleLoginButton.IsEnabled = false;
            GoogleLoginButton.Content = "Autenticando...";
            try
            {
                AddEventLog("Iniciando login Google", "info");
                var (token, userId, userName) = await RunGoogleOAuthAsync();
                if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(userId))
                {
                    SetInfo("Token ou UserID OAuth não recebido.", InfoBarSeverity.Warning);
                    AddEventLog("Falha no login: token ou UserID não recebido", "error");
                    return;
                }

                _oauthToken = token;
                _userId = userId;
                _userName = userName;
                File.WriteAllText(_oauthTokenPath, token);

                if (!string.IsNullOrWhiteSpace(userId))
                {
                    File.WriteAllText(_userIdPath, userId);
                    UserIdText.Text = userId;
                    AddEventLog($"UserID capturado: {userId}", "success");
                }
                else
                {
                    AddEventLog("AVISO: UserID não foi recebido do servidor", "warning");
                }

                OAuthStatusText.Text = $"Autenticado{(!string.IsNullOrWhiteSpace(userId) ? $" (User: {userId.Substring(0, Math.Min(8, userId.Length))}...)" : "")}";
                await ValidateUserSessionAsync(token);
                SetInfo($"Login Google concluído. Bem-vindo, {userName ?? userId ?? "usuário"}!", InfoBarSeverity.Success);
                AddEventLog($"Login concluído: {userName ?? userId}", "success");
            }
            catch (Exception ex)
            {
                SetInfo($"Falha no login Google: {ex.Message}", InfoBarSeverity.Error);
                AddEventLog($"Erro no login: {ex.Message}", "error");
            }
            finally
            {
                GoogleLoginButton.IsEnabled = true;
                GoogleLoginButton.Content = "Entrar com Google";
            }
        }

        private async Task<(string? token, string? userId, string? userName)> RunGoogleOAuthAsync()
        {
            using var listener = new HttpListener();
            listener.Prefixes.Add(_settings.LocalOAuthPrefix);
            listener.Start();

            var callbackUri = _settings.DesktopCallbackUrl;
            var browserUrl = await BuildGoogleAuthBrowserUrlAsync(callbackUri);
            Process.Start(new ProcessStartInfo { FileName = browserUrl, UseShellExecute = true });

            var deadline = DateTimeOffset.UtcNow.AddMinutes(2);
            while (DateTimeOffset.UtcNow < deadline)
            {
                var remaining = deadline - DateTimeOffset.UtcNow;
                var waitTask = listener.GetContextAsync();
                var completed = await Task.WhenAny(waitTask, Task.Delay(remaining));
                if (completed != waitTask)
                {
                    break;
                }

                var context = await waitTask;
                var path = context.Request.Url?.AbsolutePath ?? string.Empty;
                if (!path.Equals("/callback", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteBrowserResponseAsync(context, "<html><body style='font-family: Segoe UI, sans-serif; text-align: center; padding: 50px;'><h3>⚠️ Rota inválida para OAuth desktop.</h3></body></html>");
                    continue;
                }

                var error = context.Request.QueryString["error"];
                var callbackDeviceId = context.Request.QueryString["device_id"];
                if (!string.IsNullOrWhiteSpace(callbackDeviceId)
                    && !string.Equals(callbackDeviceId, _desktopAuthDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    await WriteBrowserResponseAsync(context, "<html><body style='font-family: Segoe UI, sans-serif; text-align: center; padding: 50px;'><h3>⚠️ Device inválido no callback.</h3></body></html>");
                    throw new InvalidOperationException("Callback OAuth com device_id divergente.");
                }

                if (!string.IsNullOrWhiteSpace(error))
                {
                    await WriteBrowserResponseAsync(context, $"<html><body style='font-family: Segoe UI, sans-serif; text-align: center; padding: 50px;'><h3>❌ Login não concluído: {WebUtility.HtmlEncode(error)}</h3></body></html>");
                    throw new InvalidOperationException($"OAuth retornou erro: {error}");
                }

                var token = context.Request.QueryString["token"];
                var userId = context.Request.QueryString["user_id"];
                var user = context.Request.QueryString["user"];

                // Fallback: Se user_id não veio na query string, extrair do JWT
                if (string.IsNullOrWhiteSpace(userId) && !string.IsNullOrWhiteSpace(token))
                {
                    userId = ExtractUserIdFromJwt(token);
                }

                await WriteBrowserResponseAsync(context, "<html><body style='font-family: Segoe UI, sans-serif; text-align: center; padding: 50px;'><h3>✅ Login concluído com sucesso!</h3><p>Você pode fechar esta aba agora.</p></body></html>");

                if (!string.IsNullOrWhiteSpace(token))
                {
                    return (token, userId, user);
                }
            }

            return await PollAuthStatusAsync(_desktopAuthDeviceId);
        }

        private async Task<(string? token, string? userId, string? userName)> PollAuthStatusAsync(string deviceId)
        {
            string? userId = null;
            string? userName = null;

            var deadline = DateTimeOffset.UtcNow.AddMinutes(2);
            while (DateTimeOffset.UtcNow < deadline)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{BuildServerBaseUrl()}/auth/status?device_id={Uri.EscapeDataString(deviceId)}");
                using var response = await _httpClient.SendAsync(req);

                if (response.StatusCode == HttpStatusCode.Accepted)
                {
                    await Task.Delay(2000);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    break;
                }

                var body = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);

                if (doc.RootElement.TryGetProperty("token", out var tokenProp)
                    && tokenProp.ValueKind == JsonValueKind.String)
                {
                    var token = tokenProp.GetString();

                    // Tentar pegar user_id da resposta
                    if (doc.RootElement.TryGetProperty("user_id", out var userIdProp) && userIdProp.ValueKind == JsonValueKind.String)
                    {
                        userId = userIdProp.GetString();
                    }

                    // Fallback: extrair do JWT se não veio na resposta
                    if (string.IsNullOrWhiteSpace(userId) && !string.IsNullOrWhiteSpace(token))
                    {
                        userId = ExtractUserIdFromJwt(token);
                    }

                    if (doc.RootElement.TryGetProperty("user", out var userProp) && userProp.ValueKind == JsonValueKind.Object)
                    {
                        if (userProp.TryGetProperty("email", out var emailProp) && emailProp.ValueKind == JsonValueKind.String)
                        {
                            userName = emailProp.GetString();
                        }
                        else if (userProp.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String)
                        {
                            userName = nameProp.GetString();
                        }
                    }

                    _userId = userId;
                    _userName = userName;
                    if (!string.IsNullOrWhiteSpace(userId))
                    {
                        File.WriteAllText(_userIdPath, userId);
                    }

                    return (token, userId, userName);
                }

                await Task.Delay(1500);
            }

            throw new TimeoutException("Tempo esgotado aguardando autenticação OAuth.");
        }

        private async Task ValidateUserSessionAsync(string token)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, BuildApiUrl("/api/me"));
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await _httpClient.SendAsync(req);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                throw new InvalidOperationException($"Token recebido, mas /api/me falhou: {body}");
            }
        }

        private static async Task WriteBrowserResponseAsync(HttpListenerContext context, string html)
        {
            var buffer = Encoding.UTF8.GetBytes(html);
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength64 = buffer.Length;
            await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
            context.Response.OutputStream.Close();
        }

        private string BuildServerBaseUrl()
            => _settings.ServerUrl.TrimEnd('/');

        private string BuildAuthUrlBase()
            => _settings.GoogleAuthUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? _settings.GoogleAuthUrl
                : BuildServerBaseUrl() + _settings.GoogleAuthUrl;

        private async Task<string> BuildGoogleAuthBrowserUrlAsync(string callbackUri)
        {
            // Montar query params comuns
            var qb = new StringBuilder();
            qb.Append("device_id=").Append(Uri.EscapeDataString(_desktopAuthDeviceId));
            if (!string.IsNullOrWhiteSpace(_settings.TenantId))
                qb.Append("&tenant_id=").Append(Uri.EscapeDataString(_settings.TenantId));
            if (!string.IsNullOrWhiteSpace(_genialId))
                qb.Append("&genial_id=").Append(Uri.EscapeDataString(_genialId));
            qb.Append("&prompt=select_account");
            qb.Append("&redirect_uri=").Append(Uri.EscapeDataString(callbackUri));

            var endpointUrl = $"{BuildAuthUrlBase()}?{qb}";

            // Tentar GET no endpoint — se retornar JSON com auth_url, usar essa URL
            try
            {
                using var response = await _httpClient.GetAsync(endpointUrl);
                if (response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("auth_url", out var authUrlProp)
                        && authUrlProp.ValueKind == JsonValueKind.String)
                    {
                        var authUrl = authUrlProp.GetString();
                        if (!string.IsNullOrWhiteSpace(authUrl))
                        {
                            AddEventLog("Auth URL obtida do servidor", "info");
                            return authUrl;
                        }
                    }
                }
            }
            catch
            {
                // Fallback silencioso
            }

            // Fallback: abrir o endpoint direto (caso seja redirect)
            AddEventLog("Usando URL direta para OAuth", "info");
            return endpointUrl;
        }

        private static string? ExtractUserIdFromJwt(string token)
        {
            try
            {
                // JWT tem 3 partes separadas por ponto: header.payload.signature
                var parts = token.Split('.');
                if (parts.Length != 3)
                {
                    return null;
                }

                // Decodificar o payload (segunda parte)
                var payload = parts[1];

                // Base64Url para Base64 padrão
                payload = payload.Replace('-', '+').Replace('_', '/');

                // Adicionar padding se necessário
                switch (payload.Length % 4)
                {
                    case 2: payload += "=="; break;
                    case 3: payload += "="; break;
                }

                // Decodificar de Base64
                var payloadBytes = Convert.FromBase64String(payload);
                var payloadJson = Encoding.UTF8.GetString(payloadBytes);

                // Parsear JSON e extrair user_id
                using var doc = JsonDocument.Parse(payloadJson);
                if (doc.RootElement.TryGetProperty("user_id", out var userIdProp) && 
                    userIdProp.ValueKind == JsonValueKind.String)
                {
                    return userIdProp.GetString();
                }

                // Fallback: tentar "id" se "user_id" não existir
                if (doc.RootElement.TryGetProperty("id", out var idProp) && 
                    idProp.ValueKind == JsonValueKind.String)
                {
                    return idProp.GetString();
                }

                return null;
            }
            catch
            {
                // Se falhar ao decodificar, retornar null
                return null;
            }
        }
               

        private async void ForceCheckinButton_Click(object sender, RoutedEventArgs e)
        {
            await RegisterAndCheckinAsync();
        }

        private void CopyGenialIdButton_Click(object sender, RoutedEventArgs e)
        {
            CopyCurrentGenialId();
        }

        private void CopyAgentIdButton_Click(object sender, RoutedEventArgs e)
        {
            CopyAgentId();
        }

        private void CopyUserIdButton_Click(object sender, RoutedEventArgs e)
        {
            CopyUserId();
        }

        private async void RefreshRustDeskButton_Click(object sender, RoutedEventArgs e)
        {
            await RefreshRustDeskStatusAsync();
        }

        private void RestartService()
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c sc stop GenialAgent & sc start GenialAgent",
                    UseShellExecute = true,
                    Verb = "runas"
                });
                DispatcherQueue.TryEnqueue(() => SetInfo("Comando de reinício do serviço enviado.", InfoBarSeverity.Informational));
            }
            catch (Exception ex)
            {
                DispatcherQueue.TryEnqueue(() => SetInfo($"Falha ao reiniciar serviço: {ex.Message}", InfoBarSeverity.Error));
            }
        }

        private void RepairRemoteButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var script = Path.Combine(AppContext.BaseDirectory, "enable-rustdesk-access.ps1");
                if (!File.Exists(script))
                {
                    SetInfo("Script enable-rustdesk-access.ps1 não encontrado ao lado do executável.", InfoBarSeverity.Warning);
                    return;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-ExecutionPolicy Bypass -File \"{script}\"",
                    UseShellExecute = true,
                    Verb = "runas"
                });

                SetInfo("Reparo de acesso remoto iniciado.", InfoBarSeverity.Informational);
            }
            catch (Exception ex)
            {
                SetInfo($"Falha ao iniciar reparo: {ex.Message}", InfoBarSeverity.Error);
            }
        }

        private sealed class AgentSettings
        {
            public string ServerUrl { get; set; } = "http://127.0.0.1:3000";
            public string AgentSecret { get; set; } = "genial-agent-secret";
            public int CheckinIntervalSeconds { get; set; } = 60;
            public string GoogleAuthUrl { get; set; } = "/auth/google";
            public string LocalOAuthPrefix { get; set; } = "http://localhost:8765/";
            public string DesktopCallbackUrl { get; set; } = "http://localhost:8765/callback";
            public string TenantId { get; set; } = "default";

            public static AgentSettings Default() => new();
        }

        private sealed record RustDeskInfo(string? Id, bool IsReady, string? ExePath);
    }

    public sealed class EventLogItem
    {
        public DateTimeOffset Timestamp { get; set; }
        public string Message { get; set; } = string.Empty;
        public string Type { get; set; } = "info"; // info, success, warning, error

        public string FormattedTime => Timestamp.ToString("HH:mm:ss");

        public SolidColorBrush TypeColor => Type switch
        {
            "success" => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 16, 124, 16)), // Green
            "error" => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 196, 43, 28)), // Red
            "warning" => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 157, 93, 0)), // Orange
            _ => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 99, 177)) // Blue
        };

        public string TypeIcon => Type switch
        {
            "success" => "✓",
            "error" => "✕",
            "warning" => "⚠",
            _ => "ℹ"
        };
    }
}
