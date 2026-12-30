namespace TunnelDesk.Core.KeyParser;

/// <summary>Serialised by TunnelEngine's lifecycle gate. Only the opaque local source ID goes in the journal.</summary>
public sealed class SotaSession(SotaKeyResolver resolver, string dataDirectory)
{
    private readonly string journal = Path.Combine(dataDirectory, "sota-session.pending");
    private (string Key, string DeviceId)? active;

    public async Task RecoverAsync(ClientSettings settings)
    {
        if (!File.Exists(journal)) return;
        var source = await File.ReadAllTextAsync(journal);
        if (!settings.SotaKeys.TryGetValue(source, out var key) || settings.DeviceId is null)
            throw new SotaException(SotaError.SessionCleanup);
        active = (key, settings.DeviceId);
        await CloseAsync();
    }

    public async Task<IReadOnlyList<ServerProfile>> OpenAsync(ServerProfile profile, ClientSettings settings, CancellationToken ct)
    {
        if (profile.Location is null || profile.Subscription is null || settings.DeviceId is null
            || !settings.SotaKeys.TryGetValue(profile.Subscription, out var key))
            throw new SotaException(SotaError.InvalidKey);

        await RecoverAsync(settings);
        ct.ThrowIfCancellationRequested();
        await File.WriteAllTextAsync(journal + ".tmp", profile.Subscription, ct);
        File.Move(journal + ".tmp", journal, true);
        active = (key, settings.DeviceId);
        try
        {
            return await resolver.ConnectAsync(profile.Location, key, settings.DeviceId, profile.Subscription, ct);
        }
        catch (SotaException ex) when (ex.Reason is SotaError.AccessDenied or SotaError.InvalidKey or SotaError.Expired
            or SotaError.DeviceLimit or SotaError.RateLimited)
        {
            // A refusal did not allocate a session. Do not disconnect other sessions.
            active = null;
            File.Delete(journal);
            throw;
        }
        catch
        {
            // A malformed/lost response may follow a successful reservation.
            await CloseAsync();
            throw;
        }
    }

    public async Task CloseAsync()
    {
        if (active is not { } session) return;
        active = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try
        {
            await resolver.DisconnectAsync(session.Key, session.DeviceId, timeout.Token).ConfigureAwait(false);
            File.Delete(journal);
        }
        catch (Exception e) when (e is SotaException or OperationCanceledException or IOException)
        {
            throw new SotaException(SotaError.SessionCleanup);
        }
    }
}
