using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TunnelDesk.Core;
using TunnelDesk.Core.KeyParser;
using TunnelDesk.Core.Security;
using TunnelDesk.Core.SingBoxEngine;
using TunnelDesk.Core.UpdateManager;
using Forms = System.Windows.Forms;

namespace TunnelDesk.UI;

public partial class MainWindow : Window
{
    public ObservableCollection<ServerProfile> Servers { get; } = [];
    public TunnelEngine Engine { get; }
    private readonly ProtectedStore store;
    private readonly SubscriptionManager subscriptions;
    private readonly Core.UpdateManager.UpdateManager updates;
    private readonly RuleSetManager rules;
    private readonly ReleaseSettings release;
    private ClientSettings settings = new();
    private readonly Forms.NotifyIcon tray;
    private readonly CancellationTokenSource shutdown = new();
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer scheduler = new() { Interval = TimeSpan.FromMinutes(1) };
    private CancellationTokenSource? traffic;
    private bool working, backgroundBusy, exiting, closed, initialized;
    private DateTimeOffset connectedAt, nextUpdate = DateTimeOffset.MinValue, nextRules = DateTimeOffset.MinValue, nextSubscriptions = DateTimeOffset.MinValue;
    public MainWindow()
    {
        InitializeComponent(); DataContext = this;
        System.Windows.DataObject.AddPastingHandler(KeyInput, (_, args) =>
        {
            // Preserve multiline JSON, wrapped access keys and subscription lists on Ctrl+V.
            if (args.DataObject.GetData(System.Windows.DataFormats.UnicodeText) is string pasted && pasted.IndexOfAny(['\n', '\r']) >= 0)
            {
                args.CancelCommand();
                KeyInput.Password = pasted.Trim();
            }
        });
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TunnelDesk");
        var resolver = new SotaKeyResolver();
        store = new(data); subscriptions = new(store, resolver);
        var core = Path.Combine(AppContext.BaseDirectory, "core");
        Engine = new(core, data, new SotaSession(resolver, data)) { SelectSotaOutbound = ChooseSotaOutbound };
        release = JsonSerializer.Deserialize<ReleaseSettings>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "release-settings.json")), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
        updates = new(release, data); rules = new(Path.Combine(data, "rules"), core);
        Engine.StateChanged += state => Dispatcher.BeginInvoke(() => ShowState(state));
        Engine.Error += text => Dispatcher.BeginInvoke(() => Notice(text));
        tray = new Forms.NotifyIcon { Icon = System.Drawing.SystemIcons.Shield, Text = "TunnelDesk · отключено", Visible = true };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть", null, (_, _) => Dispatcher.BeginInvoke(Restore));
        menu.Items.Add("Подключить / отключить", null, (_, _) => Dispatcher.BeginInvoke(() => Connect_Click(this, new RoutedEventArgs())));
        menu.Items.Add("Выход", null, (_, _) => Dispatcher.BeginInvoke(Close));
        tray.ContextMenuStrip = menu; tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(Restore);
        clock.Tick += (_, _) => { if (Engine.State == TunnelState.Connected) SessionText.Text = (DateTimeOffset.UtcNow - connectedAt).ToString(@"hh\:mm\:ss"); };
        scheduler.Tick += async (_, _) => await BackgroundAsync();
        Loaded += async (_, _) =>
        {
            try
            {
                await new Core.NetworkGuard.NetworkGuard(data).RecoverAsync();
                var runtime = Path.Combine(data, "runtime.json"); if (File.Exists(runtime)) File.Delete(runtime);
                settings = await store.LoadAsync();
                try { await Engine.RecoverSotaAsync(settings); }
                catch (SotaException ex) { Notice(ex.Message); }
                BindSettings(); initialized = true; ConnectButton.IsEnabled = true;
                clock.Start(); scheduler.Start(); await BackgroundAsync();
            }
            catch (Exception ex) { Notice("Ошибка запуска: " + SafeError(ex)); }
        };
    }
    private void BindSettings()
    {
        Servers.Clear(); foreach (var s in settings.Servers) Servers.Add(s);
        ServerList.SelectedItem = Servers.FirstOrDefault(s => s.Id == settings.SelectedId) ?? Servers.FirstOrDefault();
        RussianDomains.IsChecked = settings.BypassRussianDomains;
        ExcludedList.ItemsSource = settings.ExcludedExecutables.ToArray();
    }
    private void Notice(string text) => NoticeText.Text = text;
    private ServerProfile? ChooseSotaOutbound(IReadOnlyList<ServerProfile> profiles)
    {
        var dialog = new SotaOutboundWindow(profiles) { Owner = this };
        return dialog.ShowDialog() == true ? dialog.Selection : null;
    }
    private static string SafeError(Exception ex) => ex switch
    {
        SotaException => ex.Message,
        HttpRequestException => "Сервер загрузки недоступен. Сохранён прежний список.",
        OperationCanceledException => "Операция отменена или истекло время ожидания.",
        System.Security.Cryptography.CryptographicException => "Не удалось расшифровать хранилище текущего пользователя.",
        FormatException or InvalidDataException or InvalidOperationException or FileNotFoundException or IOException => ex.Message,
        _ => "Операция не выполнена. Проверьте сеть и права администратора."
    };
    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (!initialized || working || exiting) return;
        working = true; ConnectButton.IsEnabled = false;
        try
        {
            if (Engine.State == TunnelState.Connected) await Engine.DisconnectAsync();
            else if (ServerList.SelectedItem is ServerProfile server)
            {
                settings.SelectedId = server.Id; await store.SaveAsync(settings);
                await Engine.ConnectAsync(server, settings, rules.Installed(release.RuleSets), shutdown.Token);
                Notice("Туннель активен. Исключения используют прямое соединение.");
            }
            else Notice("Сначала добавьте ключ или подписку.");
        }
        catch (Exception ex) { Notice(SafeError(ex)); }
        finally { working = false; ConnectButton.IsEnabled = true; }
    }
    private void ShowState(TunnelState state)
    {
        StatusText.Text = state switch { TunnelState.Connecting => "Подключение…", TunnelState.Connected => "Подключено", TunnelState.Disconnecting => "Отключение…", TunnelState.Faulted => "Ошибка подключения", _ => "Отключено" };
        tray.Text = "TunnelDesk · " + StatusText.Text;
        BusyBar.Visibility = state is TunnelState.Connecting or TunnelState.Disconnecting ? Visibility.Visible : Visibility.Hidden;
        ConnectButton.Tag = state == TunnelState.Connected ? "connected" : "";
        ServerList.IsEnabled = state is not (TunnelState.Connected or TunnelState.Connecting or TunnelState.Disconnecting);
        DelayButton.IsEnabled = state == TunnelState.Connected;
        ConnectButton.BeginAnimation(OpacityProperty, new DoubleAnimation(0.6, 1, TimeSpan.FromMilliseconds(240)));
        traffic?.Cancel(); traffic?.Dispose(); traffic = null;
        if (state == TunnelState.Connected)
        {
            connectedAt = DateTimeOffset.UtcNow; traffic = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
            _ = ReadTrafficAsync(traffic.Token);
        }
        else { DownSpeed.Text = UpSpeed.Text = "0 KB/s"; DelayButton.Content = "Проверить"; }
    }
    private async Task ReadTrafficAsync(CancellationToken ct)
    {
        var timer = Stopwatch.StartNew(); double last = 0, up = 0, down = 0;
        try
        {
            var api = Engine.Api!;
            await foreach (var value in api.TrafficAsync(ct))
            {
                var now = timer.Elapsed.TotalSeconds; var delta = Math.Max(0, now - last); last = now;
                up += value.Up * delta; down += value.Down * delta;
                UpSpeed.Text = Bytes(value.Up) + "/s"; DownSpeed.Text = Bytes(value.Down) + "/s";
                UpTotal.Text = Bytes(up); DownTotal.Text = Bytes(down);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!ct.IsCancellationRequested) Notice("Статистика временно недоступна; проверьте состояние подключения."); }
    }
    private static string Bytes(double value) => value >= 1073741824 ? $"{value / 1073741824:F2} GB" : value >= 1048576 ? $"{value / 1048576:F1} MB" : $"{value / 1024:F1} KB";
    private async void Delay_Click(object sender, RoutedEventArgs e)
    {
        if (Engine.Api is not { } api) return;
        DelayButton.IsEnabled = false;
        try { DelayButton.Content = $"{await api.DelayAsync(shutdown.Token)} ms"; }
        catch { DelayButton.Content = "Нет ответа"; }
        finally { DelayButton.IsEnabled = Engine.State == TunnelState.Connected; }
    }
    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        try { if (System.Windows.Clipboard.ContainsText()) KeyInput.Password = System.Windows.Clipboard.GetText().Trim(); }
        catch { Notice("Буфер обмена занят. Повторите вставку."); }
    }
    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (working || !initialized) return;
        working = true; ImportButton.IsEnabled = false;
        try
        {
            var text = KeyInput.Password.Trim();
            var isSota = AccessKeyParser.TryNormalizeSotaKey(text, out var key);
            if (isSota && !settings.SotaKeys.ContainsValue(key))
            {
                var domain = new Uri(SotaKeyResolver.Origin).Host;
                var consent = System.Windows.MessageBox.Show(this,
                    $"TunnelDesk отправит ключ Sota и случайный ID устройства на {domain} по HTTPS при импорте, обновлении списка и подключении.\n\n" +
                    "Адрес взят из открытой сторонней реализации. Sota не публикует документацию этого API. Ключ также даёт доступ к личному кабинету.\n\n" +
                    $"Разрешить передачу на {domain} для этого ключа?", "Импорт из Sota Connect",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (consent != MessageBoxResult.Yes) return;
            }
            Notice(isSota ? "Получаем список локаций Sota…" : "Импортируем подключение…");
            settings = await subscriptions.ImportAsync(settings, text, shutdown.Token);
            KeyInput.Clear(); BindSettings();
            if (isSota)
            {
                var source = settings.SotaKeys.First(k => k.Value == key).Key;
                Notice($"Ключ Sota сохранён. Доступно профилей: {settings.Servers.Count(p => p.Subscription == source)}.");
            }
            else Notice("Подключение сохранено в DPAPI-хранилище.");
        }
        catch (Exception ex) { Notice(SafeError(ex)); }
        finally { working = false; ImportButton.IsEnabled = true; }
    }
    private void Server_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var selected = ServerList.SelectedItem as ServerProfile;
        if (selected is not null) settings.SelectedId = selected.Id;
        RemoveSotaButton.Visibility = selected?.Subscription is string source && settings.SotaKeys.ContainsKey(source)
            ? Visibility.Visible : Visibility.Collapsed;
    }
    private async void RemoveSota_Click(object sender, RoutedEventArgs e)
    {
        if (working || !initialized || exiting || ServerList.SelectedItem is not ServerProfile { Subscription: { } source }) return;
        if (Engine.State is not (TunnelState.Disconnected or TunnelState.Faulted))
        {
            Notice("Сначала отключите VPN.");
            return;
        }
        if (System.Windows.MessageBox.Show(this, "Убрать ключ выбранного профиля и все его локации из TunnelDesk? Подписка Sota останется активной.",
                "Удалить ключ Sota", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        working = true;
        try
        {
            await Engine.RecoverSotaAsync(settings);
            settings = await subscriptions.RemoveSotaAsync(settings, source);
            BindSettings();
            Notice("Ключ Sota удалён из активных настроек. Автообновление для него прекращено.");
        }
        catch (Exception ex) { Notice(SafeError(ex)); }
        finally { working = false; }
    }
    private void AddExe_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Приложение (*.exe)|*.exe", Multiselect = true };
        if (dialog.ShowDialog(this) == true) { settings.ExcludedExecutables = settings.ExcludedExecutables.Concat(dialog.FileNames).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); ExcludedList.ItemsSource = settings.ExcludedExecutables.ToArray(); }
    }
    private void RemoveExe_Click(object sender, RoutedEventArgs e)
    { if (ExcludedList.SelectedItem is string path) { settings.ExcludedExecutables.Remove(path); ExcludedList.ItemsSource = settings.ExcludedExecutables.ToArray(); } }
    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (working || !initialized) return;
        working = true;
        try { settings.BypassRussianDomains = RussianDomains.IsChecked == true; await store.SaveAsync(settings); Notice("Настройки сохранены. Переподключитесь для применения."); }
        catch (Exception ex) { Notice(SafeError(ex)); }
        finally { working = false; }
    }
    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (working || !initialized || exiting) return;
        if (!HasSubscriptions) { Notice("Сначала добавьте ключ Sota или ссылку подписки."); return; }
        await RefreshSubscriptionsAsync();
    }
    private bool HasSubscriptions => settings.Subscriptions.Count > 0 || settings.SotaKeys.Count > 0;
    private async Task RefreshSubscriptionsAsync()
    {
        working = true;
        try
        {
            Notice("Обновляем список серверов…");
            settings = await subscriptions.RefreshAsync(settings, shutdown.Token);
            BindSettings();
            nextSubscriptions = DateTimeOffset.UtcNow.AddHours(6);
            Notice("Список серверов обновлён.");
        }
        catch (Exception ex) { nextSubscriptions = DateTimeOffset.UtcNow.AddMinutes(15); Notice(SafeError(ex)); }
        finally { working = false; }
    }
    private async Task BackgroundAsync()
    {
        if (working || backgroundBusy || !initialized || exiting) return;
        backgroundBusy = true;
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (now >= nextSubscriptions)
            {
                nextSubscriptions = now.AddHours(6);
                if (HasSubscriptions) await RefreshSubscriptionsAsync();
            }
            if (now >= nextRules)
            {
                nextRules = now.AddHours(24);
                try { await rules.RefreshAsync(release.RuleSets, shutdown.Token); }
                catch (Exception) { nextRules = now.AddMinutes(30); Notice("Не удалось обновить SRS. Сохранена рабочая база."); }
            }
            if (now >= nextUpdate)
            {
                nextUpdate = now.AddHours(24);
                try
                {
                    var version = typeof(MainWindow).Assembly.GetName().Version!;
                    if (await updates.CheckAndStageAsync($"{version.Major}.{version.Minor}.{version.Build}", shutdown.Token))
                    {
                        UpdateText.Text = $"Доступна версия {updates.Available!.Version}" + (updates.Available.Mandatory ? " · обязательное обновление" : "");
                        ChangelogText.Text = updates.Available.Changelog; UpdateBanner.Visibility = Visibility.Visible;
                        tray.ShowBalloonTip(5000, "TunnelDesk", "Обновление загружено и проверено.", Forms.ToolTipIcon.Info);
                    }
                }
                catch (Exception) { nextUpdate = now.AddHours(1); Notice("Проверка обновлений не выполнена. Клиент продолжает работу."); }
            }
        }
        finally { backgroundBusy = false; }
    }
    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (working || exiting) return;
        UpdateButton.IsEnabled = false; working = true;
        try { await Engine.DisconnectAsync(); using var updater = updates.StartUpdater(); working = false; Close(); }
        catch (Exception ex) { working = false; UpdateButton.IsEnabled = true; Notice(SafeError(ex)); }
    }
    private void Restore() { Show(); WindowState = WindowState.Normal; Activate(); }
    private void Window_StateChanged(object? sender, EventArgs e) { if (WindowState == WindowState.Minimized) Hide(); }
    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (closed) return;
        e.Cancel = true; if (exiting) return;
        exiting = true; IsEnabled = false; scheduler.Stop(); clock.Stop(); shutdown.Cancel(); traffic?.Cancel();
        try { await Engine.DisconnectAsync(); }
        catch (SotaException ex) { System.Windows.MessageBox.Show(ex.Message, "TunnelDesk"); }
        catch (Exception) { Engine.EmergencyStop(); System.Windows.MessageBox.Show("Автоматическая очистка сети не завершена. При следующем запуске клиент повторит восстановление tun0.", "TunnelDesk"); }
        finally { tray.Visible = false; tray.Dispose(); closed = true; Close(); System.Windows.Application.Current.Shutdown(); }
    }
}
