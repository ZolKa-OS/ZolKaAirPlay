using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace AirPlayLauncher;

/// <summary>
/// Écoute passive du trafic mDNS (224.0.0.251:5353) pendant une durée limitée, pour diagnostiquer :
///  - l'absence totale de multicast venant des autres appareils  => isolation AP / Wi-Fi invité / filtrage ;
///  - une requête "_airplay._tcp" / "_raop._tcp" venant d'un appareil => l'iPhone cherche bien des récepteurs.
/// Le socket est partagé (SO_REUSEADDR) avec le répondeur mDNS de UxPlay et celui de Windows ; il ne répond jamais.
/// </summary>
public sealed class MdnsMonitor : IDisposable
{
    private static readonly IPAddress MdnsGroup = IPAddress.Parse("224.0.0.251");
    private static readonly byte[] AirPlayLabel = Encoding.ASCII.GetBytes("\u0008_airplay");
    private static readonly byte[] RaopLabel = Encoding.ASCII.GetBytes("\u0005_raop");

    private readonly Logger _log;
    private Socket? _sock;
    private CancellationTokenSource? _cts;
    private readonly HashSet<IPAddress> _local = new();
    private readonly ConcurrentDictionary<IPAddress, int> _peers = new();
    private readonly ConcurrentDictionary<IPAddress, byte> _airplayBrowsers = new();

    public event Action<IPAddress>? AirPlayBrowserSeen;
    public bool Running => _cts != null && !_cts.IsCancellationRequested;

    public MdnsMonitor(Logger log) => _log = log;

    /// <summary>Démarre l'écoute pendant <paramref name="duration"/> puis publie un bilan.</summary>
    public void Start(TimeSpan duration)
    {
        Stop();
        _peers.Clear();
        _airplayBrowsers.Clear();
        _local.Clear();

        try
        {
            var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            sock.Bind(new IPEndPoint(IPAddress.Any, 5353));

            var joined = 0;
            foreach (var ip in LocalIPv4Addresses())
            {
                _local.Add(ip);
                try
                {
                    sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                        new MulticastOption(MdnsGroup, ip));
                    joined++;
                }
                catch { /* interface sans multicast */ }
            }
            if (joined == 0)
            {
                sock.Dispose();
                _log.Warn("Moniteur mDNS : aucune interface n'accepte le multicast.");
                return;
            }
            _sock = sock;
        }
        catch (Exception ex)
        {
            _log.Warn($"Moniteur mDNS indisponible (port 5353 exclusif ?) : {ex.Message}");
            return;
        }

        var cts = new CancellationTokenSource(duration);
        _cts = cts;
        _ = Task.Run(() => ReceiveLoop(_sock, cts.Token));
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(duration, CancellationToken.None); } catch { }
            if (ReferenceEquals(_cts, cts)) Report(duration);
        });
    }

    private async Task ReceiveLoop(Socket sock, CancellationToken ct)
    {
        var buf = new byte[9000];
        while (!ct.IsCancellationRequested)
        {
            SocketReceiveFromResult res;
            try
            {
                res = await sock.ReceiveFromAsync(buf, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }

            if (res.RemoteEndPoint is not IPEndPoint ep) continue;
            var src = ep.Address.IsIPv4MappedToIPv6 ? ep.Address.MapToIPv4() : ep.Address;
            if (_local.Contains(src) || IPAddress.IsLoopback(src)) continue;

            _peers.AddOrUpdate(src, 1, (_, n) => n + 1);

            var len = res.ReceivedBytes;
            if (len < 12) continue;
            var isQuery = (buf[2] & 0x80) == 0;
            var span = buf.AsSpan(0, len);
            if (isQuery && (span.IndexOf(AirPlayLabel) >= 0 || span.IndexOf(RaopLabel) >= 0))
            {
                if (_airplayBrowsers.TryAdd(src, 0))
                {
                    _log.Ok($"mDNS : l'appareil {src} recherche des récepteurs AirPlay (requête reçue).");
                    AirPlayBrowserSeen?.Invoke(src);
                }
            }
        }
    }

    private void Report(TimeSpan duration)
    {
        var peers = _peers.Count;
        if (peers == 0)
        {
            _log.Warn($"mDNS : AUCUN paquet multicast reçu d'un autre appareil en {duration.TotalSeconds:0} s.");
            _log.Warn("  -> Causes probables : isolation des clients Wi-Fi (AP/Client Isolation), réseau invité,");
            _log.Warn("     filtrage multicast du routeur, iPhone sur un autre réseau / en 4G, ou VPN actif sur le PC.");
            _log.Warn("  -> Test : ouvrez Centre de contrôle > Recopie de l'écran sur l'iPhone pendant le diagnostic.");
        }
        else
        {
            _log.Info($"mDNS : trafic multicast reçu de {peers} appareil(s) : " +
                      string.Join(", ", _peers.Keys.Take(8)) + (peers > 8 ? "..." : "") + " (le multicast passe).");
            if (_airplayBrowsers.IsEmpty)
                _log.Info("mDNS : pas encore de recherche AirPlay vue. Ouvrez « Recopie de l'écran » sur l'iPhone pour tester.");
        }
        Stop();
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        _cts = null;
        try { _sock?.Dispose(); } catch { }
        _sock = null;
    }

    public void Dispose() => Stop();

    public static IEnumerable<IPAddress> LocalIPv4Addresses()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            IPInterfaceProperties props;
            try { props = ni.GetIPProperties(); } catch { continue; }
            foreach (var ua in props.UnicastAddresses)
                if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                    yield return ua.Address;
        }
    }
}
