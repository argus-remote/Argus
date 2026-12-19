using System.Text.RegularExpressions;

namespace RemoteAdmin.Server;

/// <summary>
/// Deterministic natural-language filter: turns everyday phrases (French or English)
/// into the structured tokens understood by the client list - no embedded model needed.
/// Examples: "windows hors ligne" -> "os:windows online:no",
/// "favoris admin" -> "fav:yes admin:yes", "vu hier" -> "seen:1d".
/// </summary>
public static class NaturalQuery
{
    private static readonly (string Phrase, string Token)[] Phrases =
    {
        ("hors ligne", "online:no"),
        ("offline", "online:no"),
        ("déconnecté", "online:no"),
        ("deconnecte", "online:no"),
        ("disconnected", "online:no"),
        ("en ligne", "online:yes"),
        ("online", "online:yes"),
        ("connecté", "online:yes"),
        ("connecte", "online:yes"),
        ("connected", "online:yes"),
        ("non admin", "admin:no"),
        ("pas admin", "admin:no"),
        ("not admin", "admin:no"),
        ("administrateur", "admin:yes"),
        ("admin", "admin:yes"),
        ("élevé", "admin:yes"),
        ("elevated", "admin:yes"),
        ("favoris", "fav:yes"),
        ("favorites", "fav:yes"),
        ("favourites", "fav:yes"),
        ("favori", "fav:yes"),
        ("aujourd'hui", "seen:today"),
        ("today", "seen:today"),
        ("hier", "seen:1d"),
        ("yesterday", "seen:1d"),
        ("cette semaine", "seen:7d"),
        ("this week", "seen:7d"),
        ("ce mois", "seen:30d"),
        ("this month", "seen:30d"),
        ("windows", "os:windows"),
        ("macos", "os:mac"),
        ("mac os", "os:mac"),
        ("linux", "os:linux")
    };

    private static readonly HashSet<string> Fillers = new(StringComparer.OrdinalIgnoreCase)
    {
        "le", "la", "les", "des", "de", "du", "un", "une", "qui", "que", "sont", "est", "a", "avec",
        "sur", "pour", "dans", "depuis", "il", "y", "machine", "machines", "agent", "agents", "client",
        "clients", "tous", "toutes", "all", "the", "with", "on", "and", "of", "show", "me", "montre",
        "montrer", "affiche", "afficher", "list", "liste", "ceux", "celles", "ce", "cette", "vu"
    };

    /// <summary>Translates a free-form query into filter tokens (unknown words are kept as-is).</summary>
    public static string Translate(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        var result = " " + text.Trim().ToLowerInvariant() + " ";
        // "hors ligne depuis plus de 3 jours" -> seen:>3d (longest patterns first).
        result = Regex.Replace(
            result,
            @"(?:il y a|depuis|ago|since|for)\s+plus de\s+(\d+)\s*(?:jours?|days?|j|d)\b",
            "seen:>$1d",
            RegexOptions.IgnoreCase);
        result = Regex.Replace(
            result,
            @"(?:il y a|depuis|ago|since|for)\s+(\d+)\s*(?:jours?|days?|j|d)\b",
            "seen:$1d",
            RegexOptions.IgnoreCase);
        result = Regex.Replace(result, @"(?:tag|étiquette|etiquette)\s*[:=]?\s*(\S+)", "tag:$1", RegexOptions.IgnoreCase);
        // Replace phrases via placeholders so an inserted token ("online:no") is never
        // re-matched by a shorter phrase ("online").
        var found = new List<string>();
        var pattern = string.Join(
            "|",
            Phrases.OrderByDescending(pair => pair.Phrase.Length)
                .Select(pair => "(" + Regex.Escape(pair.Phrase) + "(?:e?s)?)"));
        result = Regex.Replace(
            result,
            pattern,
            match =>
            {
                found.Add(Phrases.First(pair => match.Value.StartsWith(pair.Phrase, StringComparison.OrdinalIgnoreCase)).Token);
                return $"\u0001{found.Count - 1}\u0001";
            },
            RegexOptions.IgnoreCase);
        for (var index = 0; index < found.Count; index++)
        {
            result = result.Replace($"\u0001{index}\u0001", found[index]);
        }

        var tokens = result
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(token => token.Contains(':') || !Fillers.Contains(token));
        return string.Join(' ', tokens);
    }
}
