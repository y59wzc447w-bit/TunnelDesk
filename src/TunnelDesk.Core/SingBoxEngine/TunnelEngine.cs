using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using TunnelDesk.Core.KeyParser;

namespace TunnelDesk.Core.SingBoxEngine;

public sealed class TunnelEngine(string coreDirectory, string dataDirectory, SotaSession? sotaSession = null) : IAsyncDisposable
{
    private readonly SotaSession sota = sotaSession ?? new SotaSession(new(), dataDirectory);
    public Func<IReadOnlyList<ServerProfile>, ServerProfile?>? SelectSotaOutbound { get; init; }
    public Task RecoverSotaAsync(ClientSettings settings) => sota.RecoverAsync(settings);
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly NetworkGuard.NetworkGuard guard = new(dataDirectory);
    private Process? process;
    private NativeLifetime? lifetime;
    private CancellationTokenSource? session;
    private string ConfigPath => Path.Combine(dataDirectory, "runtime.json");
    public TunnelState State { get; private set; }
    public ClashApi? Api { get; private set; }
    public event Action<TunnelState>? StateChanged;
    public event Action<string>? Error;
    private void SetState(TunnelState state) { State = state; StateChanged?.Invoke(state); }
    public async Task ConnectAsync(ServerProfile profile, ClientSettings settings, IEnumerable<(string Tag, string Path)> rules, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (process is not null) return;
            SetState(TunnelState.Connecting);
            NetworkGuard.NetworkGuard.CheckPrerequisites(coreDirectory);
            await guard.EnsureAvailableAsync();
            if (profile.Location is not null)
            {
                var candidates = await sota.OpenAsync(profile, settings, ct);
                profile = candidates.Count == 1 || SelectSotaOutbound is null ? candidates[0]
                    : SelectSotaOutbound(candidates) ?? throw new OperationCanceledException();
            }
            // Resolve only the VPN endpoint before installing routes; retain original host for TLS SNI.
            var ips = (await Dns.GetHostAddressesAsync(profile.Host, ct)).OrderBy(x => x.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).ToArray();
            var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
            var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            await File.WriteAllTextAsync(ConfigPath, ConfigGenerator.Generate(profile, settings, ips, port, secret, rules), ct);
            await CheckConfigAsync(coreDirectory, ConfigPath, ct);
            var psi = StartInfo("run", "-c", ConfigPath);
            process = Process.Start(psi) ?? throw new IOException("Не удалось запустить sing-box.");
            lifetime = new NativeLifetime(process);
            // Consume pipes, but never persist potentially sensitive core output.
            _ = DrainAsync(process.StandardOutput); _ = DrainAsync(process.StandardError);
            Api = new ClashApi(port, secret);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(25));
            bool adapterReady = false, apiReady = false;
            try
            {
                while (true)
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    var adapter = await guard.CaptureAsync();
                    apiReady = await Api.ReadyAsync(timeout.Token);
                    if (process.HasExited) throw new IOException("Ядро завершилось при запуске. Проверьте драйвер и параметры сервера.");
                    adapterReady = adapter != null && NetworkInterface.GetAllNetworkInterfaces().Any(n =>
                        Guid.TryParse(n.Id, out var id) && id == adapter.InterfaceGuid &&
                        n.OperationalStatus == OperationalStatus.Up);
                    if (apiReady && adapterReady) break;
                    await Task.Delay(250, timeout.Token);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
            {
                throw new IOException(adapterReady ? "Clash API не подтвердил версию sing-box."
                    : "Адаптер tun0 не перешёл в активное состояние. Проверьте Wintun.");
            }
            session = new();
            SetState(TunnelState.Connected);
            _ = ObserveExitAsync(process, session.Token);
        }
        catch
        {
            try { await StopCoreAsync(); }
            finally { SetState(TunnelState.Faulted); }
            throw;
        }
        finally { gate.Release(); }
    }
    private static async Task DrainAsync(StreamReader reader) { try { while (await reader.ReadLineAsync() is not null) { } } catch (IOException) { } }
    private async Task ObserveExitAsync(Process child, CancellationToken ct)
    {
        try
        {
            await child.WaitForExitAsync(ct);
            if (ct.IsCancellationRequested) return;
            await DisconnectAsync();
            SetState(TunnelState.Faulted); Error?.Invoke("Ядро неожиданно завершилось. Туннель отключён.");
        }
        catch (OperationCanceledException) { }
        catch (Exception) { SetState(TunnelState.Faulted); Error?.Invoke("Не удалось полностью очистить сеть. Перезапустите клиент от администратора."); }
    }
    private ProcessStartInfo StartInfo(params string[] args) => CreateStartInfo(coreDirectory, args);
    private static ProcessStartInfo CreateStartInfo(string directory, params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(directory, "sing-box.exe")) { WorkingDirectory = directory,
            UseShellExecute = false, CreateNoWindow = false, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        return psi;
    }
    public static async Task CheckConfigAsync(string coreDirectory, string path, CancellationToken ct = default)
    {
        using var child = Process.Start(CreateStartInfo(coreDirectory, "check", "-c", path)) ?? throw new IOException();
        var stdout = child.StandardOutput.ReadToEndAsync(ct); var stderr = child.StandardError.ReadToEndAsync(ct);
        try { await child.WaitForExitAsync(ct); }
        catch { child.Kill(true); throw; }
        await stdout; await stderr;
        if (child.ExitCode != 0) throw new InvalidDataException("sing-box check отклонил конфигурацию. Проверьте поля ключа и версию ядра.");
    }
    public async Task DisconnectAsync()
    {
        await gate.WaitAsync();
        try { SetState(TunnelState.Disconnecting); await StopCoreAsync(); SetState(TunnelState.Disconnected); }
        catch { SetState(TunnelState.Faulted); throw; }
        finally { gate.Release(); }
    }
    private async Task StopCoreAsync()
    {
        session?.Cancel(); session?.Dispose(); session = null;
        Exception? cleanupError = null;
        try
        {
            if (process is { } child && !child.HasExited)
            {
                try { await guard.CaptureAsync(); } catch (Exception ex) { cleanupError = ex; }
                NativeLifetime.Interrupt(child);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await child.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException) { child.Kill(true); await child.WaitForExitAsync(); }
            }
        }
        finally
        {
            EmergencyStop();
            process?.Dispose(); process = null;
            Api?.Dispose(); Api = null;
            try { await guard.RecoverAsync(); } catch (Exception ex) { cleanupError = ex; }
            try { if (File.Exists(ConfigPath)) File.Delete(ConfigPath); }
            finally { await sota.CloseAsync(); }
        }
        if (cleanupError is not null) throw new IOException("Процесс остановлен, но очистка tun0 требует повторного запуска клиента.", cleanupError);
    }
    public void EmergencyStop()
    {
        try { if (process is { HasExited: false }) process.Kill(true); } catch (InvalidOperationException) { }
        lifetime?.Dispose(); lifetime = null;
    }
    public async ValueTask DisposeAsync() { await DisconnectAsync(); }
}
