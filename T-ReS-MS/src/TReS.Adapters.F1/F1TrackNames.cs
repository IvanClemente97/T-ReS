namespace TReS.Adapters.F1;

/// <summary>
/// TrackId to display name, from the track appendix of the EA F1 25 /
/// 2026 Season Pack UDP specification. This only names the circuit the
/// session reports; geometry is never assumed from the name. Unknown or
/// future ids fall back to a generic label while keeping their numeric
/// identity, so learned outlines stay keyed to the right circuit.
/// </summary>
public static class F1TrackNames
{
    public static string? NameFor(sbyte trackId) => trackId switch
    {
        0 => "Melbourne",
        2 => "Shanghai",
        3 => "Sakhir (Bahrain)",
        4 => "Catalunya",
        5 => "Monaco",
        6 => "Montreal",
        7 => "Silverstone",
        9 => "Hungaroring",
        10 => "Spa",
        11 => "Monza",
        12 => "Singapore",
        13 => "Suzuka",
        14 => "Abu Dhabi",
        15 => "Texas",
        16 => "Brazil",
        17 => "Austria",
        19 => "Mexico",
        20 => "Baku",
        26 => "Zandvoort",
        27 => "Imola",
        29 => "Jeddah",
        30 => "Miami",
        31 => "Las Vegas",
        32 => "Losail",
        39 => "Silverstone (Reverse)",
        40 => "Austria (Reverse)",
        41 => "Zandvoort (Reverse)",
        >= 0 => $"Circuito {trackId}",
        _ => null
    };
}
