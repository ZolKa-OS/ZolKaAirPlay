using System.Text.RegularExpressions;

namespace ZolKaAirPlay;

public enum EngineEvent { None, Connected, Disconnected, PinRequested, PinArt }

/// <summary>
/// Déduit de la sortie console d'UxPlay quel appareil est connecté.
/// UxPlay ne journalise pas de « déconnexion » explicite : on suit ses sockets, et l'appareil est
/// considéré parti quand la dernière se ferme.
/// </summary>
public sealed partial class ClientTracker
{
    private readonly HashSet<int> _sockets = new();
    private bool _inPinArt;

    /// <summary>Nom de l'appareil connecté (ex: « iPhone de Léa »), null si aucun.</summary>
    public string? Device { get; private set; }

    [GeneratedRegex(@"connection request from (.+?)\s*\(([^()]*)\) with deviceID = (\S+)")]
    private static partial Regex RequestRegex();

    [GeneratedRegex(@"Accepted \S+ client on socket (\d+)")]
    private static partial Regex AcceptedRegex();

    [GeneratedRegex(@"Connection closed on socket (\d+)")]
    private static partial Regex ClosedRegex();

    // Le PIN est dessiné en grands caractères ASCII par UxPlay (create_pin_display).
    [GeneratedRegex("^[ 8dbPYo\".]{20,}$")]
    private static partial Regex PinArtRegex();

    public EngineEvent Process(string line)
    {
        if (PinArtRegex().IsMatch(line))
        {
            var first = !_inPinArt;
            _inPinArt = true;
            return first ? EngineEvent.PinRequested : EngineEvent.PinArt;
        }
        _inPinArt = false;

        var m = RequestRegex().Match(line);
        if (m.Success)
        {
            Device = m.Groups[1].Value.Trim();
            return EngineEvent.Connected;
        }

        m = AcceptedRegex().Match(line);
        if (m.Success)
        {
            _sockets.Add(int.Parse(m.Groups[1].Value));
            return EngineEvent.None;
        }

        m = ClosedRegex().Match(line);
        if (m.Success)
        {
            _sockets.Remove(int.Parse(m.Groups[1].Value));
            if (_sockets.Count == 0 && Device != null)
            {
                Device = null;
                return EngineEvent.Disconnected;
            }
        }
        return EngineEvent.None;
    }

    public void Reset()
    {
        _sockets.Clear();
        _inPinArt = false;
        Device = null;
    }
}
