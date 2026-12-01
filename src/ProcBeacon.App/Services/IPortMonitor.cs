using ProcBeacon.App.Models;

namespace ProcBeacon.App.Services;

public enum MonitorState { Stopped, Scanning, Complete, Partial, Paused, Error }

public sealed record MonitorUpdate(long Generation, long Sequence, MonitorState State,
    PortSnapshot? Snapshot = null, string? Error = null);

public interface IPortMonitor
{
    event EventHandler<MonitorUpdate>? Updated;
    long Generation { get; }
    void Start();
    void Refresh();
    void Pause();
    Task StopAsync();
}
